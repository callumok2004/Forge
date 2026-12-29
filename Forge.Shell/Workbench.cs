using Forge.VSCode;
using Forge.Commands;
using Forge.Common.Commands;
using Forge.Common.Debug;
using Forge.Common.Editor;
using Forge.Common.Extensions;
using Forge.Common.Git;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core;
using Forge.Editor;
using Forge.Extensions.Discord;
using Forge.Extensions.TrailingSpaces;
using Forge.Extensions;
using Forge.Git;
using Forge.Language;
using Forge.Render;
using Forge.Search;
using Forge.Text;
using Forge.Theming;
using Forge.UI.Controls;
using Forge.UI;
using Forge.Workspace;

namespace Forge.Shell;

public sealed partial class Workbench(float scale) : IEditorHost, IDisposable
{
	private List<Document> _documents => Group.Documents;

	private List<TextView> _views => Group.Views;

	private List<EditorPane?> _panes => Group.Panes;

	private const int LargeDocumentChars = 4 * 1024 * 1024;

	private float _scale = scale;

	public float Scale {
		get => _scale;
		set => _scale = value;
	}

	public TitleBar TitleBar { get; } = new();

	public Forge.Core.GlobalMemory? Memory { get; set; }

	public ActivityBar ActivityBar { get; } = new();

	public Sidebar Sidebar { get; } = new();

	public StatusBar StatusBar { get; } = new();

	public QuickInput QuickInput { get; } = new();

	public QuickOpen QuickOpen => field ??= new QuickOpen(OpenFile);

	public CommandPalette Palette => field ??= new CommandPalette(Registry, static command => Common.UI.Panel.Ui?.PostCommand(command.GetId(), null));

	public FindWidget Find { get; } = new();

	public PanelPart Panel { get; } = new();

	public AuxiliaryBar Auxiliary { get; } = new();

	public Common.Webview.IWebviewHost Webviews { get; set; } = Common.Webview.NullWebviewHost.Instance;

	public IntelliSense? IntelliSense { get; set; }

	public string? ActiveFilePath => ActiveDocument?.Path;

	public string? GetActiveFilePath() => ActiveFilePath;

	public IDocument? GetActiveDocument() => ActiveDocument;

	public ITextView? GetActiveView() => ActiveView;

	public IReadOnlyList<Document> Documents => _documents;

	public int ActiveIndex {
		get => Group.ActiveIndex;
		private set => Group.ActiveIndex = value;
	}

	public Document? ActiveDocument => Group.ActiveDocument;

	public TextView? ActiveView => Group.ActiveView;

	public EditorPane? ActivePane => Group.ActivePane;

	public EditorPane? FindPaneAt(int index) => (uint)index < (uint)_panes.Count ? _panes[index] : null;

	public EditorPane? FindPane(string id) {
		foreach (EditorGroup group in Groups)
			foreach (EditorPane? pane in group.Panes)
				if (pane is not null && pane.Id == id) return pane;

		return null;
	}

	public void OpenPane(EditorPane pane, bool background = false) {
		foreach (EditorGroup group in Groups) {
			int existing = group.Panes.FindIndex(candidate => candidate?.Id == pane.Id);

			if (existing < 0) continue;
			if (background) return;

			ActivateGroup(group);
			Activate(existing);
			return;
		}

		bool behind = background && ActiveIndex >= 0;
		_documents.Add(Document.Untitled(pane.Title, string.Empty));
		_views.Add(new TextView(_documents[^1].Buffer));
		_panes.Add(pane);

		if (behind) return;

		ActiveIndex = _documents.Count - 1;
		SyncBreadcrumbs();
	}

	public void OpenPaneBeside(EditorPane pane) {
		EditorGroup source = Group;

		if (!Groups.Any(group => group.Panes.Exists(candidate => candidate?.Id == pane.Id))) ActivateGroup(Groups.FirstOrDefault(group => !ReferenceEquals(group, source)) ?? AddGroup(source, SplitDirection.Right));

		OpenPane(pane);
		FocusGroup(source);
	}

	public void ClosePane(string id) {
		foreach (EditorGroup group in Groups) {
			int index = group.Panes.FindIndex(pane => pane?.Id == id);

			if (index < 0) continue;

			Close(group, index);
			return;
		}
	}

	public bool ShowSidebar { get; set; } = true;

	public bool PanelFocused {
		get => Panel.HasFocusWithin;
		set {
			if (value) Panel.FocusActive();
			else FocusEditor?.Invoke();
		}
	}

	public Action? FocusEditor { get; set; }

	public ProcessExplorer? ProcessExplorer { get; set; }

	public bool ShowMinimap { get; set; } = true;

	public string? RootPath { get; set; }

	public string? BranchName { get; set; }

	public GitRepositories? Repositories { get; set; }

	private IGitRepository? _activeRepository;

	public IGitRepository? Repository {
		get {
			if (Repositories?.GetAll() is not { Count: > 0 } all) return null;

			return _activeRepository is { } active && all.Contains(active) ? active : all[0];
		}
	}

	public IGitRepository? RepositoryFor(string? path) => path is { Length: > 0 } && !path.Contains("://", StringComparison.Ordinal) ? Repositories?.For(path) : null;

	public event Action? ActiveRepositoryChanged;

	public void FocusRepository(IGitRepository? repository) {
		if (repository is null || ReferenceEquals(repository, _activeRepository)) return;

		_activeRepository = repository;
		ActiveRepositoryChanged?.Invoke();
	}

	public void TrackActiveEditorRepository() {
		if (RepositoryFor(ActiveDocument?.SourcePath) is { } repository) FocusRepository(repository);
	}

	public IGitRepository? CommandRepository { get; set; }

	public IExtensionRegistry? Extensions { get; set; }

	public IExtensionHost? ExtensionHost { get; set; }

	public WorkbenchViews? Views { get; set; }

	public VSCodeBridge? VSCode { get; set; }

	public Forge.Core.ExtensionEnablement? Enablement { get; set; }

	public ExtensionCatalog? Catalog { get; set; }

	public ExtensionHostSync? ExtensionSync { get; set; }

	public void SyncEditorActions() {
		List<(string Command, string Title, Codicon Icon)> actions = [];

		foreach (VSCodeBridge.EditorAction action in VSCode?.EditorTitleActions ?? []) {
			actions.Add((action.Command, action.Title, action.Icon is { } icon && Forge.UI.Controls.Label.TryParseIcon(icon, out Codicon parsed) ? parsed : Codicon.Run));
		}

		foreach (EditorGroup group in Groups) group.Tabs.SetActions([.. actions, (SplitCommand, "Split Editor Right (Ctrl+\\)", Codicon.SplitHorizontal)]);
	}

	public Action<string>? CommandInvoked;

	public bool RunCommand(string id, ICommandHost host) {
		CommandInvoked?.Invoke(id);
		return Registry.Execute(id, host);
	}


	public Func<string, int, BreakpointMark>? BreakpointMarkFor { get; set; }

	public Func<string, int>? ExecutionLineFor { get; set; }

	public Func<string?>? ExecutionTiming { get; set; }


	public TrailingSpacesExtension? TrailingSpaces { get; set; }

	public DiscordPresenceExtension? Presence { get; set; }

	private Action<DocumentEvent, string, string?>[] _documentObservers = [];

	public void ObserveDocuments(Action<DocumentEvent, string, string?> observer) => Post(() => {
		foreach (Document document in AllDocuments) {
			if (document.Path is { } path && _publishedVersions.ContainsKey(path)) observer(DocumentEvent.Opened, path, document.Buffer.GetText());
		}

		_documentObservers = [.. _documentObservers, observer];
	});

	private readonly Dictionary<string, int> _publishedVersions = [with(StringComparer.OrdinalIgnoreCase)];

	private void PublishDocument(DocumentEvent kind, string path, string? text) {
		foreach (Action<DocumentEvent, string, string?> observer in _documentObservers.AsSpan()) {
			observer(kind, path, text);
		}
	}

	private string? _caretPath;
	private int _caretLine = -1;

	public void PublishActiveDocument() {
		if (ActiveDocument is not { } document) return;

		Publish(document);

		if (_documentObservers.Length == 0 || document.Path is not { } path || ActiveView is not { } view) return;

		int line = view.CaretLine;

		if (line == _caretLine && string.Equals(path, _caretPath, StringComparison.OrdinalIgnoreCase)) return;

		_caretPath = path;
		_caretLine = line;
		PublishDocument(DocumentEvent.CaretMoved, path, null);
	}

	public void Publish(Document document) {
		if (_documentObservers.Length == 0 || document.Path is not { } path) return;

		int version = document.Buffer.Version;

		if (_publishedVersions.TryGetValue(path, out int published)) {
			if (published == version) return;

			_publishedVersions[path] = version;
			PublishDocument(DocumentEvent.Changed, path, document.Buffer.GetText());
			return;
		}

		_publishedVersions[path] = version;
		PublishDocument(DocumentEvent.Opened, path, document.Buffer.GetText());
	}

