using System.Text;

using Forge.Common.Commands;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core.Native;
using Forge.Theming;
using Forge.UI.Controls;

namespace Forge.Workbench;

public sealed class OutputView : Panel
{
	private const float PaddingLeft = 20f;
	private const float ScrollbarWidth = 14f;
	private const float MinimumThumb = 20f;
	private const float FilterFontSize = 12f;

	private readonly PanelPart _part;
	private readonly OutputModel _model = new();

	private float _scrollY;
	private bool _locked;
	private (int Line, int Column) _anchor = (-1, 0);
	private (int Line, int Column) _focus = (-1, 0);
	private bool _selecting;
	private bool _thumbHovered;
	private float? _thumbGrab;
	private float _rowHeight = 1f;
	private float _cell = 1f;
	private ITextFont? _font;
	private OutputLink? _linkHovered;
	private bool _warmed;

	public OutputView(PanelPart part) {
		_part = part;
		Name = "Output";
		Dock = DockType.Fill;
		Cursor = CursorCode.IBeam;
		KeyboardInputEnabled = true;

		Filter = new TextEntry { Name = "OutputFilter", Placeholder = "Filter (e.g. text, !excludeText, text1,text2)", FontSize = FilterFontSize };
		Filter.TextChanged = () => {
			_model.SetFilter(Filter.Text);
			FiltersChanged();
		};
	}

	public TextEntry Filter { get; }

	public Action? StateChanged { get; set; }

	public bool HasLevelFilter => Array.IndexOf(_model.Levels, false) >= 0;

	private IOutputChannel Channel => _part.ActiveChannel;

	private bool HasSelection => _anchor.Line >= 0 && _anchor != _focus;

	private float MaxScroll => MathF.Max(0f, (_model.RowCount * _rowHeight) - Tall);

	public bool ScrollLocked {
		get => _locked;
		set {
			if (_locked == value) return;

			_locked = value;

			if (!value) _scrollY = MaxScroll;

			StateChanged?.Invoke();
			Repaint();
		}
	}

	private void FiltersChanged() {
		ClearSelection();
		StateChanged?.Invoke();
		Repaint();
	}

	public void OpenLevelMenu(float x, float y) {
		Menu menu = new();

		foreach (OutputLevel level in Enum.GetValues<OutputLevel>()) menu.Add(new MenuItem(level.ToString(), null, () => {
			_model.SetLevel(level, !_model.Levels[(int)level]);
			FiltersChanged();
		}) { Checked = _model.Levels[(int)level] });

		menu.Open(x, y);
	}

	public void ResetScroll() {
		_locked = false;
		_scrollY = float.MaxValue;
		ClearSelection();
		StateChanged?.Invoke();
	}

	public void ClearSelection() {
		_anchor = _focus = (-1, 0);
		Repaint();
	}

	public void SelectAll() {
		if (_model.Lines.Count == 0) return;

		_anchor = (0, 0);
		_focus = (_model.Lines.Count - 1, _model.Lines[^1].Text.Length);
		Repaint();
	}

	private ((int Line, int Column) Start, (int Line, int Column) End) Ordered() => _anchor.CompareTo(_focus) <= 0 ? (_anchor, _focus) : (_focus, _anchor);

	public string Copy() {
		if (!HasSelection) return string.Empty;

		((int Line, int Column) start, (int Line, int Column) end) = Ordered();
		StringBuilder builder = new();
		bool first = true;

		for (int i = start.Line; i <= end.Line && i < _model.Lines.Count; i++) {
			OutputLine line = _model.Lines[i];

			if (line.Hidden) continue;
			if (!first) builder.Append(Environment.NewLine);

			first = false;
			int from = i == start.Line ? Math.Min(start.Column, line.Text.Length) : 0;
			int to = i == end.Line ? Math.Min(end.Column, line.Text.Length) : line.Text.Length;
			builder.Append(line.Text.AsSpan(from, Math.Max(0, to - from)));
		}

		return builder.ToString();
	}

