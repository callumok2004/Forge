using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Theming;
using Forge.UI.Controls;
using Forge.Workbench;

namespace Forge.Shell;

public sealed class EditorPart : Panel
{
	private readonly Workbench _workbench;
	private readonly List<Splitter> _sashes = [];
	private bool _widgetsAttached;

	public EditorPart(Workbench workbench) {
		_workbench = workbench;
		Name = "EditorPart";
		MouseInputEnabled = false;

		foreach (EditorGroup group in workbench.Groups) AddChild(group);

		AddChild(workbench.Find);
	}

	public Action? Resized { get; set; }

	public void Sync(float windowWidth, float windowHeight) {
		float top = _workbench.ShellTop;
		float left = _workbench.PartLeft;

		SetBounds(left, top, _workbench.PartWidth(windowWidth), Math.Max(0f, _workbench.PartBottom(windowHeight) - top));

		_workbench.TrackFocusChange();
		_workbench.LayoutGroups(windowWidth, windowHeight);

		bool added = false;

		foreach (EditorGroup group in _workbench.Groups) {
			if (group.Parent is null) {
				AddChild(group);
				added = true;
			}

			GridRect area = group.Area;
			group.Visible = area is { Width: > 0f, Height: > 0f };
			group.SetBounds(area.Left - left, area.Top - top, area.Width, area.Height);
			group.Sync();
		}

		SyncSashes(left, top, added);

		EditorGroup active = _workbench.Group;
		FindWidget find = _workbench.Find;
		GridRect findArea = _workbench.FindGroup.Area;

		if (added) find.MoveToFront();

		find.SetPos(findArea.Right - left - ((FindWidget.Width + FindWidget.RightMargin) * Scale), _workbench.FindGroup.EditorTop - top + (FindWidget.Offset * Scale));

		if (_workbench.IntelliSense is not { } intelliSense) return;

		if (!_widgetsAttached || added) {
			_widgetsAttached = true;

			foreach (Panel widget in intelliSense.Widgets) {
				if (widget.Parent is null) AddChild(widget);

				widget.MoveToFront();
			}
		}

		float editorHeight = active.EditorHeight;

		if (_workbench.DebugStops is { } stops && active.ActiveView is { } view && Ui is { } ui) {
			if (stops.Widget.Parent is null) AddChild(stops.Widget);
			else if (added) stops.Widget.MoveToFront();

			float gutter = view.GutterWidth(ui.GetFonts().GetCode());
			stops.Place(active.EditorLeft + gutter, active.EditorTop, active.TextWidth - gutter, ui.GetFonts().GetCode().GetLineHeight(), left, top);
		}

		if (_workbench.Peek is { } peek && Ui is { } peekUi) {
			if (peek.Widget.Parent is null) AddChild(peek.Widget);
			else if (added) peek.Widget.MoveToFront();

			peek.Place(active.EditorLeft, active.EditorTop, active.TextWidth, editorHeight, peekUi.GetFonts().GetCode(), left, top);
		}

		intelliSense.Place(left, top, active.EditorLeft, active.EditorTop, active.EditorTop + editorHeight, active.Area.Right);
	}

	private void SyncSashes(float left, float top, bool added) {
		IReadOnlyList<EditorGrid<EditorGroup>.Sash> sashes = _workbench.Grid.Sashes;

		for (int i = 0; i < _sashes.Count; i++) _sashes[i].Visible = i < sashes.Count && sashes[i].Vertical == _sashes[i].Vertical;

		for (int i = 0; i < sashes.Count; i++) {
			if (i == _sashes.Count) _sashes.Add(AddSash(i, sashes[i].Vertical));
			else if (_sashes[i].Vertical != sashes[i].Vertical) {
				RemoveChild(_sashes[i]);
				_sashes[i] = AddSash(i, sashes[i].Vertical);
			}
			else if (added) _sashes[i].MoveToFront();

			GridRect line = sashes[i].Bounds;
			float hit = Metrics.SplitterHitWidth * Scale;

			if (sashes[i].Vertical) _sashes[i].SetBounds(line.Left + (line.Width / 2f) - hit - left, line.Top - top, hit * 2f, line.Height);
			else _sashes[i].SetBounds(line.Left - left, line.Top + (line.Height / 2f) - hit - top, line.Width, hit * 2f);
		}
	}

	private Splitter AddSash(int index, bool vertical) {
		Splitter sash = new(vertical) { Name = "EditorSash" };

		sash.Started = (x, y) => {
			if (index < _workbench.Grid.Sashes.Count) _workbench.Grid.BeginDrag(_workbench.Grid.Sashes[index], vertical ? x : y);
		};

		sash.Dragged = (x, y) => {
			if (index < _workbench.Grid.Sashes.Count && _workbench.Grid.Drag(_workbench.Grid.Sashes[index].Index, vertical ? x : y)) Resized?.Invoke();
		};

		sash.Ended = _workbench.Grid.EndDrag;

		sash.Reset = () => {
			if (index >= _workbench.Grid.Sashes.Count) return;

			EditorGrid<EditorGroup>.Distribute(_workbench.Grid.Sashes[index].Branch);
			Resized?.Invoke();
		};

		AddChild(sash);
		return sash;
	}

	public override void PaintBackground(IPainter painter) {
		painter.PushRoundedClip(ScreenX, ScreenY, Wide, Tall, Metrics.RadiusLarge * Scale);
		painter.FillRectangle(ScreenX, ScreenY, Wide, Tall, Theme.EditorBackground);
	}

	public override void PostChildPaint(IPainter painter) {
		foreach (EditorGrid<EditorGroup>.Sash sash in _workbench.Grid.Sashes) painter.FillRectangle(sash.Bounds.Left, sash.Bounds.Top, sash.Bounds.Width, sash.Bounds.Height, Theme.EditorGroupBorder);

		painter.PopRoundedClip();
	}

	public override void PaintBorder(IPainter painter) {
		float stroke = Metrics.StrokeThickness * Scale;
		painter.StrokeRoundedRectangle(ScreenX + (stroke / 2f), ScreenY + (stroke / 2f), Wide - stroke, Tall - stroke, (Metrics.RadiusLarge * Scale) - (stroke / 2f), stroke, Theme.PanelBorder);

		if (_workbench.ActiveView?.CaretMarker is { } marker && marker.Bottom > marker.Top) painter.FillRectangle(_workbench.Group.EditorLeft, marker.Top, stroke, marker.Bottom - marker.Top, Theme.Accent);
	}
}