	public void RefreshDiff(Action refreshed) {
		foreach (EditorGroup group in Groups) {
			if (group.ActiveFilePath is not { } path || RepositoryFor(path) is not { } repository) {
				group.Diff.Clear();
				continue;
			}

			ThreadPool.UnsafeQueueUserWorkItem(_ => {
				group.Diff.Refresh(repository, path);
				refreshed();
			}, null);
		}
	}

	public void RefreshGitDiffs(Action refreshed) {
		List<(Document Document, DiffEditor Diff, string Root, string OriginalSpec, string? ModifiedSpec)> targets = [];

		foreach ((TextView view, DiffEditor diff) in _diffEditors) {
			if (DocumentOf(view) is not { DiffOriginalUri: { } original } shown || GitSpec(original) is not { } originalSpec) continue;

			string? modifiedSpec = shown.VirtualUri is { } uri && GitSpec(uri) is { } spec ? spec.Spec : null;
			targets.Add((shown, diff, originalSpec.Root, originalSpec.Spec, modifiedSpec));
		}

		if (targets.Count == 0) return;

		ThreadPool.UnsafeQueueUserWorkItem(_ => {
			List<(Document, DiffEditor, string, string?)> texts = [];

			foreach ((Document document, DiffEditor diff, string root, string originalSpec, string? modifiedSpec) in targets) texts.Add((document, diff, GitText(root, originalSpec), modifiedSpec is null ? null : GitText(root, modifiedSpec)));

			Post(() => {
				foreach ((Document document, DiffEditor diff, string original, string? modified) in texts) {
					if (!IsOpen(document)) continue;

					if (!string.Equals(diff.Original.Buffer.GetText(), original, StringComparison.Ordinal)) diff.ReplaceOriginal(original);

					if (modified is not null && !string.Equals(document.Buffer.GetText(), modified, StringComparison.Ordinal)) {
						bool readOnly = document.Buffer.ReadOnly;
						document.Buffer.ReadOnly = false;
						document.Buffer.ReplaceChanged(document.Buffer.GetText(), modified);
						document.Buffer.ReadOnly = readOnly;
						document.MarkSaved();
					}
				}

				refreshed();
			});
		}, null);
	}

	private (string Root, string Spec)? GitSpec(string uri) {
		if (!uri.StartsWith("git:/", StringComparison.Ordinal)) return null;

		int query = uri.LastIndexOf('?');

		if (query < 0) return null;

		string path = uri[5..query].Replace('/', System.IO.Path.DirectorySeparatorChar);

		if (RepositoryFor(path) is not { } repository) return null;

		string root = repository.GetRootPath();
		string relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
		string reference = uri[(query + 1)..];

		return reference switch {
			"" or "~" => (root, ":" + relative),
			"HEAD" => (root, "HEAD:" + relative),
			_ => null,
		};
	}

	public Action? PaintBackdrop { get; init; }

	public bool ShowFrameStats { get => FrameStatsOverlay.Visible; set => FrameStatsOverlay.Visible = value; }

	public FrameStatsOverlay FrameStatsOverlay { get; } = new();

	public NotificationToasts Notifications { get; } = new();

	public Action<Action> Post { get; set; } = static action => action();

	public Action? RevealCaret { get; set; }

	public Action? RevealCaretCentered { get; set; }

	public DebugStopPresenter? DebugStops { get; set; }

	public PeekPresenter? Peek { get; set; }

	public BlameHover? BlameHover { get; set; }

	public Action? RestartExtensionHost { get; set; }

	public float PeekRatio { get; set; } = PeekReferencesWidget.DefaultRatio;

	public int PeekHeightInLines { get; set; } = PeekReferencesWidget.DefaultHeightInLines;

	public NavigationHistory History => field ??= new NavigationHistory(this);

	public IFrameStats? FrameStats { get => FrameStatsOverlay.Stats; set => FrameStatsOverlay.Stats = value; }

	#region Layout

	public float ActivityBarWidth => ActivityBar.Width(_scale);

	public float SidebarWidth => ShowSidebar ? Sidebar.Width * _scale : 0f;

	private float ContentLeft => ActivityBarWidth + SidebarWidth;

	public float PartLeft => ContentLeft + (Metrics.CardMargin * _scale);

	private float EditorRightGutter => Metrics.CardMargin * 2f * _scale;

	public float AuxiliaryWidth => Auxiliary is { IsOpen: true, HasViews: true } ? Auxiliary.Width * _scale : 0f;

	public float AuxiliaryStripWidth => Auxiliary.HasViews ? AuxiliaryStrip.Width(_scale) : 0f;

	public float AuxiliaryStripLeft(float windowWidth) => windowWidth - AuxiliaryStripWidth;

	public float AuxiliaryLeft(float windowWidth) => windowWidth - AuxiliaryStripWidth - AuxiliaryWidth - (Metrics.CardMargin * _scale);

	public float PanelHeight => Panel.IsOpen ? (Panel.Height * _scale) + (Metrics.CardInnerMargin * _scale) : 0f;

	public float PanelTop(float windowHeight) =>
		StatusBarTop(windowHeight) - (Metrics.CardInnerMargin * _scale) - (Panel.Height * _scale);

	public float PartBottom(float windowHeight) =>
		StatusBarTop(windowHeight) - (Metrics.CardInnerMargin * _scale) - PanelHeight;

	public float ShellTop => TitleBar.Height(_scale);

	public float PartWidth(float windowWidth) => Math.Max(0f, windowWidth - PartLeft - EditorRightGutter - AuxiliaryWidth - AuxiliaryStripWidth);

	public void LayoutGroups(float windowWidth, float windowHeight) {
		Grid.Layout(new GridRect(PartLeft, ShellTop, PartWidth(windowWidth), Math.Max(0f, PartBottom(windowHeight) - ShellTop)), _scale);

		foreach (EditorGroup group in Groups) group.Area = Grid.BoundsOf(group);
	}

	public float TextWidth => Group.TextWidth;

	public float EditorHeight => Group.EditorHeight;

	public float StatusBarTop(float windowHeight) => windowHeight - StatusBar.Height(_scale);

	public void AddEditorDamage(DamageRegion damage, IPainter painter, float width, float height) {
		if (Groups.Count == 1 && ActiveView is null) {
			damage.Add(PixelRect.Around(0f, 0f, width, height));
			return;
		}

		LayoutGroups(width, height);

		bool floating = FloatingWidgetOpen || _floatingLastFrame;

		if (floating && Groups.Count > 1) damage.Add(PixelRect.Around(PartLeft, ShellTop, PartWidth(width), PartBottom(height) - ShellTop));
		else foreach (EditorGroup group in Groups) group.AddDamage(damage, painter, floating);

		damage.Add(PixelRect.Around(0f, StatusBarTop(height), width, height - StatusBarTop(height)));
	}

	public PixelRect TitleBarRect(float windowWidth) =>
		PixelRect.Around(0f, 0f, windowWidth, ShellTop);

	public PixelRect ActivityBarRect(float windowHeight) =>
		PixelRect.Around(0f, ShellTop, ActivityBarWidth, StatusBarTop(windowHeight) - ShellTop);

	public PixelRect SidebarRect(float windowHeight) =>
		PixelRect.Around(ActivityBarWidth, ShellTop, PartLeft - ActivityBarWidth,
			StatusBarTop(windowHeight) - ShellTop);

	public PixelRect TabStripRect(float windowWidth) =>
		PixelRect.Around(PartLeft, ShellTop, PartWidth(windowWidth), TabStrip.Height(_scale));

	public PixelRect EditorCardRect(float windowWidth, float windowHeight) =>
		PixelRect.Around(PartLeft, ShellTop, PartWidth(windowWidth), PartBottom(windowHeight) - ShellTop);

	public PixelRect StatusBarRect(float windowWidth, float windowHeight) =>
		PixelRect.Around(0f, StatusBarTop(windowHeight), windowWidth,
			windowHeight - StatusBarTop(windowHeight));

	public PixelRect PanelRect(float windowWidth, float windowHeight) {
		if (!Panel.IsOpen) return PixelRect.Around(0f, 0f, windowWidth, windowHeight);

		float top = PanelTop(windowHeight);

		return PixelRect.Around(PartLeft, top, PartWidth(windowWidth),
			StatusBarTop(windowHeight) - top);
	}

	public bool IsOverSplitter(float x, float windowHeight, float y) {
		if (!ShowSidebar || y < ShellTop || y >= StatusBarTop(windowHeight)) return false;

		float edge = ContentLeft;
		float slop = Metrics.SplitterHitWidth * _scale;
		return x >= edge - slop && x <= edge + slop;
	}

	public void ResizeSidebar(float pointerX) => Sidebar.Resize((pointerX - ActivityBarWidth) / _scale);