	private void Sync(ITextFont font) {
		_font = font;
		_rowHeight = font.GetLineHeight();
		_cell = font.GetCellWidth();

		int columns = Math.Max(10, (int)((Wide - ((PaddingLeft + ScrollbarWidth) * Scale)) / _cell));

		if (_model.Sync(Channel, columns, out int removed, out int removedRows)) {
			if (removed > 0) {
				_anchor = _anchor.Line < 0 ? _anchor : Shift(_anchor, removed);
				_focus = _focus.Line < 0 ? _focus : Shift(_focus, removed);

				if (_locked) _scrollY -= removedRows * _rowHeight;
			}
		}

		_scrollY = _locked ? Math.Clamp(_scrollY, 0f, MaxScroll) : MaxScroll;
	}

	private static (int Line, int Column) Shift((int Line, int Column) position, int removed) => position.Line < removed ? (0, 0) : (position.Line - removed, position.Column);

	private (int Line, int Column) PositionAt(float x, float y) {
		if (_model.RowCount == 0 || _font is not { } font) return (-1, 0);

		int row = Math.Clamp((int)MathF.Floor((y + _scrollY) / _rowHeight), 0, _model.RowCount - 1);
		int index = _model.LineAtRow(row);
		OutputLine line = _model.Lines[index];
		(int start, int end) = line.Row(Math.Clamp(row - line.FirstRow, 0, line.Breaks.Length));
		float cursor = PaddingLeft * Scale;

		for (int i = start; i < end; i++) {
			float advance = font.GetAdvance(line.Text[i]);

			if (x < cursor + (advance / 2f)) return (index, i);

			cursor += advance;
		}

		return (index, end);
	}

	private OutputLink? LinkAt(float x, float y) {
		(int index, int column) = PositionAt(x, y);

		if (index < 0) return null;

		foreach (OutputLink link in OutputModel.LinksOf(_model.Lines[index]))
			if (column >= link.Start && column < link.Start + link.Length) return link;

		return null;
	}

	private bool OnScrollbar(float x) => MaxScroll > 0f && x >= Wide - (ScrollbarWidth * Scale);

	private (float Top, float Height) Thumb() {
		float height = MathF.Max(MinimumThumb * Scale, Tall * Tall / (_model.RowCount * _rowHeight));
		return (MaxScroll <= 0f ? 0f : _scrollY / MaxScroll * (Tall - height), height);
	}

	private void ScrollTo(float value) {
		float next = Math.Clamp(value, 0f, MaxScroll);
		bool bottom = next >= MaxScroll - 0.5f;

		if (next == _scrollY && _locked == !bottom) return;

		_scrollY = next;

		if (_locked == bottom) {
			_locked = !bottom;
			StateChanged?.Invoke();
		}

		Repaint();
	}

	public override bool OnMousePressed(MouseButton button, float x, float y) {
		RequestFocus();

		if (button == MouseButton.Right) {
			OpenContextMenu(x, y);
			return true;
		}

		if (button != MouseButton.Left) return true;

		if (OnScrollbar(x)) {
			(float top, float height) = Thumb();

			if (y < top || y >= top + height) ScrollTo((y - (height / 2f)) / (Tall - height) * MaxScroll);

			_thumbGrab = y - Thumb().Top;
			Ui?.SetMouseCapture(this);
			Repaint();
			return true;
		}

		if ((Ui?.GetModifiers() & KeyModifiers.Control) != 0 && LinkAt(x, y) is { } link) {
			_part.OpenLink?.Invoke(link);
			return true;
		}

		(int Line, int Column) position = PositionAt(x, y);

		if ((Ui?.GetModifiers() & KeyModifiers.Shift) != 0 && _anchor.Line >= 0) _focus = position;
		else _anchor = _focus = position;

		_selecting = position.Line >= 0;

		if (_selecting) {
			Ui?.SetMouseCapture(this);
			SetLockQuietly(position.Line != _model.Lines.Count - 1);
		}

		Repaint();
		return true;
	}

	private void SetLockQuietly(bool locked) {
		if (_locked == locked || !(Forge.Core.Settings.Current.GetBoolean("output.smartScroll.enabled") ?? true)) return;

		_locked = locked;
		StateChanged?.Invoke();
	}

	private void OpenContextMenu(float x, float y) {
		Menu menu = new();
		menu.Add(new MenuItem("Copy", null, HasSelection ? () => Clipboard.SetText(Copy()) : null));
		menu.Add(new MenuItem("Select All", null, SelectAll));
		menu.AddSeparator();
		menu.Add(new MenuItem("Clear Output", "workbench.output.action.clearOutput", _part.ClearOutput));
		menu.Open(ScreenX + x, ScreenY + y);
	}

