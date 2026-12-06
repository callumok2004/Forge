using System.IO.MemoryMappedFiles;
using System.Text;

namespace Forge.Debug;

public static class DebugOutputListener
{
	private const int BufferSize = 4096;

	private static readonly Lock Sync = new();
	private static readonly Dictionary<int, Action<string>> Subscribers = [];

	private static Thread? _thread;

	public static IDisposable Subscribe(int processId, Action<string> handler) {
		lock (Sync) {
			Subscribers[processId] = handler;

			if (_thread is null) {
				_thread = new Thread(Run) { IsBackground = true, Name = "Forge debug output listener" };
				_thread.Start();
			}
		}

		return new Subscription(processId, handler);
	}

	private static void Run() {
		try {
			using EventWaitHandle bufferReady = new(false, EventResetMode.AutoReset, "DBWIN_BUFFER_READY");
			using EventWaitHandle dataReady = new(false, EventResetMode.AutoReset, "DBWIN_DATA_READY");
			using MemoryMappedFile map = MemoryMappedFile.CreateOrOpen("DBWIN_BUFFER", BufferSize);
			using MemoryMappedViewAccessor view = map.CreateViewAccessor();

			byte[] text = new byte[BufferSize - sizeof(int)];

			while (true) {
				lock (Sync) {
					if (Subscribers.Count == 0) {
						_thread = null;
						return;
					}
				}

				bufferReady.Set();

				if (!dataReady.WaitOne(500)) continue;

				int processId = view.ReadInt32(0);
				Action<string>? handler;

				lock (Sync) Subscribers.TryGetValue(processId, out handler);

				if (handler is null) continue;

				view.ReadArray(sizeof(int), text, 0, text.Length);

				int length = Array.IndexOf(text, (byte)0);

				handler(Encoding.Default.GetString(text, 0, length < 0 ? text.Length : length));
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException) {
			lock (Sync) _thread = null;
		}
	}

	private sealed class Subscription(int processId, Action<string> handler) : IDisposable
	{
		public void Dispose() {
			lock (Sync) {
				if (Subscribers.TryGetValue(processId, out Action<string>? current) && current == handler) Subscribers.Remove(processId);
			}
		}
	}
}
