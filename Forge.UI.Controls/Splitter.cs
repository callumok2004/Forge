using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Theming;

namespace Forge.UI.Controls;

public sealed class Splitter : Panel
{
	private const float SashSize = 4f;

	private bool _dragging;

	public Splitter(bool vertical) {
		Vertical = vertical;
		Cursor = vertical ? CursorCode.SizeWestEast : CursorCode.SizeNorthSouth;
	}

	public bool Vertical { get; }

	public Action<float, float>? Started { get; set; }

	public Action<float, float>? Dragged { get; set; }

	public Action? Ended { get; set; }

	public Action? Reset { get; set; }

	public override void OnCursorEntered() => Repaint();

	public override void OnCursorExited() => Repaint();

	public override bool OnMousePressed(MouseButton button, float x, float y) {
		if (button != MouseButton.Left) return true;

		_dragging = true;
		Ui?.SetMouseCapture(this);

		(float absX, float absY) = GetAbsPos();
		Started?.Invoke(absX + x, absY + y);
		Repaint();
		return true;
	}

	public override bool OnMouseDoublePressed(MouseButton button, float x, float y) {
		if (Reset is null) return OnMousePressed(button, x, y);
		if (button == MouseButton.Left) Reset();

		return true;
	}

	public override void OnCursorMoved(float x, float y) {
		if (!_dragging) return;

		(float absX, float absY) = GetAbsPos();
		Dragged?.Invoke(absX + x, absY + y);
	}

	public override bool OnMouseReleased(MouseButton button, float x, float y) {
		if (!_dragging) return true;

		_dragging = false;
		Ended?.Invoke();

		if (ReferenceEquals(Ui?.GetMouseCapture(), this)) Ui!.SetMouseCapture(null);

		Repaint();
		return true;
	}

	public override void OnMouseCaptureLost() {
		if (!_dragging) return;

		_dragging = false;
		Ended?.Invoke();
		Repaint();
	}

	public override void Paint(IPainter painter) {
		if (!_dragging && !IsCursorOver) return;

		float sash = SashSize * Scale;

		if (Vertical) painter.FillRectangle(ScreenX + ((Wide - sash) / 2f), ScreenY, sash, Tall, Theme.FocusBorder);
		else painter.FillRectangle(ScreenX, ScreenY + ((Tall - sash) / 2f), Wide, sash, Theme.FocusBorder);
	}
}