	public PixelRect AuxiliaryRect(float windowWidth, float windowHeight) =>
		AuxiliaryWidth <= 0f
			? default
			: PixelRect.Around(AuxiliaryLeft(windowWidth) - (Metrics.CardMargin * _scale), ShellTop,
				AuxiliaryWidth + (Metrics.CardMargin * 2f * _scale), StatusBarTop(windowHeight) - ShellTop);

	public bool IsOverAuxiliarySplitter(float x, float y, float windowWidth, float windowHeight) {
		if (AuxiliaryWidth <= 0f || y < ShellTop || y >= StatusBarTop(windowHeight)) return false;

		float edge = AuxiliaryLeft(windowWidth);
		float slop = Metrics.SplitterHitWidth * _scale;

		return x >= edge - slop && x <= edge + slop;
	}

	public void ResizeAuxiliary(float pointerX, float windowWidth) =>
		Auxiliary.Resize((windowWidth - AuxiliaryStripWidth - pointerX - (Metrics.CardMargin * _scale)) / _scale);

	public bool IsOverPanelSplitter(float x, float y, float windowHeight) {
		if (!Panel.IsOpen || x < PartLeft) return false;

		float edge = PanelTop(windowHeight);
		float slop = Metrics.SplitterHitWidth * _scale;
		return y >= edge - slop && y <= edge + slop;
	}

	public void ResizePanel(float pointerY, float windowHeight) {
		float available = StatusBarTop(windowHeight) - ShellTop - TabStrip.Height(_scale) - Breadcrumbs.Height(_scale) - (80f * _scale);
		Panel.Resize((StatusBarTop(windowHeight) - pointerY) / _scale, available / _scale);
	}

	#endregion

	#region Documents

	private readonly Dictionary<string, IReadOnlyDictionary<string, IReadOnlyDictionary<int, LineHint>>> _hintOwners = [with(StringComparer.Ordinal)];
	private readonly Dictionary<string, IReadOnlyDictionary<int, LineHint>?> _mergedHints = [with(StringComparer.OrdinalIgnoreCase)];

	public int LineHintsVersion { get; private set; }

	public void SetLineHints(string owner, IReadOnlyDictionary<string, IReadOnlyDictionary<int, LineHint>>? byPath) {
		if (byPath is null || byPath.Count == 0) _hintOwners.Remove(owner);
		else _hintOwners[owner] = byPath;

		_mergedHints.Clear();
		LineHintsVersion++;
	}

	public IReadOnlyDictionary<int, LineHint>? ExtensionLineHints(string path) {
		if (_hintOwners.Count == 0) return null;

		if (_mergedHints.TryGetValue(path, out IReadOnlyDictionary<int, LineHint>? cached)) return cached;

		Dictionary<int, LineHint>? merged = null;
		IReadOnlyDictionary<int, LineHint>? single = null;

		foreach (IReadOnlyDictionary<string, IReadOnlyDictionary<int, LineHint>> owner in _hintOwners.Values) {
			if (!TryGet(owner, path, out IReadOnlyDictionary<int, LineHint>? hints)) continue;

			if (single is null && merged is null) {
				single = hints;
				continue;
			}

			merged ??= new Dictionary<int, LineHint>(single!);

			foreach ((int line, LineHint hint) in hints) LineHint.Add(merged, line, hint);
		}

		IReadOnlyDictionary<int, LineHint>? result = merged ?? single;
		_mergedHints[path] = result;
		return result;
	}

	private static bool TryGet(IReadOnlyDictionary<string, IReadOnlyDictionary<int, LineHint>> owner, string path, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IReadOnlyDictionary<int, LineHint>? hints) {
		if (owner.TryGetValue(path, out hints)) return true;

		foreach ((string key, IReadOnlyDictionary<int, LineHint> value) in owner) {
			if (!string.Equals(key, path, StringComparison.OrdinalIgnoreCase)) continue;

			hints = value;
			return true;
		}

		return false;
	}

	public Dictionary<string, EditorViewState> ViewStates { get; set; } = [];

	public void Open(Document document) {
		TextView? shown = ViewsOf(document).FirstOrDefault();
		TextView view = new(document.Buffer, document.Path) { Diff = Group.Diff, Folding = Settings.Current.Folding ? new FoldingModel() : null };

		if (document.Path is null && document.VirtualUri is { } virtualUri) view.Highlighter.SetLanguage(Forge.Syntax.Languages.ForPath(VirtualFileName(virtualUri)));

		if (shown is not null) view.CopyState(shown);
		else if (document.Path is { } path && ViewStates.TryGetValue(path, out EditorViewState? state)) {
			view.RestoreViewState(state.Anchor, state.Caret, state.ScrollTop);

			if (state.Folded is { } folded) view.Folding?.Restore(folded);
		}

		int at = _documents.Count;

		if (_openingPreview && PreviewEnabled) {
			int replaced = PreviewIndex;

			if (replaced >= 0 && !_documents[replaced].IsDirty()) {
				WithoutReveal(() => Close(replaced));
				at = Math.Min(replaced, _documents.Count);
			}

			Group.Preview = document;
		}

		_documents.Insert(at, document);
		_views.Insert(at, view);
		_panes.Insert(at, null);
		ActiveIndex = at;
		view.ClaimBuffer();

		if (shown is null) DocumentAdded?.Invoke(document);

		TouchHistory();
		SyncBreadcrumbs();
	}

	private bool _openingPreview;

	private static bool PreviewEnabled => Settings.Current.GetBoolean("workbench.editor.enablePreview") ?? true;

	public int PreviewIndex => Group.PreviewIndex;

	public void Pin(int index) {
		if (index >= 0 && index < _documents.Count && ReferenceEquals(_documents[index], Group.Preview)) Group.Preview = null;
	}

	public void OpenFile(string path, bool preview) {
		bool previous = _openingPreview;
		_openingPreview = preview;

		try {
			OpenFile(path);

			if (!preview) Pin(ActiveIndex);
		}
		finally {
			_openingPreview = previous;
		}
	}

	private T AsPreview<T>(bool preview, Func<T> open) {
		bool previous = _openingPreview;
		_openingPreview = preview;

		try {
			return open();
		}
		finally {
			_openingPreview = previous;
		}
	}

	public void ReloadExternalChanges(IReadOnlyCollection<string> directories) {
		bool changed = false;

		foreach (Document document in AllDocuments) {
			if (document.Path is not { } path || Path.GetDirectoryName(path) is not { } directory) continue;

			bool watched = false;

			foreach (string candidate in directories) {
				if (string.Equals(candidate.TrimEnd(Path.DirectorySeparatorChar), directory, StringComparison.OrdinalIgnoreCase)) {
					watched = true;
					break;
				}
			}

			if (watched) changed |= document.ReloadIfChangedOnDisk();
		}

		foreach (Document document in AllDocuments) {
			if (document.Source is not { } source || IsOpen(source) || source.Path is not { } sourcePath || Path.GetDirectoryName(sourcePath) is not { } sourceDirectory) continue;

			foreach (string candidate in directories) {
				if (!string.Equals(candidate.TrimEnd(Path.DirectorySeparatorChar), sourceDirectory, StringComparison.OrdinalIgnoreCase)) continue;

				changed |= source.ReloadIfChangedOnDisk();
				break;
			}
		}

		if (changed) ActiveDocumentChanged?.Invoke();
	}

