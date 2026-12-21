using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Theming;
using Forge.Workbench;

namespace Forge.Shell;

public sealed class EditorDrag : Panel
{
	private const float MoveSeconds = 0.07f;
	private const float FadeSeconds = 0.15f;
	private const float ChipHeight = 24f;
	private const float ChipPadding = 8f;
	private const float ChipOffset = 12f;

	private readonly Workbench _workbench;

	private EditorGroup? _source;
	private int _index;
	private string? _path;
	private string _label = string.Empty;
	private EditorGroup? _target;
	private SplitDirection? _split;
	private int _insert = -1;
	private float _x;
	private float _y;

	private GridRect _from;
	private GridRect _goal;
	private GridRect _shown;
	private float _moved = 1f;
	private float _opacity;
	private bool _overlay;

	public EditorDrag(Workbench workbench) {
		_workbench = workbench;
		Name = "EditorDrag";
		Dock = DockType.None;
		MouseInputEnabled = false;
		Visible = false;
	}

	public bool Active { get; private set; }

	public Action? Finished { get; set; }

	public void MoveTab(EditorGroup source, int index, float x, float y) {
		if (!Active) {
			if ((uint)index >= (uint)source.Documents.Count) return;

			_source = source;
			_index = index;
			_path = null;
			_label = source.Panes[index]?.Title ?? source.Documents[index].Name;
			Begin();
		}

		Track(x, y);
	}

	public void MoveFile(string path, float x, float y) {
		if (!Active) {
			_source = null;
			_path = path;
			_label = Path.GetFileName(path);
			Begin();
		}

		Track(x, y);
	}

	private void Begin() {
		Active = true;
		Visible = true;
		_opacity = 0f;
		_overlay = false;
	}

	private KeyModifiers Modifiers => Ui?.GetModifiers() ?? KeyModifiers.None;

	private bool Copying => _source is not null && (Modifiers & KeyModifiers.Control) != 0 && _index < _source.Panes.Count && _source.Panes[_index] is null;

	public static SplitDirection? Zone(float x, float y, float width, float height, bool splitting) {
		float edge = splitting ? 0.1f : 0f;

		if (x > width * edge && x < width * (1f - edge) && y > height * edge && y < height * (1f - edge)) return null;
		if (x < width / 3f) return SplitDirection.Left;
		if (x > width / 3f * 2f) return SplitDirection.Right;

		return y < height / 2f ? SplitDirection.Up : SplitDirection.Down;
	}

	private void Track(float x, float y) {
		RepaintChip();
		_x = x;
		_y = y;
		RepaintChip();

		EditorGroup? target = null;

		foreach (EditorGroup group in _workbench.Groups)
			if (group.Area.Contains(x, y)) target = group;

		int insert = -1;
		SplitDirection? split = null;
		bool overlay = false;

		if (target is not null) {
			float top = target.Area.Top + (target.Documents.Count > 0 ? TabStrip.Height(Scale) : 0f);

			if (y < top) insert = target.Tabs.InsertIndexAt(x);
			else if (!(ReferenceEquals(target, _source) && target.Documents.Count < 2 && !Copying)) {
				bool splitting = (Settings("workbench.editor.splitOnDragAndDrop") ?? true) != ((Modifiers & KeyModifiers.Alt) != 0);
				split = Zone(x - target.Area.Left, y - top, target.Area.Width, target.Area.Bottom - top, splitting);
				overlay = true;
				MoveOverlay(Highlight(target.Area with { Top = top, Height = target.Area.Bottom - top }, split), !ReferenceEquals(target, _target) || !_overlay);
			}
		}

		if (!ReferenceEquals(target, _target) || insert != _insert) {
			if (_target is not null) _target.Tabs.DropIndex = -1;
			if (target is not null) target.Tabs.DropIndex = insert;
		}

		_target = target;
		_insert = insert;
		_split = split;

		if (overlay != _overlay) {
			_overlay = overlay;
			SetThinking(true);
		}
	}

	private static bool? Settings(string key) => Forge.Core.Settings.Current.GetBoolean(key);

	private static GridRect Highlight(GridRect area, SplitDirection? split) => split switch {
		SplitDirection.Left => area with { Width = area.Width / 2f },
		SplitDirection.Right => area with { Left = area.Left + (area.Width / 2f), Width = area.Width / 2f },
		SplitDirection.Up => area with { Height = area.Height / 2f },
		SplitDirection.Down => area with { Top = area.Top + (area.Height / 2f), Height = area.Height / 2f },
		_ => area,
	};

	private void MoveOverlay(GridRect goal, bool jump) {
		if (jump) {
			RepaintArea(_shown);
			_goal = _from = _shown = goal;
			_moved = 1f;
			RepaintArea(_shown);
			return;
		}

		if (goal == _goal) return;

		_from = _shown;
		_goal = goal;
		_moved = 0f;
		SetThinking(true);
	}