	public override bool OnMouseDoublePressed(MouseButton button, float x, float y) {
		if (button != MouseButton.Left || OnScrollbar(x)) return OnMousePressed(button, x, y);

		(int line, int column) = PositionAt(x, y);

		if (line < 0 || _model.Lines[line].Text.Length == 0) return true;

		(int start, int end) = WordRange.At(_model.Lines[line].Text, column, WordRange.EditorSeparators);
		_anchor = (line, start);
		_focus = (line, end);
		Repaint();
		return true;
	}

	public override bool OnMouseTriplePressed(MouseButton button, float x, float y) {
		if (button != MouseButton.Left || OnScrollbar(x)) return OnMousePressed(button, x, y);

		(int line, _) = PositionAt(x, y);

		if (line < 0) return true;

		_anchor = (line, 0);
		_focus = line + 1 < _model.Lines.Count ? (line + 1, 0) : (line, _model.Lines[line].Text.Length);
		Repaint();
		return true;
	}

	public override void OnCursorMoved(float x, float y) {
		if (_thumbGrab is { } grab) {
			ScrollTo((y - grab) / MathF.Max(1f, Tall - Thumb().Height) * MaxScroll);
			return;
		}

		bool hovered = OnScrollbar(x);

		if (hovered != _thumbHovered) {
			_thumbHovered = hovered;
			Repaint();
		}

		if (!_selecting) {
			OutputLink? link = hovered || (Ui?.GetModifiers() & KeyModifiers.Control) == 0 ? null : LinkAt(x, y);
			Cursor = hovered ? CursorCode.Arrow : link is not null ? CursorCode.Hand : CursorCode.IBeam;

			if (link == _linkHovered) return;

			_linkHovered = link;
			Repaint();
			return;
		}

		if (y < 0f) ScrollTo(_scrollY - _rowHeight);
		else if (y > Tall) ScrollTo(_scrollY + _rowHeight);

		(int Line, int Column) position = PositionAt(x, Math.Clamp(y, 0f, Tall - 1f));

		if (position.Line < 0 || position == _focus) return;

		_focus = position;
		Repaint();
	}

	public override void OnCursorExited() {
		if (!_thumbHovered && _linkHovered is null) return;

		_thumbHovered = false;
		_linkHovered = null;
		Repaint();
	}

	public override bool OnMouseReleased(MouseButton button, float x, float y) {
		_selecting = false;
		_thumbGrab = null;

		if (ReferenceEquals(Ui?.GetMouseCapture(), this)) Ui!.SetMouseCapture(null);

		Repaint();
		return true;
	}

	public override void OnMouseCaptureLost() {
		_selecting = false;
		_thumbGrab = null;
	}

	public override bool OnKeyCodePressed(uint key, KeyModifiers modifiers) {
		bool control = (modifiers & KeyModifiers.Control) != 0;

		switch (key) {
			case VirtualKey.C when control:
				if (HasSelection) Clipboard.SetText(Copy());
				return true;

			case VirtualKey.A when control:
				SelectAll();
				return true;

			case VirtualKey.F when control:
				Filter.RequestFocus();
				return true;

			case VirtualKey.Home when control:
				ScrollTo(0f);
				return true;

			case VirtualKey.End when control:
				ScrollTo(MaxScroll);
				return true;

			case VirtualKey.PageUp:
				ScrollTo(_scrollY - Tall + _rowHeight);
				return true;

			case VirtualKey.PageDown:
				ScrollTo(_scrollY + Tall - _rowHeight);
				return true;

			case VirtualKey.Up:
				ScrollTo(_scrollY - _rowHeight);
				return true;

			case VirtualKey.Down:
				ScrollTo(_scrollY + _rowHeight);
				return true;
		}

		return false;
	}

	public override bool OnMouseWheeled(int delta, float x, float y) {
		ScrollTo(_scrollY - (delta / 120f * 3f * _rowHeight));
		return true;
	}