	private static string VirtualFileName(string uri) {
		ReadOnlySpan<char> path = uri.AsSpan();
		int query = path.IndexOfAny('?', '#');

		if (query >= 0) path = path[..query];

		return Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..].ToString());
	}

	public event Action<Document>? DocumentAdded;

	public event Action<Document>? DocumentRemoved;

	public event Action<Document>? DocumentSaving;

	public event Action<Document>? DocumentSaved;

	public bool IsPaneAt(int index) => (uint)index < (uint)_panes.Count && _panes[index] is not null;

	public int IndexOf(Document document) => _documents.IndexOf(document);

	public Document? FindVirtual(string uri) {
		foreach (Document document in AllDocuments) {
			if (string.Equals(document.VirtualUri, uri, StringComparison.Ordinal)) return document;
		}

		return null;
	}

	public void OpenVirtual(Document document, bool preview) => AsPreview(preview, () => {
		OpenVirtual(document);

		if (!preview) Pin(ActiveIndex);

		return 0;
	});

	public void OpenVirtual(Document document) {
		int existing = _documents.IndexOf(document);

		if (existing >= 0) {
			Activate(existing);
			return;
		}

		Open(document);
	}

	public void ShowDiff(Document document, string originalKey, string originalText, float previousLineHeight, float previousViewport) {
		document.DiffOriginalUri = originalKey;
		document.DiffOriginalText = originalText;

		int index = _documents.IndexOf(document);

		if (index < 0) return;

		TextView view = ViewAt(index);
		view.DiffBase = null;
		view.Diff = null;

		if (_diffEditors.Remove(view, out DiffEditor? previous)) previous.Detach();

		DiffEditor diff = new(view, originalText, document.SourcePath ?? document.Name, originalKey.EndsWith("?~", StringComparison.Ordinal)) { HideUnchangedRegions = Settings.Current.GetBoolean("diffEditor.hideUnchangedRegions.enabled") ?? false, ShowMoves = Settings.Current.GetBoolean("diffEditor.experimental.showMoves") ?? false };
		diff.StageHunk = hunk => StageHunk(document, diff, hunk);
		_diffEditors[view] = diff;

		if (LineDiff.Compute(originalText, document.Buffer.GetText()) is not [var first, ..]) return;

		TextSnapshot snapshot = view.Snapshot;
		int line = Math.Clamp(first.ModifiedStart, 0, Math.Max(0, snapshot.LineCount - 1));
		view.MoveTo(snapshot.GetLineSpan(line).Start, extend: false);

		float lineHeight = view.LastViewportHeight > 0f ? view.LastLineHeight : previousLineHeight;
		float viewport = view.LastViewportHeight > 0f ? view.LastViewportHeight : previousViewport;

		if (lineHeight > 0f) diff.Sync(lineHeight, _scale);

		if (lineHeight > 0f && viewport > 0f) view.RevealLineInCenter(line, lineHeight, viewport);
		else (RevealCaretCentered ?? RevealCaret)?.Invoke();
	}

	private readonly Dictionary<TextView, DiffEditor> _diffEditors = [];

	public TextView? FocusedView => ActiveDiff is { OriginalFocused: true } diff ? diff.Original : ActiveView;

	public DiffEditor? DiffOf(TextView view) => _diffEditors.TryGetValue(view, out DiffEditor? diff) && !diff.Inline ? diff : null;

	public DiffEditor? ActiveDiff => Group.ActiveDiff;

	private void StageHunk(Document document, DiffEditor diff, LineHunk hunk) {
		if (document.SourcePath is not { } path || RepositoryFor(path) is not { } repository) return;

		string root = repository.GetRootPath();
		string relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
		string staged = diff.OriginalWithHunk(hunk);
		string? entry = Git.GitProcess.Run(root, "ls-files", "-s", "--", relative);
		string mode = entry is { Length: > 6 } ? entry[..6] : "100644";

		if (Git.GitProcess.RunWithInput(root, staged, document.Buffer.Encoding, "hash-object", "-w", "--stdin", "--path", relative)?.Trim() is not { Length: > 0 } hash) return;

		if (Git.GitProcess.Run(root, "update-index", "--add", "--cacheinfo", mode + "," + hash + "," + relative) is null) return;

		diff.ReplaceOriginal(staged);
		document.DiffOriginalText = staged;
		ThreadPool.UnsafeQueueUserWorkItem(_ => repository.Refresh(), null);
	}

	public void OpenGitChange(string path, GitFileStatus status, bool staged, bool preview = true) => AsPreview(preview, () => {
		OpenGitChangeCore(path, status, staged);

		if (!preview) Pin(ActiveIndex);

		return true;
	});

	private void OpenGitChangeCore(string path, GitFileStatus status, bool staged) {
		if (RepositoryFor(path) is not { } repository) return;

		string root = repository.GetRootPath();
		string relative = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
		string name = System.IO.Path.GetFileName(path);
		float previousLineHeight = ActiveView?.LastLineHeight ?? 0f;
		float previousViewport = ActiveView?.LastViewportHeight ?? 0f;

		if (status == GitFileStatus.Untracked || (status == GitFileStatus.Conflicted && !staged)) {
			OpenFile(path);
			return;
		}

		if (status == GitFileStatus.Deleted) {
			string reference = staged ? "HEAD" : string.Empty;
			string uri = GitUri(root, relative, "deleted" + reference);

			if (FindVirtual(uri) is not { } deleted) deleted = Document.Virtual(uri, name + (staged ? " (Index)" : " (Deleted)"), string.Empty);

			OpenVirtual(deleted);
			deleted.Buffer.ReadOnly = true;
			ViewAt(_documents.IndexOf(deleted)).Highlighter.SetLanguage(Forge.Syntax.Languages.ForPath(path));
			string before = GitText(root, (staged ? "HEAD:" : ":") + relative);

			if (before.Length == 0 && !staged) before = GitText(root, "HEAD:" + relative);

			ShowDiff(deleted, GitUri(root, relative, reference), before, previousLineHeight, previousViewport);
			return;
		}

		if (staged) {
			Document? index = OpenGitVersion(root, relative, string.Empty, name + " (Index)");

			if (index is null || status == GitFileStatus.Added) return;

			ShowDiff(index, GitUri(root, relative, "HEAD"), GitText(root, "HEAD:" + relative), previousLineHeight, previousViewport);
			return;
		}

		if (OpenDiffTab(path, GitUri(root, relative, "~"), name + " (Working Tree)") is not { } document) return;

		ShowDiff(document, GitUri(root, relative, "~"), GitText(root, ":" + relative), previousLineHeight, previousViewport);
	}

	public void OpenCommitChange(string root, GitCommit commit, GitCommitChange change) => AsPreview(true, () => {
		string relative = System.IO.Path.GetRelativePath(root, change.Path).Replace('\\', '/');
		string originalRelative = change.OriginalPath is { } previous ? System.IO.Path.GetRelativePath(root, previous).Replace('\\', '/') : relative;
		string parent = commit.Parents.Length > 0 ? commit.Parents[0] : string.Empty;
		string shortParent = parent.Length > 7 ? parent[..7] : parent;
		string title = System.IO.Path.GetFileName(change.Path) + " (" + (shortParent.Length > 0 ? shortParent : commit.ShortId + "^") + " ↔ " + commit.ShortId + ")";
		string uri = GitUri(root, relative, commit.Id);
		float previousLineHeight = ActiveView?.LastLineHeight ?? 0f;
		float previousViewport = ActiveView?.LastViewportHeight ?? 0f;

		if (FindVirtual(uri) is not { } document) document = Document.Virtual(uri, title, change.Status == GitFileStatus.Deleted ? string.Empty : GitText(root, commit.Id + ":" + relative));

		OpenVirtual(document);
		document.Buffer.ReadOnly = true;
		ViewAt(_documents.IndexOf(document)).Highlighter.SetLanguage(Forge.Syntax.Languages.ForPath(change.Path));

		string before = parent.Length == 0 || change.Status == GitFileStatus.Added ? string.Empty : GitText(root, parent + ":" + originalRelative);
		ShowDiff(document, GitUri(root, originalRelative, parent), before, previousLineHeight, previousViewport);
		return true;
	});

	public Document? OpenDiffTab(string path, string originalKey, string title, bool preview) => AsPreview(preview, () => OpenDiffTab(path, originalKey, title));

	public Document? OpenDiffTab(string path, string originalKey, string title) {
		if ((FindDocument(path) ?? DiffSource(path)) is not { } source) {
			try {
				source = Document.Open(path);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				return null;
			}
		}

		source.ReloadIfChangedOnDisk();

		string uri = "diff:" + originalKey + "|" + path;

		if (FindVirtual(uri) is { } existing) {
			OpenVirtual(existing);
			return existing;
		}

		Document diff = Document.DiffOf(source, uri, title);
		Open(diff);
		ViewAt(ActiveIndex).Highlighter.SetLanguage(Forge.Syntax.Languages.ForPath(path));
		return diff;
	}

	private Document? OpenGitVersion(string root, string relative, string reference, string title) {
		string uri = GitUri(root, relative, reference);

		if (FindVirtual(uri) is not { } document) {
			document = Document.Virtual(uri, title, GitText(root, (reference.Length == 0 ? ":" : reference + ":") + relative));
		}

		OpenVirtual(document);
		return document;
	}

	public Document? FindDocument(string path) {
		foreach (Document document in AllDocuments) {
			if (string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase)) return document;
		}

		return null;
	}

	private static string GitUri(string root, string relative, string reference) => "git:/" + System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative)).Replace('\\', '/') + "?" + reference;

	private static string GitText(string root, string spec) {
		string text = Git.GitProcess.Run(root, "show", spec) ?? string.Empty;
		return text is ['\uFEFF', ..] ? text[1..] : text;
	}

	public bool Save(Document document, bool participants = true) {
		return With(document, () => SaveActive(participants), document.Save);
	}

	private T With<T>(Document document, Func<T> action, Func<T> missing) {
		EditorGroup? owner = GroupOf(document);

		if (owner is null) return missing();

		EditorGroup group = Group;
		int active = owner.ActiveIndex;
		Group = owner;
		owner.ActiveIndex = owner.Documents.IndexOf(document);

		try {
			return action();
		}
		finally {
			if (active < owner.Documents.Count) owner.ActiveIndex = active;

			Group = group;
		}
	}

	public void CaptureViewStates() {
		foreach (EditorGroup group in Groups)
			if (!ReferenceEquals(group, Group)) CaptureViewStates(group);

		CaptureViewStates(Group);
	}

	private void CaptureViewStates(EditorGroup group) {
		for (int i = 0; i < group.Documents.Count; i++) CaptureViewState(group, i);
	}

	private void CaptureViewState(EditorGroup group, int index) {
		if (group.Panes[index] is not null || group.Documents[index].Path is not { } path) return;

		TextView view = group.Views[index];
		ViewStates[path] = new EditorViewState(view.SelectionAnchor, view.CaretOffset, view.ScrollY, view.Folding?.Collapsed() is { Length: > 0 } folded ? folded : null);
	}

	private void TouchHistory() {
		if (ActiveDocument?.Path is { } path) QuickOpen.Touch(path);
	}

	public void OpenFile(string path) {
		path = PathKey.Normalize(path);

		for (int i = 0; i < _documents.Count; i++) {
			if (string.Equals(_documents[i].Path, path, StringComparison.OrdinalIgnoreCase)) {
				Activate(i);
				return;
			}
		}

		if (FindPane(path) is not null) {
			OpenPane(FindPane(path)!);
			return;
		}

		if (ImageLoader is { } loader && IsPreviewableImage(path)) {
			OpenPane(new ImagePreviewPane(path, loader));
			Sidebar.SelectedPath = path;
			return;
		}

		if (IsBinary(path)) {
			OpenPane(new BinaryFilePane(path, OpenAsText));
			Sidebar.SelectedPath = path;
			return;
		}

		OpenAsText(path);
	}

	public Func<string, IImage?>? ImageLoader { get; set; }

	private static readonly string[] PreviewImageExtensions = [".jpg", ".jpe", ".jpeg", ".jfif", ".png", ".bmp", ".dib", ".gif", ".ico", ".cur", ".webp", ".avif", ".svg", ".tif", ".tiff", ".dds", ".jxr", ".wdp", ".hdp", ".heic", ".heif", ".jxl"];

	private static bool IsPreviewableImage(ReadOnlySpan<char> path) {
		ReadOnlySpan<char> extension = Path.GetExtension(path);

		foreach (string candidate in PreviewImageExtensions) {
			if (extension.Equals(candidate, StringComparison.OrdinalIgnoreCase)) return true;
		}

		return false;
	}

	private const int BinaryDetectionBytes = 512;

	private static bool IsBinary(string path) {
		Span<byte> buffer = stackalloc byte[BinaryDetectionBytes];
		int read;

		try {
			using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
			read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return false;
		}

		Span<byte> head = buffer[..read];

		if (head is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..]) return false;

		return head.Contains((byte)0);
	}

	private void OpenAsText(string path) {
		if (FindPane(path) is BinaryFilePane pane) ClosePane(pane.Id);

		try {
			Open(FindDocument(path) ?? DiffSource(path) ?? Document.Open(path));
			Sidebar.SelectedPath = path;

			FileOpened?.Invoke(path);
		}
		catch (IOException) {
		}
		catch (UnauthorizedAccessException) {
		}
	}

	public Document? DiffSource(string path) {
		foreach (Document document in AllDocuments) {
			if (document.Source is { } source && string.Equals(source.Path, path, StringComparison.OrdinalIgnoreCase)) {
				source.ReloadIfChangedOnDisk();
				return source;
			}
		}

		return null;
	}

	public void SetSemanticTokens(string path, IReadOnlyList<SemanticToken> tokens) {
		if (FindDocument(path) is { } document) {
			TextView.SemanticSpan[] spans = new TextView.SemanticSpan[tokens.Count];

			for (int t = 0; t < tokens.Count; t++) {
				SemanticToken token = tokens[t];

				spans[t] = new TextView.SemanticSpan(token.Line - 1, token.StartColumn,
					token.Length, token.Color);
			}

			foreach (TextView view in ViewsOf(document)) view.Semantics = spans;
		}
	}

	public int IndexOf(string path) {
		path = PathKey.Normalize(path);

		for (int i = 0; i < _documents.Count; i++) {
			if (string.Equals(_documents[i].Path, path, StringComparison.OrdinalIgnoreCase)) return i;
		}

		return -1;
	}

	public TextView ViewAt(int index) => _views[index];

	public void RestoreEditorFocus() => FocusEditor?.Invoke();

	public void ShowReferences(string title, IReadOnlyList<HostLocation> locations) => Panel.SetReferences(title, locations);

	public void PeekReferences(string title, int line, int column, IReadOnlyList<HostLocation> locations) {
		if (Peek is { } peek) peek.Show(title, line, column, locations);
		else ShowReferences(title, locations);
	}

	public bool ApplyWorkspaceEdit(WorkspaceEdit edit) {
		bool applied = new WorkspaceEditApplier(this).Apply(edit);

		Repositories?.RefreshFor([.. edit.Operations.SelectMany(static operation => operation.NewPath is { } target ? (string[])[operation.Path, target] : [operation.Path])]);
		ActiveDocumentChanged?.Invoke();
		return applied;
	}

	public void OpenMatch(string path, int line, int column, int length, bool preview = false) {
		History.Observe();
		History.MarkJump();
		OpenFile(path, preview);

		if (ActiveView is not { } view) return;

		int index = Math.Clamp(line, 0, Math.Max(0, view.Snapshot.LineCount - 1));
		Forge.Text.TextSpan span = view.Snapshot.GetLineSpan(index);
		int start = Math.Clamp(span.Start + column, span.Start, span.End);

		view.PushUndoStop();
		view.MoveTo(start, extend: false);
		view.MoveTo(Math.Clamp(start + length, start, view.Snapshot.Length), extend: true);

		if (view.LastLineHeight > 0f && view.LastViewportHeight > 0f) view.RevealLineInCenter(index, view.LastLineHeight, view.LastViewportHeight);
		else (RevealCaretCentered ?? RevealCaret)?.Invoke();
	}

	public void ReplaceInFile(string path, IReadOnlyList<(Forge.Search.TextMatch Match, string Replacement)> edits) {
		Document? open = FindDocument(path);
		System.Text.Encoding encoding = new System.Text.UTF8Encoding(false);
		Forge.Text.TextBuffer buffer = open?.Buffer ?? new Forge.Text.TextBuffer(ReadText(path, out encoding));
		ApplyMatchEdits(buffer, edits);

		if (open is not null) return;

		try {
			File.WriteAllText(path, buffer.GetText(), encoding);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
		}
	}

	public void OpenReplacePreview(string path, IReadOnlyList<(Forge.Search.TextMatch Match, string Replacement)> edits, int line) {
		Document? open = FindDocument(path);
		string original = open?.Buffer.GetText() ?? ReadText(path, out _);
		Forge.Text.TextBuffer replaced = new(original);
		ApplyMatchEdits(replaced, edits);

		string name = System.IO.Path.GetFileName(path);
		string uri = "search-preview:/" + path.Replace('\\', '/');
		float previousLineHeight = ActiveView?.LastLineHeight ?? 0f;
		float previousViewport = ActiveView?.LastViewportHeight ?? 0f;

		if (FindVirtual(uri) is { } existing) {
			existing.Buffer.ReplaceChanged(existing.Buffer.GetText(), replaced.GetText());
			OpenVirtual(existing);
			ShowDiff(existing, "file:/" + path, original, previousLineHeight, previousViewport);
			return;
		}

		Document preview = Document.Virtual(uri, name + " \u2194 " + name + " (Replace Preview)", replaced.GetText());
		OpenVirtual(preview);
		ShowDiff(preview, "file:/" + path, original, previousLineHeight, previousViewport);
	}

	private static void ApplyMatchEdits(Forge.Text.TextBuffer buffer, IReadOnlyList<(Forge.Search.TextMatch Match, string Replacement)> edits) {
		Forge.Text.TextSnapshot snapshot = buffer.CreateSnapshot();
		List<(int Offset, int Length, string Text)> spans = new(edits.Count);

		foreach ((Forge.Search.TextMatch match, string replacement) in edits) {
			if (match.Line >= snapshot.LineCount) continue;

			Forge.Text.TextSpan line = snapshot.GetLineSpan(match.Line);
			int start = Math.Min(line.Start + match.Column, line.End);
			spans.Add((start, Math.Min(match.Length, line.End - start), replacement));
		}

		spans.Sort(static (a, b) => b.Offset.CompareTo(a.Offset));
		buffer.PushStackElement();

		foreach ((int offset, int length, string text) in spans) buffer.Replace(offset, length, buffer.LineEnding.Normalize(text));

		buffer.PushStackElement();
	}

	private static string ReadText(string path, out System.Text.Encoding encoding) {
		try {
			using StreamReader reader = new(path, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
			string text = reader.ReadToEnd();
			encoding = reader.CurrentEncoding;
			return text;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			encoding = new System.Text.UTF8Encoding(false);
			return string.Empty;
		}
	}

	public void GoTo(string path, int line, int column) {
		History.Observe();
		History.MarkJump();
		OpenFile(path);

		if (ActiveView is not { } view) return;

		int index = Math.Clamp(line - 1, 0, Math.Max(0, view.Snapshot.LineCount - 1));
		Forge.Text.TextSpan span = view.Snapshot.GetLineSpan(index);

		view.PushUndoStop();
		view.MoveTo(Math.Clamp(span.Start + Math.Max(0, column - 1), span.Start, span.End), extend: false);
		(RevealCaretCentered ?? RevealCaret)?.Invoke();
	}

	public bool EditActiveDocument(Func<string, string?> transform) {
		if (ActiveDocument is not { } document) return false;

		string current = document.Buffer.GetText(0, document.Buffer.Length);

		if (transform(current) is not { } transformed || document.Buffer.LineEnding.Normalize(transformed) is not { } replacement || replacement == current) return false;

		document.Buffer.ReplaceChanged(current, replacement);

		ActiveDocumentChanged?.Invoke();
		return true;
	}

	public void Activate(Document document) {
		if (GroupOf(document) is not { } group) return;

		ActivateGroup(group);
		Activate(group.Documents.IndexOf(document));
	}

	public void Activate(int index) {
		if (index >= 0 && index < _documents.Count) {
			ActiveIndex = index;
			ActiveView?.ClaimBuffer();
			SyncExplorer();
			TouchHistory();
			SyncBreadcrumbs();
		}
	}

	public void Close(int index) => Close(Group, index);

	public void Close(EditorGroup group, int index) {
		if (index < 0 || index >= group.Documents.Count) return;

		List<Document> documents = group.Documents;
		Document closing = documents[index];
		EditorPane? closedPane = group.Panes[index];
		bool last = closedPane is null && !Groups.Any(other => !ReferenceEquals(other, group) && other.Documents.Contains(closing));
		bool wasLarge = last && closing.Buffer.Length >= LargeDocumentChars;

		CaptureViewState(group, index);

		if (last && closing.Path is { } closedPath && _publishedVersions.Remove(closedPath)) PublishDocument(DocumentEvent.Closed, closedPath, null);

		if (last) DocumentRemoved?.Invoke(closing);

		if (last && closing.Path is { } recent) {
			_recentlyClosed.Remove(recent);
			_recentlyClosed.Add(recent);

			if (_recentlyClosed.Count > MaxRecentlyClosed) _recentlyClosed.RemoveAt(0);
		}

		if (ReferenceEquals(closing, group.Preview)) group.Preview = null;

		TextView closedView = group.Views[index];

		if (_diffEditors.Remove(closedView, out DiffEditor? closedDiff)) closedDiff.Detach();

		closedView.Detach();
		documents.RemoveAt(index);
		group.Views.RemoveAt(index);
		group.Panes.RemoveAt(index);

		if (closedPane is not null) {
			closedPane.Parent?.RemoveChild(closedPane);
			Views?.Forget(closedPane);
			closedPane.OnClosed();
		}

		if (wasLarge) {
			System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
				System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;

			GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
		}

		Settle(group, index);
	}

	public void CloseActive() {
		if (_documents.Count == 0) RemoveGroup(Group);
		else CloseEditor(Group, ActiveIndex);
	}

	public void CloseEditor(int index) => CloseEditor(Group, index);

	public void CloseEditor(EditorGroup group, int index) {
		if (index >= 0 && index < group.Documents.Count) RequestClose(group, [group.Documents[index]], null);
	}

	public Func<Document, bool>? SaveUntitled { get; set; }

	private const int MaxConfirmationNames = 10;

	public void RequestClose(List<Document> targets, Action? after) => RequestClose(Group, targets, after);

	public void RequestClose(EditorGroup group, List<Document> targets, Action? after) => ConfirmUnsaved([.. targets.Where(document => !Groups.Any(other => !ReferenceEquals(other, group) && other.Documents.Contains(document)))], () => CloseDocuments(group, targets, after));

	public bool HasUnsaved() {
		foreach (Document document in AllDocuments)
			if (!document.Buffer.ReadOnly && document.IsDirty()) return true;

		return false;
	}

	public void ConfirmUnsaved(List<Document> targets, Action proceed) {
		List<Document> dirty = [];

		foreach (Document document in targets) {
			if (GroupOf(document) is not null && !document.Buffer.ReadOnly && document.IsDirty()) dirty.Add(document);
		}

		if (dirty.Count == 0) {
			proceed();
			return;
		}

		if (AutoSaveMode != "off" && dirty.TrueForAll(static document => document.SourcePath is not null)) {
			SaveQuietly(dirty);

			if (dirty.TrueForAll(static document => !document.IsDirty())) {
				proceed();
				return;
			}
		}

		string message = dirty.Count == 1 ? $"Do you want to save the changes you made to {dirty[0].Name}?" : $"Do you want to save the changes to the following {dirty.Count} files?";
		string detail = dirty.Count == 1 ? "Your changes will be lost if you don't save them." : FileNames(dirty) + "\nYour changes will be lost if you don't save them.";

		ConfirmDialog.Show(message, detail, dirty.Count == 1 ? "Save" : "Save All", "Don't Save", result => {
			if (result == ConfirmDialog.Secondary) proceed();
			else if (result == ConfirmDialog.Primary) SaveThenProceed(dirty, 0, proceed);
		});
	}

	public void SaveBeforeExit() {
		if (AutoSaveMode != "off") SaveQuietly([.. AllDocuments.Where(static document => document.SourcePath is not null && !document.Buffer.ReadOnly && document.IsDirty())]);
	}

	private void SaveQuietly(List<Document> documents) {
		foreach (Document document in documents) Save(document);
	}

	private static string FileNames(List<Document> documents) {
		System.Text.StringBuilder names = new();

		for (int i = 0; i < documents.Count && i < MaxConfirmationNames; i++) names.Append(documents[i].Name).Append('\n');

		int hidden = documents.Count - MaxConfirmationNames;

		if (hidden == 1) names.Append("...1 additional file not shown\n");
		else if (hidden > 1) names.Append($"...{hidden} additional files not shown\n");

		return names.ToString();
	}

	private void SaveThenProceed(List<Document> dirty, int next, Action proceed) {
		if (next == dirty.Count) {
			proceed();
			return;
		}

		Document document = dirty[next];

		if (document.Path is null && document.Source is null) {
			if (SaveUntitled?.Invoke(document) == true) SaveThenProceed(dirty, next + 1, proceed);

			return;
		}

		SaveExplicit(document, participants: true).ContinueWith(saved => Post(() => {
			if (saved.Result) SaveThenProceed(dirty, next + 1, proceed);
		}), TaskScheduler.Default);
	}

	private void CloseDocuments(EditorGroup group, List<Document> targets, Action? after) {
		WithoutReveal(() => {
			foreach (Document document in targets) Close(group, group.Documents.IndexOf(document));
		});

		after?.Invoke();
		SyncExplorer();
	}

	public void PathMoved(string from, string to) {
		string prefix = from.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;

		foreach (Document document in AllDocuments) {
			if (document.Path is not { } path) continue;

			string? target = path.Equals(from, StringComparison.OrdinalIgnoreCase) ? to : path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? System.IO.Path.Combine(to, path[prefix.Length..]) : null;

			if (target is not null) Retarget(document, () => { document.Moved(target); return true; });
		}
	}

	public bool SaveAs(Document document, string target) {
		document = document.Source ?? document;

		if (string.Equals(document.Path, target, StringComparison.OrdinalIgnoreCase)) return document.Save(overwrite: true);

		if (FindDocument(PathKey.Normalize(target)) is { } replaced)
			foreach (EditorGroup group in Groups.ToArray()) Close(group, group.Documents.IndexOf(replaced));

		if (!Retarget(document, () => document.SaveAs(target))) return false;

		DocumentSaved?.Invoke(document);
		RepositoryFor(target)?.Refresh();
		return true;
	}

	private bool Retarget(Document document, Func<bool> move) {
		string? previous = document.Path;

		DocumentRemoved?.Invoke(document);

		bool moved = move();

		if (moved && previous is not null && _publishedVersions.Remove(previous)) PublishDocument(DocumentEvent.Closed, previous, null);

		DocumentAdded?.Invoke(document);

		if (!moved) return false;

		foreach (TextView view in ViewsOf(document)) view.Retarget(document.Path);

		if (document.Path is { } path) FileOpened?.Invoke(path);

		foreach (EditorGroup group in Groups) group.Tabs.Repaint();

		SyncBreadcrumbs();
		return true;
	}

	public void NewUntitled() {
		int number = 1;

		while (AllDocuments.Any(document => document.Path is null && document.Name == $"Untitled-{number}")) number++;

		Open(Document.Untitled($"Untitled-{number}", string.Empty));
		RestoreEditorFocus();
	}

	public void PathDeleted(string deleted) {
		string prefix = deleted.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;

		foreach (EditorGroup group in Groups.ToArray()) {
			for (int i = group.Documents.Count - 1; i >= 0; i--) {
				if (group.Documents[i].Path is { } path && !group.Documents[i].IsDirty() && (path.Equals(deleted, StringComparison.OrdinalIgnoreCase) || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) Close(group, i);
			}
		}
	}

	public void CompareFiles(string original, string modified, string? title = null) {
		string name = title ?? System.IO.Path.GetFileName(original) + " ↔ " + System.IO.Path.GetFileName(modified);
		float previousLineHeight = ActiveView?.LastLineHeight ?? 0f;
		float previousViewport = ActiveView?.LastViewportHeight ?? 0f;

		if (OpenDiffTab(modified, "compare:" + original, name, false) is not { } document) return;

		string text;

		try {
			text = File.ReadAllText(original);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return;
		}

		ShowDiff(document, "file:" + original, text, previousLineHeight, previousViewport);
	}

	private const int MaxRecentlyClosed = 20;

	private readonly List<string> _recentlyClosed = [];

	public void CloseAll() => ConfirmUnsaved([.. AllDocuments], () => {
		WithoutReveal(() => {
			foreach (EditorGroup group in Groups.ToArray()) CloseDocuments(group, [.. Enumerable.Reverse(group.Documents)], null);
		});

		SyncExplorer();
	});

	public void CloseGroup() {
		if (_documents.Count == 0) RemoveGroup(Group);
		else RequestClose([.. Enumerable.Reverse(_documents)], null);
	}

	public void CloseOthers(int keep) {
		if (keep < 0 || keep >= _documents.Count) return;

		Document kept = _documents[keep];

		RequestClose([.. Enumerable.Reverse(_documents).Where(document => !ReferenceEquals(document, kept))], () => Activate(_documents.IndexOf(kept)));
	}

	public void CloseToTheRight(int index) {
		if (index < 0 || index >= _documents.Count) return;

		Document kept = _documents[index];

		RequestClose([.. Enumerable.Reverse(_documents.Skip(index + 1))], () => Activate(_documents.IndexOf(kept)));
	}

	public void CloseToTheLeft(int index) {
		if (index <= 0 || index >= _documents.Count) return;

		Document kept = _documents[index];

		RequestClose([.. Enumerable.Reverse(_documents.Take(index))], () => Activate(_documents.IndexOf(kept)));
	}

	public void CloseSaved() {
		int active = ActiveIndex;
		Document? keep = active >= 0 ? _documents[active] : null;

		WithoutReveal(() => {
			for (int i = _documents.Count - 1; i >= 0; i--)
				if (_panes[i] is null && !_documents[i].IsDirty()) Close(i);
		});

		if (keep is not null && _documents.IndexOf(keep) is >= 0 and int found) Activate(found);
		else SyncExplorer();
	}

	public void ReopenClosed() {
		while (_recentlyClosed.Count > 0) {
			string path = _recentlyClosed[^1];
			_recentlyClosed.RemoveAt(_recentlyClosed.Count - 1);

			if (!File.Exists(path)) continue;

			OpenFile(path);
			return;
		}
	}

	public void ActivateRelative(int delta) {
		if (_documents.Count == 0) return;

		Activate(((ActiveIndex + delta) % _documents.Count + _documents.Count) % _documents.Count);
	}

	public static string AutoSaveMode => Settings.Current.GetString("files.autoSave") ?? "off";

	private Document? _lastFocused;

	public void AutoSave(Document? only = null) {
		foreach (Document document in AllDocuments.Reverse().ToArray()) {
			if ((only is not null && !ReferenceEquals(document, only) && !ReferenceEquals(document.Source, only)) || !document.IsDirty() || document.SourcePath is null) continue;

			if (_conflicted.Contains(document.Source ?? document) && document.ConflictsWithDisk()) continue;

			Save(document, participants: false);
		}
	}

	public void TrackFocusChange() {
		Document? current = ActiveDocument;

		if (ReferenceEquals(current, _lastFocused)) return;

		Document? previous = _lastFocused;
		_lastFocused = current;

		if (previous is not null && AutoSaveMode == "onFocusChange" && IsOpen(previous)) AutoSave(previous);
	}

	public void SaveAll() {
		foreach (Document document in AllDocuments.ToArray())
			if (document.IsDirty()) SaveExplicit(document, participants: true);

		ActiveDocumentChanged?.Invoke();
	}

	public void RevertActive() {
		if (ActiveDocument is not { } document) return;

		(document.Source ?? document).Revert();
		ActiveDocumentChanged?.Invoke();
	}

	public Func<string, string?>? WillSave { get; set; }

	public bool SaveActive() => SaveActive(participants: true);

	public bool SaveActive(bool participants) {
		if (participants && WillSave is { } willSave && ActiveDocument?.Path is not null) EditActiveDocument(willSave);

		return CommitActive(participants);
	}

	public Task<bool> SaveExplicit(Document document, bool participants) {
		return With(document, () => SaveExplicit(participants), () => Task.FromResult(document.Save()));
	}

	public Task<bool> SaveExplicit(bool participants) {
		if (ActiveDocument is not { } document) return Task.FromResult(false);

		if (document.Path is null && document.Source is null) return Task.FromResult(SaveUntitled?.Invoke(document) ?? false);

		(document.Source ?? document).ReloadIfChangedOnDisk();

		if (!participants) return Task.FromResult(SaveActive(participants: false));

		if (_formatting.TryGetValue(document, out TaskCompletionSource<bool>? pending)) return pending.Task;

		bool untouched = !document.HasUserChanges();

		if (WillSave is { } willSave && document.Path is not null) EditActiveDocument(willSave);

		if (untouched) document.MarkUntouched();

		return FormatBeforeSave(document) is { } formatting ? formatting : Task.FromResult(CommitActive(participants: true));
	}

	private readonly Dictionary<Document, TaskCompletionSource<bool>> _formatting = [];

	private Task<bool>? FormatBeforeSave(Document document) {
		if (document.Path is not { } path) return null;

		string language = ExtensionHostSync.LanguageOf(document);

		if (Settings.Current.GetBoolean("editor.formatOnSave", language) != true || IntelliSense?.FeaturesFor(path) is not { FormatsDocuments: true } features) return null;

		string mode = Settings.Current.GetString("editor.formatOnSaveMode", language) ?? "file";

		if (mode != "file" && !features.FormatsRanges) return null;

		string? root = mode == "file" ? null : RepositoryFor(path)?.GetRootPath();
		string text = document.Buffer.GetText();
		int version = document.Buffer.Version;
		TaskCompletionSource<bool> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

		_formatting[document] = completion;
		Publish(document);

		_ = Task.Run(async () => {
			IReadOnlyList<HostTextEdit> edits = [];

			try {
				edits = mode == "file" ? await features.FormatDocumentAsync(path).ConfigureAwait(false) : await FormatModifiedAsync(features, path, root, text, mode == "modificationsIfAvailable").ConfigureAwait(false);
			}
			catch (Exception exception) when (exception is not OutOfMemoryException) {
				Post(() => Panel.Output.Append($"Format on save failed for {System.IO.Path.GetFileName(path)}: {exception.Message}"));
			}

			Post(() => completion.TrySetResult(FinishFormatBeforeSave(document, version, edits)));
		});

		return completion.Task;
	}

	private static async Task<IReadOnlyList<HostTextEdit>> FormatModifiedAsync(ILanguageFeatures features, string path, string? root, string text, bool wholeFileFallback) {
		string original = root is null ? string.Empty : GitText(root, ":" + System.IO.Path.GetRelativePath(root, path).Replace('\\', '/'));

		if (original.Length == 0) return wholeFileFallback ? await features.FormatDocumentAsync(path).ConfigureAwait(false) : [];

		List<ModifiedRange> ranges = ModifiedRanges.Compute(original, text);

		if (ranges.Count == 0) return [];

		return await RangeFormatting.ComputeAsync(ranges, range => features.FormatRangeAsync(path, range.StartLine, 1, range.EndLine, range.EndColumn)).ConfigureAwait(false);
	}

	private bool FinishFormatBeforeSave(Document document, int version, IReadOnlyList<HostTextEdit> edits) {
		_formatting.Remove(document);
		document.ReloadIfChangedOnDisk();

		return With(document, () => {
			bool untouched = !document.HasUserChanges();

			if (edits.Count > 0 && document.Buffer.Version == version) ApplyFormatting(ActiveIndex, edits);

			if (untouched) document.MarkUntouched();

			return CommitActive(participants: true);
		}, document.Save);
	}

	public void FormatActive() {
		if (ActiveDocument is not { Path: { } path } document || IntelliSense?.FeaturesFor(path) is not { FormatsDocuments: true } features) return;

		int version = document.Buffer.Version;
		Publish(document);

		_ = Task.Run(async () => {
			IReadOnlyList<HostTextEdit> edits = await features.FormatDocumentAsync(path).ConfigureAwait(false);

			Post(() => {
				if (document.Buffer.Version != version || edits.Count == 0) return;

				With(document, () => {
					ApplyFormatting(ActiveIndex, edits);
					return true;
				}, static () => false);
			});
		});
	}

	public void ApplyFormatting(int index, IReadOnlyList<HostTextEdit> edits) {
		Document document = _documents[index];
		TextView view = _views[index];
		float caretTop = view.CaretViewportTop();
		Span<int> tracked = [view.SelectionAnchor, view.CaretOffset];

		document.Buffer.PushStackElement();
		DocumentEdits.Apply(document.Buffer, edits, tracked, minimal: true, out int earliest, out _);
		document.Buffer.PushStackElement();

		if (earliest == int.MaxValue) return;

		view.ExternalEdit(earliest);
		view.Select(tracked[0], tracked[1]);
		view.RestoreCaretViewportTop(caretTop);
		Publish(document);
	}

	private readonly HashSet<Document> _conflicted = [];

	private void ReportSaveConflict(Document document) {
		_conflicted.Add(document.Source ?? document);

		if (document.SourcePath is not { } path) return;

		string name = System.IO.Path.GetFileName(path);

		Notifications.Show(MessageSeverity.Error, $"Failed to save '{name}': The content of the file is newer. Please compare your version with the file contents or overwrite the content of the file with your changes.", ["Compare", "Overwrite"], chosen => {
			if (chosen == 0) CompareFiles(path, path, $"{name} (in file) ↔ {name} (in Forge) - Resolve save conflict");
			else if (chosen == 1) With(document, () => CommitActive(participants: true, overwrite: true), () => document.Save(overwrite: true));
		});
	}

	private bool CommitActive(bool participants, bool overwrite = false) {
		if (participants && ActiveDocument is { } saving) DocumentSaving?.Invoke(saving);

		if (ActiveDocument is not { } document) return false;

		if (!document.Save(overwrite || Settings.Current.GetString("files.saveConflictResolution", ExtensionHostSync.LanguageOf(document)) == "overwriteFileOnDisk")) {
			if (document.HasUserChanges() && document.ConflictsWithDisk()) ReportSaveConflict(document);

			return false;
		}

		_conflicted.Remove(document.Source ?? document);
		DocumentSaved?.Invoke(document);

		if (document.Path is { } savedPath && _documentObservers.Length > 0) PublishDocument(DocumentEvent.Saved, savedPath, document.Buffer.GetText());

		RepositoryFor(document.SourcePath)?.Refresh();
		ActiveDocumentChanged?.Invoke();
		return true;
	}

	public Action? ActiveDocumentChanged;

	public Action<string>? FileOpened;

	private void SyncBreadcrumbs() {
		Group.Breadcrumbs.SetPath(RootPath, ActiveDocument?.Path);
		ActiveDocumentChanged?.Invoke();
	}

	public void Dispose() => Panel.Dispose();

	#endregion

	private bool FloatingWidgetOpen =>
		Find.IsOpen ||
		IntelliSense is { Suggest.IsOpen: true } or { Signature.IsOpen: true } or { Hover.IsOpen: true };

	private bool _floatingLastFrame;
	private int _sourceControlBadge = -1;

	public Action? RequestFrame { get; set; }

	public void UpdateBeforeFrame() {

		PublishActiveDocument();

		SyncFind();

		foreach (EditorGroup group in Groups) {
			if (group.ActiveView is not { } editing) continue;

			if (group.ActiveDiff is null) FoldingRequests.Tick(editing, group.ActiveFilePath, group.ActiveFilePath is { } edited ? IntelliSense?.FeaturesFor(edited) : null, () => RequestFrame?.Invoke());

			ILanguageFeatures? outline = group.ActiveDiff is null && group.ActiveFilePath is { } outlined ? IntelliSense?.FeaturesFor(outlined) : null;
			IReadOnlyList<DocumentSymbol> symbols = group.Symbols.Tick(editing.Buffer, group.ActiveFilePath, outline, () => RequestFrame?.Invoke());

			editing.StickyLineCount = group.ActiveDiff is null && Settings.Current.StickyScrollEnabled ? Settings.Current.StickyScrollMaxLineCount : 0;

			if (symbols.Count > 0) editing.SetStickyScopes(symbols, () => symbols.Select(static symbol => (symbol.Line - 1, symbol.EndLine - 1)));
			else editing.UseFoldingForStickyScopes();

			group.Breadcrumbs.SetSymbols(symbols, editing.CaretLine + 1, editing.CaretColumn + 1);
			editing.FindSettings = Find.Options;
			editing.RevealedQuery = ReferenceEquals(group, FindGroup) && Find.IsOpen && !Find.Query.IsEmpty ? Find.Query.ToString() : null;
		}

		IntelliSense?.Tick();
		History.Observe();

		StatusBar.Errors = Panel.ErrorCount;
		StatusBar.Warnings = Panel.WarningCount;
		StatusBar.Debugging = TitleBar.IsDebugging;
		StatusBar.Sync(ActiveView, BranchName);
		Sidebar.SourceControl.SyncIfStale();
		Sidebar.Graph.SyncIfStale();

		int changes = 0;

		foreach (IGitRepository counted in Repositories?.GetAll() ?? []) changes += counted.GetStaged().Count + counted.GetUnstaged().Count + counted.GetMerge().Count;

		if (changes != _sourceControlBadge) {
			_sourceControlBadge = changes;
			Views?.SetBadge(Sidebar.SourceControlId, changes);
		}

		ActivityBar.SidebarVisible = ShowSidebar;
		ActivityBar.PanelVisible = Panel.IsOpen;
		ActivityBar.AuxiliaryBarVisible = AuxiliaryWidth > 0f;

		Presence?.Update();

		_floatingLastFrame = FloatingWidgetOpen;
	}

	public void RenderEditor(EditorGroup group, IPainter painter, float left, float top, float width, float height) {
		if (group.ActiveView is not { } view) {
			DrawEmptyState(painter, left, top, width, height);
			return;
		}

		Minimap minimap = group.Minimap;
		string? path = group.ActiveFilePath;
		bool active = group.IsActive;

		if (!active) {
			view.CaretVisible = false;

			if (group.ActiveDiff is { } unfocused) unfocused.Original.CaretVisible = false;
		}

		if (_diffEditors.TryGetValue(view, out DiffEditor? diff)) {
			diff.SetInline(width < DiffEditor.InlineBreakpoint * _scale);

			view.ScrollbarOffset = 0f;

			if (!diff.Inline) {
				view.Scale = _scale;
				diff.Render(painter, left, top, width, height, _scale);
				return;
			}
		}

		float minimapWidth = ShowMinimap ? minimap.ComputeWidth(view, painter.GetCode(), width, height, _scale) : 0f;
		bool minimapLeft = minimapWidth > 0f && minimap.IsLeft;
		float scrollbar = Minimap.VerticalScrollbarWidth * _scale;
		float textLeft = minimapLeft ? left + minimapWidth : left;
		float textWidth = minimapWidth <= 0f ? width : Math.Max(0f, width - minimapWidth - (minimapLeft ? 0f : scrollbar));

		IReadOnlyList<DocumentHighlight> occurrences = active ? IntelliSense?.Occurrences.For(path, view.Buffer.Version) ?? [] : [];

		if (TrailingSpaces is { } trailing) {
			float lineHeight = painter.GetCode().GetLineHeight();
			int firstLine = view.LineAtY(view.ScrollY, lineHeight);
			group.Decorations.UpdateVisible(view, trailing, occurrences, firstLine, firstLine + (int)(height / lineHeight) + 1);
		}

		group.Lenses.Apply(view, path, Panel.Problems, RepositoryFor(path), false);
		view.Lightbulb = active && IntelliSense?.Actions.Current is { } bulb ? new TextView.LightbulbMark(bulb.Line, bulb.Column, bulb.InGutter, bulb.AutoFix) : null;
		view.BreakpointProvider = group.MarkFor;
		view.ExecutionTiming = ExecutionTiming?.Invoke();
		view.ExecutionLine = ExecutionLineFor?.Invoke(path ?? string.Empty) ?? -1;
		view.Scale = _scale;
		view.ScrollbarOffset = minimapWidth > 0f && !minimapLeft ? minimapWidth + scrollbar : 0f;

		if (minimapWidth > 0f && !minimapLeft) painter.FillRectangle(left + width - scrollbar, top, scrollbar, height, view.Background);

		view.Render(painter, textLeft, top, textWidth, height);

		if (minimapWidth > 0f) {
			float minimapX = minimapLeft ? left : left + width - scrollbar - minimapWidth;

			if (painter.NeedsPaint(minimapX, top, minimapWidth, height)) {
				minimap.Occurrences = occurrences;
				minimap.Render(painter, view, minimapX, top, height, _scale);
			}
		}
	}

	private static void DrawEmptyState(IPainter painter, float x, float y, float width, float height) {
		painter.FillRectangle(x, y, width, height, Theme.EditorBackground);

		ITextFont font = painter.GetUi();
		ReadOnlySpan<char> message = "Ctrl+P to open a file";

		float textX = x + ((width - font.Measure(message)) / 2f);
		painter.DrawText(font, message, textX, y + (height / 2f), Theme.SectionHeaderForeground);
	}
}
