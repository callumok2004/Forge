#include <windows.h>
#include <atomic>
#include <condition_variable>
#include <mutex>
#include <string>
#include <thread>

enum SpewType_t { SPEW_MESSAGE = 0, SPEW_WARNING, SPEW_ASSERT, SPEW_ERROR, SPEW_LOG };
enum SpewRetval_t { SPEW_DEBUGGER = 0, SPEW_CONTINUE, SPEW_ABORT };
struct Color { unsigned char r, g, b, a; };

typedef SpewRetval_t (*SpewOutputFunc_t)(SpewType_t, const char*);
typedef void (*SetSpew_t)(SpewOutputFunc_t);
typedef SpewOutputFunc_t (*GetSpew_t)();
typedef const Color* (*GetColor_t)();

static SetSpew_t s_set;
static GetSpew_t s_get;
static GetColor_t s_color;
static SpewOutputFunc_t s_previous;

static std::mutex s_lock;
static std::condition_variable s_signal;
static std::string s_queue;
static std::atomic<bool> s_running;
static std::thread s_writer;

static const size_t MaxQueue = 4 * 1024 * 1024;

static SpewRetval_t ForgeSpew(SpewType_t type, const char* message) {
	const Color* color = s_color ? s_color() : nullptr;
	size_t length = message ? strlen(message) : 0;

	{
		std::lock_guard<std::mutex> guard(s_lock);

		if (s_queue.size() + length + 9 <= MaxQueue) {
			char header[9];
			header[0] = (char)type;
			header[1] = color ? (char)color->r : (char)255;
			header[2] = color ? (char)color->g : (char)255;
			header[3] = color ? (char)color->b : (char)255;
			header[4] = color ? (char)color->a : (char)255;
			unsigned int size = (unsigned int)length;
			memcpy(header + 5, &size, 4);
			s_queue.append(header, 9);
			s_queue.append(message, length);
		}
	}

	s_signal.notify_one();

	return s_previous ? s_previous(type, message) : SPEW_CONTINUE;
}

static void WriterLoop() {
	HANDLE pipe = INVALID_HANDLE_VALUE;
	char name[64];
	wsprintfA(name, "\\\\.\\pipe\\forge-source-%lu", GetCurrentProcessId());

	while (s_running) {
		if (pipe == INVALID_HANDLE_VALUE) {
			pipe = CreateFileA(name, GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);

			if (pipe == INVALID_HANDLE_VALUE) {
				std::unique_lock<std::mutex> wait(s_lock);
				s_signal.wait_for(wait, std::chrono::seconds(1), [] { return !s_running; });
				if (s_queue.size() > MaxQueue / 2) s_queue.clear();
				continue;
			}
		}

		std::string batch;

		{
			std::unique_lock<std::mutex> wait(s_lock);
			s_signal.wait_for(wait, std::chrono::milliseconds(250), [] { return !s_queue.empty() || !s_running; });
			batch.swap(s_queue);
		}

		if (batch.empty()) continue;

		DWORD written = 0;

		if (!WriteFile(pipe, batch.data(), (DWORD)batch.size(), &written, nullptr)) {
			CloseHandle(pipe);
			pipe = INVALID_HANDLE_VALUE;
		}
	}

	if (pipe != INVALID_HANDLE_VALUE) CloseHandle(pipe);
}

extern "C" __declspec(dllexport) int gmod13_open(void*) {
	HMODULE tier0 = GetModuleHandleA("tier0.dll");

	if (!tier0) return 0;

	s_set = (SetSpew_t)GetProcAddress(tier0, "SpewOutputFunc");
	s_get = (GetSpew_t)GetProcAddress(tier0, "GetSpewOutputFunc");
	s_color = (GetColor_t)GetProcAddress(tier0, "GetSpewOutputColor");

	if (!s_set || !s_get || s_running) return 0;

	s_previous = s_get();
	s_running = true;
	s_writer = std::thread(WriterLoop);
	s_set(ForgeSpew);
	return 0;
}

extern "C" __declspec(dllexport) int gmod13_close(void*) {
	if (!s_running) return 0;

	if (s_get && s_get() == ForgeSpew) s_set(s_previous);

	s_running = false;
	s_signal.notify_all();

	if (s_writer.joinable()) s_writer.join();

	return 0;
}
