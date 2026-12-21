using Forge.Common.Debug;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core;
using Forge.Editor;
using Forge.Git;
using Forge.Theming;
using Forge.UI.Controls;
using Forge.Workbench;
using Forge.Workspace;

namespace Forge.Shell;

public sealed class EditorGroup : Panel
{
	private readonly Workbench _workbench;
	private EditorPane? _shownPane;

	public EditorGroup(Workbench workbench) {
		_workbench = workbench;
		Name = "EditorGroup";
		MouseInputEnabled = false;
		Dock = DockType.None;
		MarkFor = line => ActiveFilePath is { Length: > 0 } path ? workbench.BreakpointMarkFor?.Invoke(path, line) ?? BreakpointMark.None : BreakpointMark.None;

		AddChild(Tabs);
		AddChild(Breadcrumbs);
		AddChild(Content = new EditorContent(workbench, this) { ContextKey = ContextKeys.EditorTextFocus });
	}

	public List<Document> Documents { get; } = [];

	public List<TextView> Views { get; } = [];

	public List<EditorPane?> Panes { get; } = [];

	public int ActiveIndex { get; internal set; } = -1;

	public Document? Preview { get; internal set; }

	public long LastActive { get; internal set; }

	public TabStrip Tabs { get; } = new();

	public Breadcrumbs Breadcrumbs { get; } = new();

	public SymbolRequests Symbols { get; } = new();

	public EditorContent Content { get; }

	public Minimap Minimap { get; } = new();

	public GitDiff Diff { get; } = new();

	public EditorDecorations Decorations { get; } = new();

	public EditorLenses Lenses { get; } = new();

	public Func<int, BreakpointMark> MarkFor { get; }

	public GridRect Area { get; internal set; }

	public bool IsActive => ReferenceEquals(_workbench.Group, this);

	public Document? ActiveDocument => ActiveIndex >= 0 && Panes[ActiveIndex] is null ? Documents[ActiveIndex] : null;

	public TextView? ActiveView => ActiveIndex >= 0 && Panes[ActiveIndex] is null ? Views[ActiveIndex] : null;

	public EditorPane? ActivePane => ActiveIndex >= 0 ? Panes[ActiveIndex] : null;

	public string? ActiveFilePath => ActiveDocument?.Path;

	public DiffEditor? ActiveDiff => ActiveView is { } view ? _workbench.DiffOf(view) : null;

	public TextView? FocusedView => ActiveDiff is { OriginalFocused: true } diff ? diff.Original : ActiveView;

	public int PreviewIndex => Preview is { } preview ? Documents.IndexOf(preview) : -1;

	public Codicon? PaneIcon(int index) => Panes[index]?.Icon;

	private float HeaderHeight => TabStrip.Height(_workbench.Scale) + Breadcrumbs.Height(_workbench.Scale);

	public float EditorLeft => Area.Left;

	public float EditorTop => Area.Top + HeaderHeight;

	public float EditorHeight => MathF.Max(0f, Area.Height - HeaderHeight);

	private float MinimapWidth => _workbench.ShowMinimap && Minimap.Enabled ? Minimap.Width : 0f;

	public float TextInset => MinimapWidth > 0f && Minimap.IsLeft ? MinimapWidth : 0f;

	private float TextReserve => MinimapWidth > 0f ? MinimapWidth + (Minimap.IsLeft ? 0f : Minimap.VerticalScrollbarWidth * _workbench.Scale) : 0f;

	public float TextAreaWidth(float editorWidth) => MathF.Max(0f, editorWidth - TextReserve);

	public float TextWidth => TextAreaWidth(Area.Width);

	public void AddDamage(DamageRegion damage, IPainter painter, bool everything) {
		if (Area.Width <= 0f || Area.Height <= 0f) return;

		if (ActiveView is not { } view) {
			damage.Add(PixelRect.Around(Area.Left, Area.Top, Area.Width, Area.Height));
			return;
		}

		damage.Add(everything ? PixelRect.Around(EditorLeft, EditorTop, Area.Width, EditorHeight) : view.PendingDamage(painter.GetCode(), EditorLeft + TextInset, EditorTop, TextWidth, EditorHeight));
		damage.Add(PixelRect.Around(EditorLeft, Area.Top, Area.Width, HeaderHeight));

		if (MinimapWidth > 0f) damage.Add(PixelRect.Around(Minimap.IsLeft ? EditorLeft : EditorLeft + Area.Width - TextReserve, EditorTop, TextReserve, EditorHeight));
	}

	public void Sync() {
		if (Preview is { } preview && preview.IsDirty()) Preview = null;

		Tabs.Focused = IsActive;
		Tabs.Sync(Documents, ActiveIndex, PaneIcon, PreviewIndex);
		Breadcrumbs.Visible = ActiveView is not null && Core.Settings.Current.BreadcrumbsEnabled;

		EditorPane? pane = ActivePane;
		Content.Visible = pane is null;

		if (!ReferenceEquals(pane, _shownPane)) {
			if (_shownPane is not null && ReferenceEquals(_shownPane.Parent, this)) _shownPane.Visible = false;

			_shownPane = pane;
		}

		if (pane is null) return;

		if (!ReferenceEquals(pane.Parent, this)) {
			pane.Parent?.RemoveChild(pane);
			AddChild(pane);
		}

		pane.Visible = true;
		pane.Dock = DockType.None;

		float top = TabStrip.Height(_workbench.Scale);
		pane.SetBounds(0f, top, Wide, Tall - top);
	}

	public override void PerformLayout() {
		Tabs.SetSize(Wide, TabStrip.Height(Scale));
		Breadcrumbs.SetSize(Wide, Breadcrumbs.Height(Scale));

		base.PerformLayout();
	}
}
