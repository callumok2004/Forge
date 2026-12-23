using System.Text.Json.Nodes;
using System.Text.Json;

namespace Forge.Core;

public sealed class Settings
{
	private const float ZoomStep = 1.2f;

	private const float MinZoomLevel = -8f;
	private const float MaxZoomLevel = 8f;

	public static Settings Current { get; private set; } = new();

	private string? _path;

	private JsonObject _raw = [];

	private bool _dirty;

	public float ZoomLevel { get; private set; }

	public float ZoomFactor => MathF.Pow(ZoomStep, ZoomLevel);

	public string[] EditorFontFamily { get; private set; } = ["JetBrains Mono", "Consolas", "Courier New"];

	public float EditorFontSize { get; private set; } = 14f;

	public float EditorLineHeight { get; private set; }

	public string[] UiFontFamily { get; private set; } = ["Geist", "Segoe WPC", "Segoe UI", "Tahoma"];

	public float UiFontSize { get; private set; } = 13f;

	public bool StickyScrollEnabled { get; private set; } = true;

	public int StickyScrollMaxLineCount { get; private set; } = 5;

	public bool BreadcrumbsEnabled { get; private set; } = true;

	public bool BreadcrumbsIcons { get; private set; } = true;

	public string BreadcrumbsFilePath { get; private set; } = "on";

	public string BreadcrumbsSymbolPath { get; private set; } = "on";

	public bool Folding { get; private set; } = true;

	public bool FoldingHighlight { get; private set; } = true;

	public bool FoldingByIndentation { get; private set; }

	public string ShowFoldingControls { get; private set; } = "mouseover";

	public bool SelectionHighlight { get; private set; } = true;

	public bool SelectionHighlightMultiline { get; private set; }

	public int SelectionHighlightMaxLength { get; private set; } = 200;

	public bool MinimapEnabled { get; private set; } = true;

	public string MinimapAutohide { get; private set; } = "none";

	public string MinimapSize { get; private set; } = "proportional";

	public string MinimapSide { get; private set; } = "right";

	public string MinimapShowSlider { get; private set; } = "mouseover";

	public int MinimapScale { get; private set; } = 1;

	public bool MinimapRenderCharacters { get; private set; } = true;

	public int MinimapMaxColumn { get; private set; } = 120;

	public bool MinimapShowRegionSectionHeaders { get; private set; } = true;

	public bool MinimapShowMarkSectionHeaders { get; private set; } = true;

	public string MinimapMarkSectionHeaderRegex { get; private set; } = @"\bMARK:\s*(?<separator>-?)\s*(?<label>.*)$";

	public float MinimapSectionHeaderFontSize { get; private set; } = 9f;

	public float MinimapSectionHeaderLetterSpacing { get; private set; } = 1f;

	public bool MouseWheelZoom { get; private set; }

	public string CursorBlinking { get; private set; } = "blink";

	public string CursorStyle { get; private set; } = "line";

	public string CursorSmoothCaretAnimation { get; private set; } = "off";

	public float CursorWidth { get; private set; }

	public string? DefaultTerminalProfile { get; private set; }

	public bool FontLigatures { get; private set; }

	public string[]? TerminalFontFamily { get; private set; }

	public float TerminalFontSize { get; private set; }

	public float TerminalLineHeight { get; private set; } = 1f;

	public bool TerminalLigatures { get; private set; }

	public string TerminalCursorStyle { get; private set; } = "block";

	public int TerminalScrollback { get; private set; } = 5000;

	public int TabSize { get; private set; } = 4;

	public bool SuggestDetailsVisible { get; private set; }

	public void SetSuggestDetailsVisible(bool visible) => SetValue("editor.suggest.expandDocs", visible ? true : null);

	public void SetMinimapEnabled(bool enabled) => SetValue("editor.minimap.enabled", enabled ? null : false);

	public void SetValue(string key, JsonNode? value) => SetValue(key, value, SettingsTarget.User);

	public void SetValue(string key, JsonNode? value, SettingsTarget target) {
		if (target == SettingsTarget.Workspace) {
			SetWorkspaceValue(key, value);
			return;
		}

		if (JsonNode.DeepEquals(value, _raw[key])) return;

		if (value is null) _raw.Remove(key);
		else _raw[key] = value;

		_dirty = true;
		Save();
		Rebuild();
	}

	public void AdjustZoom(float delta) => SetZoom(ZoomLevel + delta);

	public void ResetZoom() => SetZoom(0f);

	private void SetZoom(float level) {
		float clamped = Math.Clamp(level, MinZoomLevel, MaxZoomLevel);

		if (clamped == ZoomLevel) return;

		SetValue("window.zoomLevel", clamped == 0f ? null : MathF.Round(clamped, 2));
	}

