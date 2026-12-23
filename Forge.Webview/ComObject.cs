using System.Runtime.InteropServices;

namespace Forge.Webview;

internal unsafe class ComObject(nint pointer) : IDisposable
{
	private nint _pointer = pointer;

	protected nint Pointer => _pointer != 0 ? _pointer : throw new ObjectDisposedException(GetType().Name);

	protected void* Slot(int index) => (*(void***)Pointer)[index];

	public nint Query(in Guid iid) {
		Check(Marshal.QueryInterface(Pointer, iid, out nint result));
		return result;
	}

	protected void Call(int slot) => Check(((delegate* unmanaged<nint, int>)Slot(slot))(Pointer));

	protected void Put(int slot, int value) => Check(((delegate* unmanaged<nint, int, int>)Slot(slot))(Pointer, value));

	protected void Put(int slot, bool value) => Put(slot, value ? 1 : 0);

	protected void Put(int slot, ReadOnlySpan<char> value) {
		fixed (char* text = Terminated(value)) Check(((delegate* unmanaged<nint, char*, int>)Slot(slot))(Pointer, text));
	}

	protected nint Get(int slot) {
		nint value = 0;
		Check(((delegate* unmanaged<nint, nint*, int>)Slot(slot))(Pointer, &value));
		return value;
	}

	protected string GetText(int slot) {
		nint text = Get(slot);
		string value = Marshal.PtrToStringUni(text) ?? string.Empty;
		Marshal.FreeCoTaskMem(text);
		return value;
	}

	protected void Listen(int slot, in Guid iid, Action<nint> handler) {
		nint callback = ComCallback.Create(iid, (_, args) => handler(args));

		try {
			long token;
			Check(((delegate* unmanaged<nint, nint, long*, int>)Slot(slot))(Pointer, callback, &token));
		}
		finally {
			Marshal.Release(callback);
		}
	}

	protected static string Terminated(ReadOnlySpan<char> value) => string.Concat(value, "\0");

	public static void Check(int result) {
		if (result < 0) throw new COMException($"WebView2 returned 0x{result:X8}.", result);
	}

	public void Dispose() {
		nint pointer = Interlocked.Exchange(ref _pointer, 0);
		if (pointer != 0) Marshal.Release(pointer);
	}
}
