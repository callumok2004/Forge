using System.Runtime.InteropServices;

using Forge.Core.Native;

namespace Forge.Webview;

internal enum MouseEventKind
{
	Move = 0x200,
	LeftButtonDown = 0x201,
	LeftButtonUp = 0x202,
	Wheel = 0x20A,
	Leave = 0x2A3,
}

internal enum ProcessFailedKind
{
	BrowserProcessExited,
	RenderProcessExited,
	RenderProcessUnresponsive,
	FrameRenderProcessExited,
	UtilityProcessExited,
	SandboxHelperProcessExited,
	GpuProcessExited,
	PpapiPluginProcessExited,
	PpapiBrokerProcessExited,
	UnknownProcessExited,
}

internal static unsafe partial class WebView2
{
	private const string TargetVersion = "159.0.4402.50";

	private static readonly Guid OptionsId = new("2fde08a8-1e9a-4766-8c05-95a9ceb9d1c5");
	private static readonly Guid EnvironmentCompletedId = new("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d");

	[LibraryImport("WebView2Loader.dll", StringMarshalling = StringMarshalling.Utf16)]
	private static partial int CreateCoreWebView2EnvironmentWithOptions(string? browserFolder, string userDataFolder, nint options, nint handler);

	[LibraryImport("WebView2Loader.dll", StringMarshalling = StringMarshalling.Utf16)]
	private static partial int GetAvailableCoreWebView2BrowserVersionString(string? browserFolder, out nint version);

	public static bool IsInstalled() {
		if (GetAvailableCoreWebView2BrowserVersionString(null, out nint version) < 0 || version == 0) return false;

		bool installed = *(char*)version != 0;
		Marshal.FreeCoTaskMem(version);
		return installed;
	}

	public static void CreateEnvironment(string userDataFolder, string arguments, Action<int, WebViewEnvironment?> completed) {
		nint options = ComCallback.CreateOptions(OptionsId, arguments, TargetVersion);
		nint handler = ComCallback.Create(EnvironmentCompletedId, (result, pointer) => Finish(result, pointer, WebViewEnvironment.Id, static found => new WebViewEnvironment(found), completed));

		try {
			ComObject.Check(CreateCoreWebView2EnvironmentWithOptions(null, userDataFolder, options, handler));
		}
		finally {
			Marshal.Release(handler);
			Marshal.Release(options);
		}
	}

	public static void Finish<T>(int result, nint pointer, in Guid iid, Func<nint, T> create, Action<int, T?> completed) where T : class {
		nint found = 0;
		if (result >= 0) result = Marshal.QueryInterface(pointer, iid, out found);

		completed(result, result < 0 ? null : create(found));
	}
}

internal sealed unsafe class WebViewEnvironment(nint pointer) : ComObject(pointer)
{
	public static readonly Guid Id = new("80a22ae3-be7c-4ce2-afe1-5a50056cdeeb");

	private static readonly Guid ControllerCompletedId = new("02fab84b-1428-4fb7-ad45-1b2e64736184");

	public void CreateController(nint window, Action<int, WebViewController?> completed) {
		nint handler = ComCallback.Create(ControllerCompletedId, (result, pointer) => WebView2.Finish(result, pointer, WebViewController.Id, static found => new WebViewController(found), completed));

		try {
			Check(((delegate* unmanaged<nint, nint, nint, int>)Slot(9))(Pointer, window, handler));
		}
		finally {
			Marshal.Release(handler);
		}
	}
}

internal sealed unsafe class WebViewController : ComObject
{
	public static readonly Guid Id = new("c979903e-d4ca-4228-92eb-47ee3fa96eab");

	private readonly Composition _composition;

	public WebViewCore Core { get; }

	public WebViewController(nint pointer) : base(pointer) {
		_composition = new Composition(Query(Composition.Id));

		using ComObject core = new(Get(25));
		Core = new WebViewCore(core.Query(WebViewCore.Id));
	}

	public bool IsVisible {
		get {
			int visible = 0;
			Check(((delegate* unmanaged<nint, int*, int>)Slot(3))(Pointer, &visible));
			return visible != 0;
		}
		set => Put(4, value);
	}

	public void SetBounds(in Win32.Rect bounds) => Check(((delegate* unmanaged<nint, Win32.Rect, int>)Slot(6))(Pointer, bounds));

	public void SetZoom(double factor) => Check(((delegate* unmanaged<nint, double, int>)Slot(8))(Pointer, factor));

	public void Focus() => Put(12, 0);

	public void SetBackground(byte red, byte green, byte blue) => Check(((delegate* unmanaged<nint, uint, int>)Slot(27))(Pointer, 0xFFu | (uint)red << 8 | (uint)green << 16 | (uint)blue << 24));

	public void SetRootVisual(nint visual) => _composition.SetRootVisual(visual);

	public void SendMouse(MouseEventKind kind, bool leftDown, uint data, in Win32.Point point) => _composition.SendMouse(kind, leftDown, data, point);

	public nint Cursor => _composition.Cursor;

	public void OnCursorChanged(Action handler) => _composition.OnCursorChanged(handler);

	public void Close() {
		try {
			Call(24);
		}
		finally {
			Core.Dispose();
			_composition.Dispose();
			Dispose();
		}
	}