	public void Save() {
		if (!_dirty || _path is null) return;

		if (Write(_path, _raw)) _dirty = false;
	}

	private static bool Write(string path, JsonObject root) {
		try {
			if (Path.GetDirectoryName(path) is { } directory) Directory.CreateDirectory(directory);

			string json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
			string temporary = path + ".tmp";
			File.WriteAllText(temporary, json);
			File.Move(temporary, path, overwrite: true);
			return true;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException) {
			return false;
		}
	}

	public static Settings Load(string path) {
		Settings settings = new() { _path = path };

		try {
			if (Read(path) is { } root) settings._raw = root;
		}
		catch (Exception exception) when (exception is IOException or JsonException
			or UnauthorizedAccessException) {
			settings._path = null;
		}

		settings._effective = (JsonObject)settings._raw.DeepClone();
		settings.Apply(settings._effective, Defaults);
		Current = settings;
		return settings;
	}

	private static readonly Settings Defaults = new();

	private static JsonObject? Read(string path) {
		if (!File.Exists(path)) return null;

		JsonNodeOptions nodeOptions = new() { PropertyNameCaseInsensitive = false };
		JsonDocumentOptions documentOptions = new() {
			CommentHandling = JsonCommentHandling.Skip,
			AllowTrailingCommas = true,
		};

		using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using StreamReader reader = new(stream);

		return JsonNode.Parse(reader.ReadToEnd(), nodeOptions, documentOptions) as JsonObject;
	}

	public event Action<IReadOnlyList<string>>? Changed;

	public JsonObject Snapshot() => (JsonObject)_effective.DeepClone();

	public IEnumerable<string> Keys => _effective.Select(static pair => pair.Key);

	public string? UserPath => _path;

	public JsonNode? UserValue(string key) => _raw[key];

	public JsonNode? WorkspaceValue(string key) => _workspace[key];

	public bool HasWorkspace => _workspaceRoot is not null;

	public string? WorkspaceSettingsPath => _workspaceRoot is { } root ? Forge.Core.WorkspaceConfig.PathFor(root, "settings.json") : null;

	private JsonObject _effective = [];

	private JsonObject _workspace = [];

	private string? _workspaceRoot;

	public void LoadWorkspace(string? root) {
		_workspaceRoot = root;
		Reload();
	}

	private void SetWorkspaceValue(string key, JsonNode? value) {
		if (WorkspaceSettingsPath is not { } path) return;

		JsonObject file;

		try {
			file = Read(path) ?? [];
		}
		catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) {
			return;
		}

		if (JsonNode.DeepEquals(value, file[key])) return;

		if (value is null) file.Remove(key);
		else file[key] = value?.DeepClone();

