using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Forge.Webview;

internal static unsafe class ComCallback
{
	private const int NoInterface = unchecked((int)0x80004002);

	private static readonly Guid Unknown = new("00000000-0000-0000-C000-000000000046");

	private static readonly nint* CallbackTable = Table([(nint)(delegate* unmanaged<Instance*, nint, nint, int>)&Invoke]);

	private static readonly nint* OptionsTable = Table([
		(nint)(delegate* unmanaged<Instance*, nint*, int>)&GetArguments,
		(nint)(delegate* unmanaged<Instance*, nint, int>)&Ignore,
		(nint)(delegate* unmanaged<Instance*, nint*, int>)&GetNothing,
		(nint)(delegate* unmanaged<Instance*, nint, int>)&Ignore,
		(nint)(delegate* unmanaged<Instance*, nint*, int>)&GetVersion,
		(nint)(delegate* unmanaged<Instance*, nint, int>)&Ignore,
		(nint)(delegate* unmanaged<Instance*, int*, int>)&GetFalse,
		(nint)(delegate* unmanaged<Instance*, nint, int>)&Ignore,
	]);

	private struct Instance
	{
		public nint* Table;
		public Guid Iid;
		public GCHandle Target;
		public int References;
	}

	private sealed record Options(string Arguments, string Version);

	public static nint Create(in Guid iid, Action<int, nint> invoked) => Allocate(CallbackTable, iid, invoked);

	public static nint CreateOptions(in Guid iid, string arguments, string version) => Allocate(OptionsTable, iid, new Options(arguments, version));

	private static nint Allocate(nint* table, in Guid iid, object target) {
		Instance* instance = (Instance*)NativeMemory.Alloc((nuint)sizeof(Instance));
		*instance = new Instance { Table = table, Iid = iid, Target = GCHandle.Alloc(target), References = 1 };
		return (nint)instance;
	}

	private static nint* Table(ReadOnlySpan<nint> methods) {
		nint* table = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(ComCallback), (methods.Length + 3) * sizeof(nint));
		table[0] = (nint)(delegate* unmanaged<Instance*, Guid*, nint*, int>)&QueryInterface;
		table[1] = (nint)(delegate* unmanaged<Instance*, uint>)&AddRef;
		table[2] = (nint)(delegate* unmanaged<Instance*, uint>)&Release;
		methods.CopyTo(new Span<nint>(table + 3, methods.Length));
		return table;
	}

	[UnmanagedCallersOnly]
	private static int QueryInterface(Instance* self, Guid* iid, nint* result) {
		if (*iid != Unknown && *iid != self->Iid) {
			*result = 0;
			return NoInterface;
		}

		Interlocked.Increment(ref self->References);
		*result = (nint)self;
		return 0;
	}

	[UnmanagedCallersOnly]
	private static uint AddRef(Instance* self) => (uint)Interlocked.Increment(ref self->References);

	[UnmanagedCallersOnly]
	private static uint Release(Instance* self) {
		int left = Interlocked.Decrement(ref self->References);
		if (left > 0) return (uint)left;

		self->Target.Free();
		NativeMemory.Free(self);
		return 0;
	}

	[UnmanagedCallersOnly]
	private static int Invoke(Instance* self, nint first, nint second) {
		try {
			((Action<int, nint>)self->Target.Target!)((int)first, second);
			return 0;
		}
		catch (Exception exception) {
			return exception.HResult;
		}
	}

	[UnmanagedCallersOnly]
	private static int GetArguments(Instance* self, nint* value) {
		*value = Marshal.StringToCoTaskMemUni(((Options)self->Target.Target!).Arguments);
		return 0;
	}

	[UnmanagedCallersOnly]
	private static int GetVersion(Instance* self, nint* value) {
		*value = Marshal.StringToCoTaskMemUni(((Options)self->Target.Target!).Version);
		return 0;
	}

	[UnmanagedCallersOnly]
	private static int GetNothing(Instance* self, nint* value) {
		*value = 0;
		return 0;
	}

	[UnmanagedCallersOnly]
	private static int GetFalse(Instance* self, int* value) {
		*value = 0;
		return 0;
	}

	[UnmanagedCallersOnly]
	private static int Ignore(Instance* self, nint value) => 0;
}
