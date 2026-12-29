using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core.Native;
using Forge.Theming;

namespace Forge.UI.Controls;

public delegate void ListRowPainter(IPainter painter, int index, float left, float top, float width, float height, bool selected);

public sealed class ListPanel : Panel
{
	private int _count;
	private int _selected;
	private int _hover = -1;
	private int _first;
	private int _pressed = -1;
	private int _pressRow = -1;
	private int _wheel;

	public float RowHeight { get; init; } = 22f;

	public ListRowPainter? RowPainter { get; set; }

	public Action<int>? Activated { get; set; }

	public Action<int>? DoubleActivated { get; set; }

	public override bool OnMouseDoublePressed(MouseButton button, float x, float y) {
		if (button != MouseButton.Left) return true;

		OnMousePressed(button, x, y);

		int row = RowAt(y);

		if (row >= 0 && button == MouseButton.Left) DoubleActivated?.Invoke(row);

		return true;
	}

	public override bool OnMouseTriplePressed(MouseButton button, float x, float y) => button != MouseButton.Left || OnMousePressed(button, x, y);

	public Action<int>? Hovered { get; set; }

	public int Selected => _selected;

	public int Count => _count;

	public int PaddingRows { get; init; }

	public int VisibleRows => Math.Max(1, (int)(Tall / (RowHeight * Scale)));

	private int PaintedRows => Math.Max(1, (int)MathF.Ceiling(Tall / (RowHeight * Scale)));

	private int MaxFirst => Math.Max(0, _count + PaddingRows - VisibleRows);

	public void SetCount(int count) {
		_count = count;
		_selected = _selected < 0 ? -1 : Math.Clamp(_selected, 0, Math.Max(0, count - 1));
		_first = Math.Clamp(_first, 0, MaxFirst);
		_hover = -1;
		Repaint();
	}

	public void Select(int index, bool reveal = true) {
		if (_count == 0) return;

		_selected = Math.Clamp(index, 0, _count - 1);

		if (!reveal || Tall <= 0f) {
			Repaint();
			return;
		}

		if (_selected < _first) _first = _selected;
		else if (_selected >= _first + VisibleRows) _first = _selected - VisibleRows + 1;

		Repaint();
	}

	private int _pendingReveal = -1;

	public override void OnSizeChanged(float wide, float tall) {
		if (_pendingReveal >= 0 && tall > 0f) {
			int row = _pendingReveal;
			_pendingReveal = -1;
			RevealCentered(row);
			return;
		}

		_first = Math.Clamp(_first, 0, MaxFirst);
	}

	public void RevealCentered(int row) {
		if (row < 0 || row >= _count) return;

		if (Tall <= 0f) {
			_pendingReveal = row;
			return;
		}

		if (row < _first || row >= _first + PaintedRows) _first = row - (VisibleRows / 2);
		else if (row >= _first + VisibleRows) _first = row - VisibleRows + 1;

		_first = Math.Clamp(_first, 0, MaxFirst);
		Repaint();
	}

	public bool IsPointerPress { get; private set; }

	public float PressX => _pressX;

	public int Pressed => _pressed;

	public void MovePress(int row) => _pressed = row;

	public void ClearPress() => IsPointerPress = false;

	public void ClearSelection() {
		if (_selected < 0) return;

		_selected = -1;
		Repaint();
	}

	public bool Navigate(uint key) {
		switch (key) {
			case VirtualKey.Up:
				Select(_count == 0 ? 0 : (_selected - 1 + _count) % _count);
				return true;

			case VirtualKey.Down:
				Select(_count == 0 ? 0 : (_selected + 1) % _count);
				return true;

			case VirtualKey.PageUp:
				Select(_selected - VisibleRows);
				return true;

			case VirtualKey.PageDown:
				Select(_selected + VisibleRows);
				return true;

			case VirtualKey.Return when _count > 0:
				Activated?.Invoke(_selected);
				return true;
		}

		return false;
	}

	private int RowAt(float y) {
		int row = _first + (int)(y / (RowHeight * Scale));
		return row >= 0 && row < _count ? row : -1;
	}

	public Func<int, bool>? CanDrag { get; set; }

	public Action<int, int>? DragMoved { get; set; }

	public Action<int, int, bool>? Dropped { get; set; }

	public Action<int, float, float>? DraggedOutside { get; set; }

	public Action<int, bool>? DroppedOutside { get; set; }

	private bool _outside;

	public const int NoDrop = -2;

	private const float DragThreshold = 4f;

	private bool _dragging;
	private float _pressX;
	private float _pressY;
	private int _dropRow = NoDrop;

	public bool IsDragging => _dragging;