	public override void Paint(IPainter painter) {
		if (!_warmed) {
			_warmed = true;

			if (!OutputModel.IsWarm) OutputModel.Warm().ContinueWith(_ => _part.MarkDirty(), TaskScheduler.Default);
		}

		Sync(painter.GetCode());

		ITextFont font = _font!;
		float left = ScreenX + (PaddingLeft * Scale);
		bool selection = HasSelection;
		((int Line, int Column) start, (int Line, int Column) end) = selection ? Ordered() : ((-1, 0), (-1, 0));
		Color highlight = HasFocus ? Theme.SelectionBackground : Theme.SelectionBackground.WithAlpha(0.6f);

		painter.PushClip(ScreenX, ScreenY, Wide, Tall);

		int row = (int)(_scrollY / _rowHeight);

		if (_model.RowCount > 0) {
			for (int index = _model.LineAtRow(row); index < _model.Lines.Count; index++) {
				OutputLine line = _model.Lines[index];

				if (line.Hidden) continue;

				float lineTop = MathF.Round(ScreenY + (line.FirstRow * _rowHeight) - _scrollY);

				if (lineTop >= ScreenY + Tall) break;

				for (int part = 0; part < line.Rows; part++) {
					float top = lineTop + (part * _rowHeight);

					if (top + _rowHeight < ScreenY || top >= ScreenY + Tall || !painter.NeedsPaint(ScreenX, top, Wide, _rowHeight)) continue;

					PaintRow(painter, font, line, line.Row(part), left, top, selection && index >= start.Line && index <= end.Line, index == start.Line ? start.Column : 0, index == end.Line ? end.Column : int.MaxValue, highlight);
				}
			}
		}

		if (MaxScroll > 0f) {
			(float top, float height) = Thumb();
			painter.FillRectangle(ScreenX + Wide - (ScrollbarWidth * Scale), ScreenY + top, ScrollbarWidth * Scale, height, _thumbGrab is not null ? Theme.ScrollbarSliderActive : _thumbHovered ? Theme.ScrollbarSliderHover : Theme.ScrollbarSlider);
		}

		painter.PopClip();
	}

	private void PaintRow(IPainter painter, ITextFont font, OutputLine line, (int Start, int End) row, float left, float top, bool selected, int from, int to, Color highlight) {
		ReadOnlySpan<char> text = line.Text;

		float X(int column) => left + font.Measure(line.Text.AsSpan(row.Start, column - row.Start));

		foreach ((int start, int length) in line.Matches) {
			int first = Math.Max(start, row.Start);
			int last = Math.Min(start + length, row.End);

			if (first < last) painter.FillRectangle(X(first), top, X(last) - X(first), _rowHeight, Theme.FindMatchHighlightBackground);
		}

		if (selected) {
			int first = Math.Clamp(from, row.Start, row.End);
			int last = Math.Clamp(to, row.Start, row.End);
			float width = X(last) - X(first) + (to > text.Length && row.End == text.Length ? _cell : 0f);

			if (width > 0f && to > row.Start && from <= row.End) painter.FillRectangle(X(first), top, width, _rowHeight, highlight);
		}

		float baseline = top + font.GetBaseline();
		int cursor = row.Start;

		foreach ((int start, int length, Color color) in OutputModel.IsWarm ? OutputModel.ColorsOf(line) : []) {
			int first = Math.Max(start, cursor);
			int last = Math.Min(start + length, row.End);

			if (first >= last) continue;
			if (first > cursor) painter.DrawText(font, text[cursor..first], X(cursor), baseline, Theme.EditorForeground);

			painter.DrawText(font, text[first..last], X(first), baseline, color);
			cursor = last;
		}

		if (cursor < row.End) painter.DrawText(font, text[cursor..row.End], X(cursor), baseline, Theme.EditorForeground);

		foreach (OutputLink link in OutputModel.LinksOf(line)) {
			int first = Math.Max(link.Start, row.Start);
			int last = Math.Min(link.Start + link.Length, row.End);

			if (first >= last) continue;

			bool active = _linkHovered == link;

			if (active) painter.DrawText(font, text[first..last], X(first), baseline, Theme.TextLinkActiveForeground);

			painter.FillRectangle(X(first), baseline + (2f * Scale), X(last) - X(first), MathF.Max(1f, Scale), active ? Theme.TextLinkActiveForeground : Theme.EditorForeground.WithAlpha(0.35f));
		}
	}
}