		if (Write(path, file)) Reload();
	}

	private FileSystemWatcher? _watcher;

	private Timer? _debounce;

	public void Watch(Action<Action> post) {
		if (_path is null || _watcher is not null || Path.GetDirectoryName(_path) is not { } directory) return;

		_debounce = new Timer(_ => post(Reload));
		_watcher = new FileSystemWatcher(directory, Path.GetFileName(_path)) {
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
		};

		FileSystemEventHandler changed = (_, _) => _debounce.Change(150, Timeout.Infinite);
		_watcher.Changed += changed;
		_watcher.Created += changed;
		_watcher.Renamed += (_, _) => _debounce.Change(150, Timeout.Infinite);
		_watcher.EnableRaisingEvents = true;
	}

	public void Reload() {
		try {
			if (_path is not null) _raw = Read(_path) ?? [];

			JsonObject workspace = [];

			if (_workspaceRoot is { } root) {
				foreach (string layer in Forge.Core.WorkspaceConfig.Layers(root, "settings.json")) {
					if (Read(layer) is not { } values) continue;

					foreach ((string key, JsonNode? value) in values) workspace[key] = value?.DeepClone();
				}
			}

			_workspace = workspace;
		}
		catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) {
			return;
		}

		Rebuild();
	}

	private void Rebuild() {
		JsonObject next = (JsonObject)_raw.DeepClone();

		foreach ((string key, JsonNode? value) in _workspace) next[key] = value?.DeepClone();

		List<string> changed = [];

		foreach ((string key, JsonNode? value) in next) {
			if (!JsonNode.DeepEquals(value, _effective[key])) changed.Add(key);
		}

		foreach ((string key, _) in _effective) {
			if (!next.ContainsKey(key)) changed.Add(key);
		}

		if (changed.Count == 0) return;

		_effective = next;
		Apply(next, Defaults);
		Changed?.Invoke(changed);
	}

	private void Apply(JsonObject root, Settings defaults) {
		ZoomLevel = Math.Clamp(Number(root, "window.zoomLevel", defaults.ZoomLevel), MinZoomLevel, MaxZoomLevel);
		EditorFontSize = Number(root, "editor.fontSize", defaults.EditorFontSize);
		EditorLineHeight = Number(root, "editor.lineHeight", defaults.EditorLineHeight);
		UiFontSize = Number(root, "window.uiFontSize", defaults.UiFontSize);
		TabSize = (int)Number(root, "editor.tabSize", defaults.TabSize);

		EditorFontFamily = FontStack(root, "editor.fontFamily", defaults.EditorFontFamily);
		UiFontFamily = FontStack(root, "window.uiFontFamily", defaults.UiFontFamily);
		StickyScrollEnabled = Boolean(root, "editor.stickyScroll.enabled", defaults.StickyScrollEnabled);
		StickyScrollMaxLineCount = Math.Clamp((int)Number(root, "editor.stickyScroll.maxLineCount", defaults.StickyScrollMaxLineCount), 1, 20);
		BreadcrumbsEnabled = Boolean(root, "breadcrumbs.enabled", defaults.BreadcrumbsEnabled);
		BreadcrumbsIcons = Boolean(root, "breadcrumbs.icons", defaults.BreadcrumbsIcons);
		BreadcrumbsFilePath = Choice(root, "breadcrumbs.filePath", defaults.BreadcrumbsFilePath, "on", "off", "last");
		BreadcrumbsSymbolPath = Choice(root, "breadcrumbs.symbolPath", defaults.BreadcrumbsSymbolPath, "on", "off", "last");
		Folding = Boolean(root, "editor.folding", defaults.Folding);
		FoldingHighlight = Boolean(root, "editor.foldingHighlight", defaults.FoldingHighlight);
		FoldingByIndentation = Choice(root, "editor.foldingStrategy", "auto", "auto", "indentation") == "indentation";
		ShowFoldingControls = Choice(root, "editor.showFoldingControls", defaults.ShowFoldingControls, "always", "never", "mouseover");
		SelectionHighlight = Boolean(root, "editor.selectionHighlight", defaults.SelectionHighlight);
		SelectionHighlightMultiline = Boolean(root, "editor.selectionHighlightMultiline", defaults.SelectionHighlightMultiline);
		SelectionHighlightMaxLength = Math.Max(0, (int)Number(root, "editor.selectionHighlightMaxLength", defaults.SelectionHighlightMaxLength));
		MinimapEnabled = Boolean(root, "editor.minimap.enabled", defaults.MinimapEnabled);
		MinimapAutohide = Choice(root, "editor.minimap.autohide", defaults.MinimapAutohide, "none", "mouseover", "scroll");
		MinimapSize = Choice(root, "editor.minimap.size", defaults.MinimapSize, "proportional", "fill", "fit");
		MinimapSide = Choice(root, "editor.minimap.side", defaults.MinimapSide, "left", "right");
		MinimapShowSlider = Choice(root, "editor.minimap.showSlider", defaults.MinimapShowSlider, "always", "mouseover");
		MinimapScale = Math.Clamp((int)Number(root, "editor.minimap.scale", defaults.MinimapScale), 1, 3);
		MinimapRenderCharacters = Boolean(root, "editor.minimap.renderCharacters", defaults.MinimapRenderCharacters);
		MinimapMaxColumn = (int)Number(root, "editor.minimap.maxColumn", defaults.MinimapMaxColumn);
		MinimapShowRegionSectionHeaders = Boolean(root, "editor.minimap.showRegionSectionHeaders", defaults.MinimapShowRegionSectionHeaders);
		MinimapShowMarkSectionHeaders = Boolean(root, "editor.minimap.showMarkSectionHeaders", defaults.MinimapShowMarkSectionHeaders);
		MinimapMarkSectionHeaderRegex = root["editor.minimap.markSectionHeaderRegex"] is JsonValue regex && regex.TryGetValue(out string? pattern) && IsValidRegex(pattern) ? pattern : defaults.MinimapMarkSectionHeaderRegex;
		MinimapSectionHeaderFontSize = Number(root, "editor.minimap.sectionHeaderFontSize", defaults.MinimapSectionHeaderFontSize);
		MinimapSectionHeaderLetterSpacing = Number(root, "editor.minimap.sectionHeaderLetterSpacing", defaults.MinimapSectionHeaderLetterSpacing);
		MouseWheelZoom = Boolean(root, "editor.mouseWheelZoom", defaults.MouseWheelZoom);
		FontLigatures = root["editor.fontLigatures"] is JsonValue ligatures && (ligatures.TryGetValue(out bool enabled) ? enabled : ligatures.TryGetValue(out string? features) && features.Length > 0 && !features.Contains("\"calt\" off") && features != "normal");
		TerminalFontFamily = FontStack(root, "terminal.integrated.fontFamily", []) is { Length: > 0 } terminalFamily ? terminalFamily : null;
		TerminalFontSize = Number(root, "terminal.integrated.fontSize", defaults.TerminalFontSize) is > 0f and float terminalSize ? Math.Clamp(terminalSize, 6f, 100f) : 0f;
		TerminalLineHeight = Math.Max(1f, Number(root, "terminal.integrated.lineHeight", defaults.TerminalLineHeight));
		TerminalLigatures = Boolean(root, "terminal.integrated.fontLigatures.enabled", defaults.TerminalLigatures);
		TerminalCursorStyle = Choice(root, "terminal.integrated.cursorStyle", defaults.TerminalCursorStyle, "block", "line", "underline");
		TerminalScrollback = Math.Clamp((int)Number(root, "terminal.integrated.scrollback", defaults.TerminalScrollback), 0, 1_000_000);
		CursorBlinking = Choice(root, "editor.cursorBlinking", defaults.CursorBlinking, "blink", "smooth", "phase", "expand", "solid");
		CursorStyle = Choice(root, "editor.cursorStyle", defaults.CursorStyle, "line", "block", "underline", "line-thin", "block-outline", "underline-thin");
		CursorSmoothCaretAnimation = Choice(root, "editor.cursorSmoothCaretAnimation", defaults.CursorSmoothCaretAnimation, "off", "explicit", "on");
		CursorWidth = Math.Max(0f, Number(root, "editor.cursorWidth", defaults.CursorWidth));
		SuggestDetailsVisible = Boolean(root, "editor.suggest.expandDocs", defaults.SuggestDetailsVisible);

		DefaultTerminalProfile = root["terminal.integrated.defaultProfile.windows"] is JsonValue profile && profile.TryGetValue(out string? name) ? name : defaults.DefaultTerminalProfile;
	}

	public JsonNode? GetRaw(string key) => _effective[key]?.DeepClone();

	public string? GetString(string key) =>
		_effective[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

	public bool? GetBoolean(string key) =>
		_effective[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;

	public bool? GetBoolean(string key, string? language) =>
		Override(key, language) is JsonValue value && value.TryGetValue(out bool flag) ? flag : GetBoolean(key);

	public string? GetString(string key, string? language) =>
		Override(key, language) is JsonValue value && value.TryGetValue(out string? text) ? text : GetString(key);

	private JsonNode? Override(string key, string? language) => language is { Length: > 0 } && _effective[$"[{language}]"] is JsonObject scope ? scope[key] : null;

	public int? GetInt32(string key) =>
		_effective[key] is JsonValue value && value.TryGetValue(out double number) ? (int)number : null;

	public string[]? GetStringArray(string key) {
		if (_effective[key] is not JsonArray array) return null;

		List<string> values = [with(array.Count)];

		foreach (JsonNode? item in array) {
			if (item is JsonValue value && value.TryGetValue(out string? text)) values.Add(text);
		}

		return [.. values];
	}

	private static float Number(JsonObject root, string key, float fallback) =>
		root[key] is JsonValue value && value.TryGetValue(out double number) ? (float)number : fallback;

	private static string Choice(JsonObject root, string key, string fallback, params ReadOnlySpan<string> allowed) {
		if (root[key] is not JsonValue value || !value.TryGetValue(out string? text)) return fallback;

		foreach (string option in allowed) {
			if (option == text) return option;
		}

		return fallback;
	}

	private static bool IsValidRegex(string pattern) {
		try {
			_ = new System.Text.RegularExpressions.Regex(pattern);
			return true;
		}
		catch (ArgumentException) {
			return false;
		}
	}

	private static bool Boolean(JsonObject root, string key, bool fallback) =>
		root[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : fallback;

	private static string[] FontStack(JsonObject root, string key, string[] fallback) {
		if (root[key] is not JsonValue value || !value.TryGetValue(out string? stack) || stack is null) {
			return fallback;
		}

		List<string> families = [];

		foreach (string part in stack.Split(',')) {
			string family = part.Trim().Trim('\'', '"');

			if (family.Length == 0 || IsGenericFamily(family)) continue;

			families.Add(family);
		}

		return families.Count > 0 ? [.. families] : fallback;
	}

	private static bool IsGenericFamily(string family) =>
		family.Equals("monospace", StringComparison.OrdinalIgnoreCase) ||
		family.Equals("sans-serif", StringComparison.OrdinalIgnoreCase) ||
		family.Equals("serif", StringComparison.OrdinalIgnoreCase) ||
		family.Equals("system-ui", StringComparison.OrdinalIgnoreCase);
}

public enum SettingsTarget : byte
{
	User,
	Workspace,
}