	private sealed class Composition(nint pointer) : ComObject(pointer)
	{
		public static readonly Guid Id = new("3df9b733-b9ae-4a15-86b4-eb9ee9826469");

		private static readonly Guid CursorChangedId = new("9da43ccc-26e1-4dad-b56c-d8961c94c571");

		public nint Cursor => Get(7);

		public void SetRootVisual(nint visual) => Check(((delegate* unmanaged<nint, nint, int>)Slot(4))(Pointer, visual));

		public void SendMouse(MouseEventKind kind, bool leftDown, uint data, in Win32.Point point) =>
			Check(((delegate* unmanaged<nint, int, int, uint, Win32.Point, int>)Slot(5))(Pointer, (int)kind, leftDown ? 1 : 0, data, point));

		public void OnCursorChanged(Action handler) => Listen(9, CursorChangedId, _ => handler());
	}
}

internal sealed unsafe class WebViewCore(nint pointer) : ComObject(pointer)
{
	public static readonly Guid Id = new("6921f954-79b0-437f-a997-c85811897c68");

	private static readonly Guid ScriptAddedId = new("b99369f3-9b11-47b5-bc6f-8e7895fcea17");
	private static readonly Guid ProtocolCompletedId = new("5c4889f0-5ef6-4c5a-952c-d8f1b92d0574");
	private static readonly Guid NavigationCompletedId = new("d33a35bf-1c49-4f98-93ab-006e0533fe1c");
	private static readonly Guid MessageReceivedId = new("57213f19-00e6-49fa-8e07-898ea01ecbd2");
	private static readonly Guid NewWindowRequestedId = new("d4c185fe-c81c-4989-97af-2d3fa7ab5651");
	private static readonly Guid ProcessFailedId = new("79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1");

	public string Source => GetText(4);

	public void Navigate(ReadOnlySpan<char> uri) => Put(5, uri);

	public void Reload() => Call(31);

	public void PostJson(ReadOnlySpan<char> json) => Put(32, json);

	public void SetLowMemory(bool low) => Put(120, low);

	public void DisableBrowserFeatures() {
		using ComObject settings = new(Get(3));
		using Settings all = new(settings.Query(Settings.Id));
		all.DisableBrowserFeatures();
	}

	public void AllowFolder(ReadOnlySpan<char> host, ReadOnlySpan<char> folder) {
		fixed (char* hostText = Terminated(host), folderText = Terminated(folder))
			Check(((delegate* unmanaged<nint, char*, char*, int, int>)Slot(71))(Pointer, hostText, folderText, 1));
	}

	public void AddScript(ReadOnlySpan<char> script, Action<int> completed) {
		nint handler = ComCallback.Create(ScriptAddedId, (result, _) => completed(result));

		try {
			fixed (char* text = Terminated(script)) Check(((delegate* unmanaged<nint, char*, nint, int>)Slot(27))(Pointer, text, handler));
		}
		finally {
			Marshal.Release(handler);
		}
	}

	public void EnableProtocolDomain(ReadOnlySpan<char> method) {
		nint handler = ComCallback.Create(ProtocolCompletedId, static (_, _) => { });

		try {
			fixed (char* methodText = Terminated(method), parameters = "{}") Check(((delegate* unmanaged<nint, char*, char*, nint, int>)Slot(36))(Pointer, methodText, parameters, handler));
		}
		finally {
			Marshal.Release(handler);
		}
	}

	public void OnProtocolEvent(ReadOnlySpan<char> name, Action<string> handler) {
		nint found = 0;
		fixed (char* text = Terminated(name)) Check(((delegate* unmanaged<nint, char*, nint*, int>)Slot(42))(Pointer, text, &found));

		using ProtocolEvents events = new(found);
		events.OnReceived(handler);
	}

	public void OnNavigationCompleted(Action handler) => Listen(15, NavigationCompletedId, _ => handler());

	public void OnMessage(Action<string> handler) => Listen(34, MessageReceivedId, args => handler(new Arguments(args).Text(4)));

	public void OnNewWindow(Action<string> handler) => Listen(44, NewWindowRequestedId, args => {
		Arguments request = new(args);
		request.Set(6, true);
		handler(request.Text(3));
	});

	public void OnProcessFailed(Action<ProcessFailedKind> handler) => Listen(25, ProcessFailedId, args => handler((ProcessFailedKind)new Arguments(args).Number(3)));

	private sealed class Arguments(nint pointer) : ComObject(pointer)
	{
		public string Text(int slot) => GetText(slot);

		public int Number(int slot) => (int)Get(slot);

		public void Set(int slot, bool value) => Put(slot, value);
	}

	private sealed class ProtocolEvents(nint pointer) : ComObject(pointer)
	{
		private static readonly Guid ReceivedId = new("e2fda4be-5456-406c-a261-3d452138362c");

		public void OnReceived(Action<string> handler) => Listen(3, ReceivedId, args => handler(new Arguments(args).Text(3)));
	}

	private sealed class Settings(nint pointer) : ComObject(pointer)
	{
		public static readonly Guid Id = new("11cb3acd-9bc8-43b8-83bf-f40753714f87");

		private static ReadOnlySpan<int> BrowserFeatures => [10, 12, 14, 18, 24, 26, 28, 32];

		public void DisableBrowserFeatures() {
			foreach (int slot in BrowserFeatures) Put(slot, false);
		}
	}
}
