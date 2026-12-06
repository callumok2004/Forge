using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Forge.Debug;

public sealed partial class SourceConsole : IDisposable
{
	private const int HeaderSize = 9;
	private const uint CopyDataMessage = 0x004A;
	private const string WindowClass = "Valve001";

	private readonly int _processId;
	private readonly Action<string, string> _output;
	private readonly CancellationTokenSource _cancellation = new();

	public SourceConsole(int processId, Action<string, string> output) {
		_processId = processId;
		_output = output;

		_ = Task.Run(ReadAsync);
	}

	public static string PipeName(int processId) => $"forge-source-{processId}";

	private async Task ReadAsync() {
		byte[] header = new byte[HeaderSize];

		while (!_cancellation.IsCancellationRequested) {
			try {
				await using NamedPipeServerStream pipe = new(PipeName(_processId), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

				await pipe.WaitForConnectionAsync(_cancellation.Token).ConfigureAwait(false);

				while (true) {
					await pipe.ReadExactlyAsync(header, _cancellation.Token).ConfigureAwait(false);

					byte[] text = new byte[BitConverter.ToInt32(header, 5)];

					await pipe.ReadExactlyAsync(text, _cancellation.Token).ConfigureAwait(false);

					_output(Category(header[0]), Colorize(header[1], header[2], header[3], Encoding.UTF8.GetString(text)));
				}
			}
			catch (Exception exception) when (exception is IOException or EndOfStreamException) {
			}
			catch (OperationCanceledException) {
				return;
			}
		}
	}

	private static string Category(byte type) => type is 1 or 2 or 3 ? "stderr" : "stdout";

	private static string Colorize(byte r, byte g, byte b, string text) =>
		r == 255 && g == 255 && b == 255 ? text : $"\u001b[38;2;{r};{g};{b}m{text}\u001b[0m";

	public unsafe bool Send(string command) {
		nint window = FindWindow(_processId);

		if (window == 0) return false;

		byte[] bytes = Encoding.UTF8.GetBytes(command + '\0');

		fixed (byte* pointer = bytes) {
			CopyData data = new() { Data = 0, Size = bytes.Length, Pointer = (nint)pointer };

			return SendMessageW(window, CopyDataMessage, 0, &data) != 0;
		}
	}

	private static unsafe nint FindWindow(int processId) {
		nint window = 0;

		while ((window = FindWindowExW(0, window, WindowClass, null)) != 0) {
			uint owner;

			GetWindowThreadProcessId(window, &owner);

			if (owner == (uint)processId) return window;
		}

		return 0;
	}

	public void Dispose() {
		_cancellation.Cancel();
		_cancellation.Dispose();
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct CopyData
	{
		public nint Data;
		public int Size;
		public nint Pointer;
	}

	[LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
	private static partial nint FindWindowExW(nint parent, nint after, string? className, string? windowName);

	[LibraryImport("user32.dll")]
	private static unsafe partial uint GetWindowThreadProcessId(nint window, uint* processId);

	[LibraryImport("user32.dll")]
	private static unsafe partial nint SendMessageW(nint window, uint message, nint wParam, CopyData* lParam);
}
