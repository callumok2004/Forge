using System.Drawing;
using System.Runtime.InteropServices;

using Forge.Core;
using Forge.Core.Native;
using Forge.Common.Render;
using Forge.Common.Webview;

using Microsoft.Web.WebView2.Core;

namespace Forge.Webview;

public sealed class WebviewHost(nint window, ICompositionHost composition, string userDataFolder, Action<Action> post)
	: IWebviewHost, IDisposable
{
	private const string BrowserArguments =
		"--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection,Translate " +
		"--enable-features=NetworkServiceInProcess2 " +
		"--renderer-process-limit=1 --disable-background-timer-throttling " +
		"--js-flags=--max-old-space-size=192";

	private const string VirtualHost = "forge-webview";

	private const string PageHost = "forge-view";

	private const string IndexUrl = "https://forge-view/index.html";

	private const string ApiScript = """
		(function () {
			if (window.acquireVsCodeApi) return;

			let acquired = false;
			let state = undefined;

			try {
				const stored = window.sessionStorage.getItem("forge.webview.state");
				if (stored) state = JSON.parse(stored);
			}
			catch { }

			const encode = function (value) {
				if (value === null || typeof value !== "object") return value;

				if (value instanceof ArrayBuffer || ArrayBuffer.isView(value)) {
					const bytes = value instanceof ArrayBuffer ? new Uint8Array(value) : new Uint8Array(value.buffer, value.byteOffset, value.byteLength);
					let binary = "";
					for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
					return { $$forgeBuffer$$: btoa(binary), type: value instanceof ArrayBuffer ? "ArrayBuffer" : value.constructor.name };
				}

				if (Array.isArray(value)) return value.map(encode);
				if (typeof value.toJSON === "function") return value;

				const result = {};
				for (const key of Object.keys(value)) result[key] = encode(value[key]);
				return result;
			};

			const decode = function (value) {
				if (value === null || typeof value !== "object") return value;
				if (Array.isArray(value)) return value.map(decode);

				if (typeof value.$$forgeBuffer$$ === "string") {
					const binary = atob(value.$$forgeBuffer$$);
					const bytes = new Uint8Array(binary.length);
					for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
					const View = value.type !== "ArrayBuffer" && typeof window[value.type] === "function" ? window[value.type] : null;
					return View ? new View(bytes.buffer) : bytes.buffer;
				}

				for (const key of Object.keys(value)) value[key] = decode(value[key]);
				return value;
			};

			window.acquireVsCodeApi = function () {
				if (acquired) throw new Error("An instance of the VS Code API has already been acquired");

				acquired = true;

				return {
					postMessage: function (message, transfer) {
						window.chrome.webview.postMessage(encode(message));
					},
					getState: function () {
						return state;
					},
					setState: function (value) {
						state = value;

						try {
							window.sessionStorage.setItem("forge.webview.state", JSON.stringify(value));
						}
						catch { }

						return value;
					},
				};
			};

			window.chrome.webview.addEventListener("message", function (event) {
				window.postMessage(decode(event.data), "*");
			});

			const applyKind = function () {
				if (!document.body) return;

				document.body.classList.add("vscode-dark");
				document.body.dataset.vscodeThemeKind = "vscode-dark";
				document.body.dataset.vscodeThemeName = "Forge Dark";
			};

			if (document.readyState === "loading") {
				document.addEventListener("DOMContentLoaded", applyKind);
			}
			else applyKind();
		})();
		""";

	private sealed class View
	{
		public string Html = string.Empty;
		public string? Overrides;
		public string? Root;
		public PixelRect Bounds;
		public bool Wanted;
		public bool Loaded;
		public CoreWebView2CompositionController? Controller;
		public nint Visual;
		public List<string>? Queued;
	}

	private Action? _cursorChanged;
	private nint _cursor;

	public nint GetCursor() => _cursor;

	public void OnCursorChanged(Action handler) => _cursorChanged += handler;

	public void SendMouse(string id, WebviewMouse kind, int x, int y, int delta) {
		if (!_views.TryGetValue(id, out View? view) || view is not { Wanted: true, Controller: { } controller }) return;

		try {
			if (kind == WebviewMouse.LeftDown) {
				controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
				_leftDown = true;
			}
			else if (kind == WebviewMouse.LeftUp) _leftDown = false;

			if (kind == WebviewMouse.Leave && _leftDown) return;

			CoreWebView2MouseEventVirtualKeys keys = _leftDown ? CoreWebView2MouseEventVirtualKeys.LeftButton : CoreWebView2MouseEventVirtualKeys.None;
			controller.SendMouseInput(Kind(kind), keys, kind == WebviewMouse.Wheel ? (uint)delta : 0u, new Point(x, y));
		}
		catch (Exception exception) when (exception is COMException or InvalidOperationException) {
		}
	}

	private static CoreWebView2MouseEventKind Kind(WebviewMouse kind) => kind switch {
		WebviewMouse.LeftDown => CoreWebView2MouseEventKind.LeftButtonDown,
		WebviewMouse.LeftUp => CoreWebView2MouseEventKind.LeftButtonUp,
		WebviewMouse.Wheel => CoreWebView2MouseEventKind.Wheel,
		WebviewMouse.Leave => CoreWebView2MouseEventKind.Leave,
		_ => CoreWebView2MouseEventKind.Move,
	};

	private void Place(View view) {
		if (view.Visual == 0) return;

		PixelRect bounds = view.Bounds;
		composition.SetVisualBounds(view.Visual, bounds.Left, bounds.Top, bounds.Width, bounds.Height);

		if (view.Controller is { } controller) controller.Bounds = new Rectangle(bounds.Left, bounds.Top, Math.Max(bounds.Width, 0), Math.Max(bounds.Height, 0));

		composition.Commit();
	}

	private readonly Dictionary<string, View> _views = new(StringComparer.Ordinal);

	private bool _leftDown;

	private CoreWebView2Environment? _environment;
	private bool _creating;
	private bool _unavailable;
	private bool _disposed;

	public string ThemeCss { get; set; } = string.Empty;

	private Action<string, string>? _message;
	private Action<string>? _failure;

	public void OnMessage(Action<string, string> handler) => _message += handler;

	public void OnFailure(Action<string> handler) => _failure += handler;

	public bool Trace {
		get;
		set {
			field = value;

			if (value) Directory.CreateDirectory(userDataFolder);
		}
	}

	public bool IsAvailable() {
		if (_unavailable) return false;

		try {
			return CoreWebView2Environment.GetAvailableBrowserVersionString() is { Length: > 0 };
		}
		catch (Exception exception) when (exception is WebView2RuntimeNotFoundException or DllNotFoundException
			or EntryPointNotFoundException) {
			_unavailable = true;
			return false;
		}
	}

	public bool IsShowing(string id) => _views.TryGetValue(id, out View? view) && view is { Wanted: true, Loaded: true };

	public void Show(string id, string html, string? rootDirectory, PixelRect bounds, string? extensionId = null) {
		if (_disposed || _unavailable) return;

		View view = Track(id);
		view.Overrides = WebviewTheme.OverridesFor(extensionId);

		bool changed = !string.Equals(view.Html, html, StringComparison.Ordinal);

		view.Html = html;
		view.Root = rootDirectory;
		view.Bounds = bounds;
		view.Wanted = true;

		if (view.Controller is { } controller) {
			Place(view);
			controller.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
			controller.IsVisible = view.Loaded;

			if (changed) Navigate(id, view);

			return;
		}

		EnsureEnvironment();
		CreateController(id, view);
	}

	public void Forget(string id) {
		if (_views.TryGetValue(id, out View? view)) view.Html = string.Empty;
	}

	private float _zoom = 1f;

	public void SetZoom(float factor) {
		_zoom = Math.Clamp(factor, 0.25f, 5f);

		foreach (View view in _views.Values) {
			if (view.Controller is { } controller) controller.ZoomFactor = _zoom;
		}
	}

	public void ReleaseFocus() => Win32.SetFocus(window);

	public void SetBounds(string id, PixelRect bounds) {
		if (!_views.TryGetValue(id, out View? view) || view.Bounds.Equals(bounds)) return;

		view.Bounds = bounds;

		if (view.Controller is not null && view.Wanted) Place(view);
	}

	public void Hide(string id) {
		if (!_views.TryGetValue(id, out View? view)) return;

		Conceal(view);
	}

	public void HideAll() {
		foreach (View view in _views.Values) Conceal(view);
	}

	private static void Conceal(View view) {
		view.Wanted = false;

		if (view.Controller is not { } controller) return;

		controller.IsVisible = false;
		controller.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
	}

	public void PostMessage(string id, string json) {
		if (!_views.TryGetValue(id, out View? view)) {
			if (Trace) Fail($"dropped [{id}] {json.Length} bytes, no such view");

			return;
		}

		if (view is { Loaded: true, Controller.CoreWebView2: { } core }) {
			if (Trace) Fail($"deliver [{id}] {json.Length} bytes");

			try {
				core.PostWebMessageAsJson(json);
			}
			catch (Exception exception) when (exception is ArgumentException or COMException
				or InvalidOperationException) {
				Fail($"Could not deliver a {json.Length} byte message to {id}: {exception.Message}");
			}

			return;
		}

		if (Trace) Fail($"queue [{id}] {json.Length} bytes (loaded: {view.Loaded}, controller: {view.Controller is not null})");

		(view.Queued ??= []).Add(json);
	}

	public void Dispose() {
		if (_disposed) return;

		_disposed = true;

		foreach (View view in _views.Values) Release(view, composition);

		_views.Clear();
		_environment = null;
	}

	private View Track(string id) {
		if (_views.TryGetValue(id, out View? existing)) return existing;

		View created = new();
		_views[id] = created;

		return created;
	}

	private static Rectangle ToRectangle(in PixelRect bounds) =>
		new(bounds.Left, bounds.Top, Math.Max(bounds.Right - bounds.Left, 0),
			Math.Max(bounds.Bottom - bounds.Top, 0));

	private void EnsureEnvironment() {
		if (_environment is not null || _creating || _unavailable) return;

		if (!IsAvailable()) {
			Fail("The WebView2 runtime is not installed.");
			return;
		}

		_creating = true;

		Theming.Color background = Theming.Theme.SidebarBackground;
		Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", $"FF{(int)(background.R * 255f):X2}{(int)(background.G * 255f):X2}{(int)(background.B * 255f):X2}");

		CoreWebView2EnvironmentOptions options = new() {
			AdditionalBrowserArguments = BrowserArguments,
			AreBrowserExtensionsEnabled = false,
		};

		CoreWebView2Environment.CreateAsync(null, DataFolder, options).ContinueWith(finished => post(() => {
			if (finished.IsFaulted) {
				_creating = false;

				if (MoveToPrivateFolder(finished.Exception?.GetBaseException())) return;

				Fail(Describe($"create environment in {DataFolder}", finished.Exception?.GetBaseException()));
				return;
			}

			_creating = false;
			_environment = finished.Result;

			foreach (KeyValuePair<string, View> pair in _views) {
				if (pair.Value is { Wanted: true, Controller: null }) CreateController(pair.Key, pair.Value);
			}
		}), TaskScheduler.Default);
	}

	private const int InvalidState = unchecked((int)0x8007139F);

	private bool MoveToPrivateFolder(Exception? exception) {
		if (exception is not COMException { HResult: InvalidState }) return false;

		if (_privateFolder is not null) return _creating || _environment is not null;

		RemoveStaleFolders();
		_privateFolder = $"{userDataFolder}-{Environment.ProcessId}";
		_environment = null;
		EnsureEnvironment();
		return true;
	}

	private void RemoveStaleFolders() {
		string? parent = Path.GetDirectoryName(userDataFolder);

		if (parent is null || !Directory.Exists(parent)) return;

		string prefix = Path.GetFileName(userDataFolder) + "-";

		foreach (string folder in Directory.EnumerateDirectories(parent, prefix + "*")) {
			if (!int.TryParse(Path.GetFileName(folder).AsSpan(prefix.Length), out int owner) || IsRunning(owner)) continue;

			try {
				Directory.Delete(folder, recursive: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			}
		}

		static bool IsRunning(int processId) {
			try {
				using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(processId);
				return !process.HasExited;
			}
			catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
				return false;
			}
		}
	}

	private string? _privateFolder;

	private string DataFolder => _privateFolder ?? userDataFolder;

	private void CreateController(string id, View view) {
		if (_environment is not { } environment || view.Controller is not null) return;

		if (view.Visual == 0) view.Visual = composition.CreateVisual();

		Complete("create controller", environment.CreateCoreWebView2CompositionControllerAsync(window), controller => {
			if (_disposed || !view.Wanted) {
				controller.Close();
				return;
			}

			view.Controller = controller;
			controller.RootVisualTarget = Marshal.GetObjectForIUnknown(view.Visual);
			controller.CursorChanged += (_, _) => {
				_cursor = controller.Cursor;
				_cursorChanged?.Invoke();
			};

			Configure(id, view, controller);

			Place(view);
			controller.ZoomFactor = _zoom;
			controller.IsVisible = false;

			ReleaseFocus();

			Complete("add api script", controller.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(ApiScript),
				_ => Navigate(id, view));
		});
	}

	private void Configure(string id, View view, CoreWebView2CompositionController controller) {
		CoreWebView2 core = controller.CoreWebView2;
		CoreWebView2Settings settings = core.Settings;

		settings.AreDefaultContextMenusEnabled = false;
		settings.AreBrowserAcceleratorKeysEnabled = false;
		settings.IsStatusBarEnabled = false;
		settings.IsSwipeNavigationEnabled = false;
		settings.IsZoomControlEnabled = false;
		settings.AreDevToolsEnabled = false;
		settings.IsGeneralAutofillEnabled = false;
		settings.IsPasswordAutosaveEnabled = false;

		Theming.Color background = Theming.Theme.SidebarBackground;
		controller.DefaultBackgroundColor = Color.FromArgb(255, (int)(background.R * 255f), (int)(background.G * 255f), (int)(background.B * 255f));

		core.SetVirtualHostNameToFolderMapping(PageHost, PageDirectory(id),
			CoreWebView2HostResourceAccessKind.Allow);

		if (view.Root is { Length: > 0 } root && Directory.Exists(root)) {
			core.SetVirtualHostNameToFolderMapping(VirtualHost, root,
				CoreWebView2HostResourceAccessKind.Allow);
		}

		core.WebMessageReceived += (_, args) => {
			string payload;

			try {
				payload = args.WebMessageAsJson;
			}
			catch (ArgumentException) {
				return;
			}

			_message?.Invoke(id, payload);
		};

		core.NavigationCompleted += (_, _) => {
			view.Loaded = true;

			if (view.Wanted && !controller.IsVisible) {
				Place(view);
				controller.IsVisible = true;
			}

			if (Trace) Fail($"loaded [{id}], flushing {view.Queued?.Count ?? 0} queued");

			if (view.Queued is not { Count: > 0 } queued) return;

			foreach (string json in queued) core.PostWebMessageAsJson(json);

			queued.Clear();
		};

		core.NewWindowRequested += (_, args) => {
			args.Handled = true;

			if (args.Uri is { Length: > 0 } uri) OpenExternally(uri);
		};

		_ = core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");

		core.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown").DevToolsProtocolEventReceived +=
			(_, args) => Fail($"[{id}] page error: {Shorten(args.ParameterObjectAsJson)}");

		if (Trace) {
			_ = core.CallDevToolsProtocolMethodAsync("Log.enable", "{}");

			core.GetDevToolsProtocolEventReceiver("Runtime.consoleAPICalled").DevToolsProtocolEventReceived +=
				(_, args) => Fail($"console {Shorten(args.ParameterObjectAsJson)}");

			core.GetDevToolsProtocolEventReceiver("Log.entryAdded").DevToolsProtocolEventReceived +=
				(_, args) => Fail($"log {Shorten(args.ParameterObjectAsJson)}");
		}

		core.ProcessFailed += (_, args) => {
			view.Loaded = false;
			Fail($"Webview process failed: {args.ProcessFailedKind}.");
		};
	}

	private void Navigate(string id, View view) {
		if (view.Controller?.CoreWebView2 is not { } core) return;

		if (Trace) Fail($"navigate {view.Html.Length} bytes");

		view.Loaded = false;

		if (view.Controller is { IsVisible: true } visible) visible.IsVisible = false;

		try {
			File.WriteAllText(Path.Combine(PageDirectory(id), "index.html"), WithTheme(view.Html, view.Overrides));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			Fail($"Could not stage the page for {id}: {exception.Message}");
			return;
		}

		if (string.Equals(core.Source, IndexUrl, StringComparison.Ordinal)) core.Reload();
		else core.Navigate(IndexUrl);
	}

	private string PageDirectory(string id) {
		string directory = Path.Combine(userDataFolder, "pages", Sanitise(id));

		Directory.CreateDirectory(directory);

		return directory;
	}

	private static string Sanitise(string id) {
		Span<char> buffer = stackalloc char[id.Length];

		for (int i = 0; i < id.Length; i++) {
			buffer[i] = char.IsLetterOrDigit(id[i]) || id[i] is '-' or '_' ? id[i] : '_';
		}

		return new string(buffer);
	}

	private string WithTheme(string html, string? overrides) {
		string nonce = NonceOf(html);
		string nonceAttribute = nonce.Length > 0 ? $" nonce=\"{nonce}\"" : string.Empty;

		if (overrides is not null) {
			string overrideStyle = $"<style id=\"_forgeOverrides\"{nonceAttribute}>{overrides}</style>";
			int headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);

			html = headEnd < 0 ? overrideStyle + html : html[..headEnd] + overrideStyle + html[headEnd..];
		}

		string prologue = $"<base href=\"https://{VirtualHost}/\"><style id=\"forge-theme\"{nonceAttribute}>{ThemeCss}</style>";

		int head = html.IndexOf("<head", StringComparison.OrdinalIgnoreCase);

		if (head < 0) return prologue + html;

		int close = html.IndexOf('>', head);

		return close < 0 ? prologue + html : html[..(close + 1)] + prologue + html[(close + 1)..];
	}

	private static string NonceOf(string html) {
		const string marker = "nonce-";

		int start = html.IndexOf(marker, StringComparison.Ordinal);

		if (start < 0) return string.Empty;

		start += marker.Length;
		int end = start;

		while (end < html.Length && (char.IsLetterOrDigit(html[end]) || html[end] is '+' or '/' or '=' or '-' or '_')) {
			end++;
		}

		return html[start..end];
	}

	private static string Shorten(string value) => value.Length > 600 ? value[..600] + "..." : value;

	private static void Release(View view, ICompositionHost composition) {
		if (view.Controller is { } controller) {
			view.Controller = null;

			try {
				controller.IsVisible = false;
				controller.Close();
			}
			catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException) {
			}
		}

		if (view.Visual == 0) return;

		composition.DestroyVisual(view.Visual);
		view.Visual = 0;
	}

	private static string Describe(string operation, Exception? exception) =>
		exception is null ? $"{operation} failed." : $"{operation} failed: {exception.GetType().Name} 0x{exception.HResult:X8} {exception.Message}";

	private void Complete<T>(string operation, Task<T> task, Action<T> continuation) =>
		task.ContinueWith(finished => post(() => {
			if (finished.IsFaulted) {
				_creating = false;

				if (MoveToPrivateFolder(finished.Exception?.GetBaseException())) return;

				Fail(Describe(operation, finished.Exception?.GetBaseException()));
				return;
			}

			try {
				continuation(finished.Result);
			}
			catch (Exception exception) when (exception is COMException or InvalidOperationException
				or ObjectDisposedException) {
				Fail(Describe(operation, exception));
			}
		}), TaskScheduler.Default);

	private void Fail(string reason) {
		if (Trace) {
			try {
				File.AppendAllText(Path.Combine(userDataFolder, "webview.log"),
					$"{DateTime.Now:HH:mm:ss.fff} {reason}{Environment.NewLine}");
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
				or DirectoryNotFoundException) {
			}
		}

		_failure?.Invoke(reason);
	}

	private static void OpenExternally(string uri) {
		try {
			using System.Diagnostics.Process? _ = System.Diagnostics.Process.Start(
				new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception
			or InvalidOperationException) {
		}
	}
}