	public override void OnThink(float deltaSeconds) {
		RepaintArea(_shown);

		_moved = MathF.Min(1f, _moved + (deltaSeconds / MoveSeconds));

		float eased = 1f - ((1f - _moved) * (1f - _moved));
		_shown = new GridRect(Mix(_from.Left, _goal.Left), Mix(_from.Top, _goal.Top), Mix(_from.Width, _goal.Width), Mix(_from.Height, _goal.Height));

		float target = _overlay ? 1f : 0f;
		float step = deltaSeconds / FadeSeconds;
		_opacity = _opacity < target ? MathF.Min(target, _opacity + step) : MathF.Max(target, _opacity - step);

		RepaintArea(_shown);

		if (_moved >= 1f && _opacity == target) SetThinking(false);

		float Mix(float from, float to) => from + ((to - from) * eased);
	}

	public void Drop() {
		if (!Active) return;

		EditorGroup? target = _target;
		EditorGroup? source = _source;
		SplitDirection? split = _split;
		int insert = _insert;
		bool copy = Copying;
		bool valid = target is not null && (insert >= 0 || _overlay);

		Cancel();

		if (!valid || target is null) return;

		if (source is null) {
			DropFile(target, split, insert);
		}
		else if (insert < 0 && split is { } direction && source.Documents.Count == 1 && !copy) {
			_workbench.Grid.Move(source, target, direction);
			_workbench.FocusGroup(source);
		}
		else {
			if (split is { } side && insert < 0) target = _workbench.AddGroup(target, side);
			if (insert >= 0 || !ReferenceEquals(source, target)) _workbench.MoveEditor(source, _index, target, insert >= 0 ? insert : target.ActiveIndex + 1, copy);
		}

		Finished?.Invoke();
	}

	private void DropFile(EditorGroup target, SplitDirection? split, int insert) {
		if (_path is not { } path) return;
		if (insert < 0 && split is { } direction && target.Documents.Count > 0) target = _workbench.AddGroup(target, direction);

		_workbench.FocusGroup(target);
		_workbench.OpenFile(path, preview: false);

		if (insert >= 0 && _workbench.ActiveIndex >= 0) _workbench.MoveEditor(target, _workbench.ActiveIndex, target, insert, copy: false);
	}

	public void Cancel() {
		if (!Active) return;

		if (_target is not null) _target.Tabs.DropIndex = -1;

		RepaintArea(_shown);
		RepaintChip();
		Active = false;
		Visible = false;
		_overlay = false;
		_target = null;
		_insert = -1;
		_split = null;
		SetThinking(false);
	}

	private void RepaintArea(GridRect area) => Repaint(area.Left - ScreenX - 1f, area.Top - ScreenY - 1f, area.Width + 2f, area.Height + 2f);

	private float ChipWidth => Ui is { } ui ? ui.GetFonts().GetUi().Measure(_label) + (((ChipPadding * 3f) + Metrics.IconSize) * Scale) : 0f;

	private void RepaintChip() => Repaint(_x + (ChipOffset * Scale) - ScreenX - 1f, _y + (ChipOffset * Scale) - ScreenY - 1f, ChipWidth + 2f, (ChipHeight * Scale) + 2f);

	public override void Paint(IPainter painter) {
		if (_opacity > 0f && _shown.Width > 0f) painter.FillRectangle(_shown.Left, _shown.Top, _shown.Width, _shown.Height, Theme.EditorDropBackground.WithAlpha(Theme.EditorDropBackground.A * _opacity));

		ITextFont font = painter.GetUi();
		float scale = Scale;
		float left = MathF.Round(_x + (ChipOffset * scale));
		float top = MathF.Round(_y + (ChipOffset * scale));
		float height = ChipHeight * scale;
		float icon = Metrics.IconSize * scale;
		float padding = ChipPadding * scale;

		painter.FillRoundedRectangle(left, top, ChipWidth, height, Metrics.RadiusSmall * scale, Theme.EditorBackground.WithAlpha(0.95f));
		painter.StrokeRoundedRectangle(left + 0.5f, top + 0.5f, ChipWidth - 1f, height - 1f, Metrics.RadiusSmall * scale, 1f, Theme.PanelBorder);

		if (!painter.DrawFileIcon(_label, left + padding + (icon / 2f), top + (height / 2f), icon)) painter.DrawIcon(Codicon.File, left + padding + (icon / 2f), top + (height / 2f), icon, Theme.TabActiveForeground);

		painter.DrawText(font, _label, left + (padding * 2f) + icon, top + ((height - font.GetLineHeight()) / 2f) + font.GetBaseline(), Theme.TabActiveForeground);
	}
}