	private void UpdateDrag(float x, float y) {
		if (!_dragging) {
			if (_pressed < 0 || CanDrag?.Invoke(_pressed) != true) return;

			float threshold = DragThreshold * Scale;
			if (MathF.Abs(x - _pressX) < threshold && MathF.Abs(y - _pressY) < threshold) return;

			_dragging = true;
			Ui?.SetMouseCapture(this);
		}

		if (DraggedOutside is { } outside) {
			_outside = x < 0f || y < 0f || x > Wide || y > Tall || _outside;

			if (_outside) outside(_pressed, ScreenX + x, ScreenY + y);
		}

		int target = x < 0f || y < 0f || x > Wide || y > Tall ? NoDrop : RowAt(y);

		if (target == _dropRow) return;

		_dropRow = target;
		DragMoved?.Invoke(_pressed, target);
		Repaint();
	}

	public override void OnCursorMoved(float x, float y) {
		UpdateDrag(x, y);

		int row = RowAt(y);

		if (row == _hover) return;

		RepaintRow(_hover);
		_hover = row;
		RepaintRow(_hover);
		Hovered?.Invoke(row);
	}

	public override void OnCursorExited() {
		RepaintRow(_hover);
		_hover = -1;
		Hovered?.Invoke(-1);
	}

	public Action<int, float, float>? ContextRequested { get; set; }

	public float RowTop(int row) => (row - _first) * RowHeight * Scale;

	public void Reveal(int row) {
		if (row < _first) _first = row;
		else if (row >= _first + VisibleRows) _first = row - VisibleRows + 1;

		_first = Math.Clamp(_first, 0, MaxFirst);
		Repaint();
	}

	public override bool OnMousePressed(MouseButton button, float x, float y) {
		if (button == MouseButton.Right) {
			int row = RowAt(y);

			if (row >= 0) Select(row, reveal: false);

			_pressed = -1;
			ContextRequested?.Invoke(row, x, y);
			return true;
		}

		_pressed = RowAt(y);
		_pressRow = _pressed;
		_pressX = x;
		IsPointerPress = true;
		_pressY = y;

		if (_pressed >= 0) Select(_pressed, reveal: false);

		return true;
	}

	public override void OnMouseCaptureLost() {
		if (!_dragging) return;

		int source = _pressed;
		_dragging = false;
		_dropRow = NoDrop;
		_pressed = -1;
		DragMoved?.Invoke(source, NoDrop);

		if (_outside) DroppedOutside?.Invoke(source, false);

		_outside = false;
		Repaint();
	}

	public override bool OnMouseReleased(MouseButton button, float x, float y) {
		if (button == MouseButton.Right) return true;

		if (_dragging) {
			int source = _pressed;
			int target = _dropRow;

			_dragging = false;
			_dropRow = NoDrop;
			_pressed = -1;

			if (ReferenceEquals(Ui?.GetMouseCapture(), this)) Ui!.SetMouseCapture(null);

			if (_outside) {
				_outside = false;
				DroppedOutside?.Invoke(source, target == NoDrop);
			}

			DragMoved?.Invoke(source, NoDrop);

			if (target != NoDrop) Dropped?.Invoke(source, target, Win32.IsKeyDown(0x11));

			Repaint();
			return true;
		}

		int row = RowAt(y);
		int pressed = _pressed;
		_pressed = -1;

		if (row >= 0 && row == _pressRow && pressed >= 0) Activated?.Invoke(pressed);

		return true;
	}

	public override bool OnMouseWheeled(int delta, float x, float y) {
		int previous = _first;
		_wheel += delta * 3;
		int rows = _wheel / 120;
		_wheel -= rows * 120;
		_first = Math.Clamp(_first - rows, 0, MaxFirst);

		if (_first != previous) Repaint();

		return true;
	}

	private void RepaintRow(int row) {
		if (row < _first || row >= _first + PaintedRows) return;

		float height = RowHeight * Scale;
		Repaint(0f, (row - _first) * height, Wide, height);
	}

	public override void Paint(IPainter painter) {
		if (RowPainter is not { } paintRow) return;

		float scale = Scale;
		float height = RowHeight * scale;
		float inset = Metrics.Space4 * scale;
		int last = Math.Min(_count, _first + PaintedRows);

		painter.PushClip(ScreenX, ScreenY, Wide, Tall);

		for (int row = _first; row < last; row++) {
			float top = ScreenY + ((row - _first) * height);

			if (!painter.NeedsPaint(ScreenX, top, Wide, height)) continue;

			bool selected = row == _selected;

			if (selected) painter.FillRoundedRectangle(ScreenX + inset, top, Wide - (inset * 2f), height, Metrics.RadiusSmall * scale, Theme.ListActiveSelectionBackground);
			else if (row == _hover) painter.FillRoundedRectangle(ScreenX + inset, top, Wide - (inset * 2f), height, Metrics.RadiusSmall * scale, Theme.ListHoverBackground);

			paintRow(painter, row, ScreenX, top, Wide, height, selected);
		}

		painter.PopClip();
	}
}
