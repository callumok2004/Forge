using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core;
using Forge.Core.Native;
using Forge.Theming;
using Forge.UI.Controls;

namespace Forge.Workbench;

public sealed class SavedSearchPopup : Panel
{
	private const float Width = 340f;
	private const float Padding = 8f;
	private const float EntryHeight = 26f;
	private const float SaveWidth = 64f;
	private const float RowHeight = 42f;
	private const float MessageHeight = 34f;
	private const float RemoveSize = 22f;
	private const float ShadowBlur = 10f;
	private const int ShadowSteps = 5;
	private const int MaximumRows = 8;

	private readonly TextEntry _name = new() { Name = "SavedSearchName", Placeholder = "Name this search", FontSize = 13f, FocusLost = static () => { } };
	private readonly List<SavedSearch> _items;
	private readonly SavedSearch _current;
	private readonly int _existing;
	private float _anchorRight;
	private float _anchorTop;
	private int _first;
	private int _selected = -1;
	private bool _hoverRemove;
	private bool _hoverSave;

	public SavedSearchPopup(IReadOnlyList<SavedSearch> items, SavedSearch current) {
		Name = "SavedSearchPopup";
		KeyboardInputEnabled = true;
		MouseInputEnabled = true;
		_items = [.. items];
		_current = current;
		_existing = _items.FindIndex(item => item.Matches(current));
		_name.Visible = CanSave;
		_name.Submitted = Save;

		if (_existing >= 0) _name.SetText(_items[_existing].Name);

		AddChild(_name);
	}

	public Action<SavedSearch>? Chosen { get; set; }

	public Action<IReadOnlyList<SavedSearch>>? Changed { get; set; }

	public Action? Closed { get; set; }

	private bool CanSave => _current.Pattern.Length > 0;

	private int VisibleRows => Math.Min(MaximumRows, _items.Count);

	private float ListTop => (CanSave ? EntryHeight + (Padding * 2f) : Padding / 2f) * Scale;

	public void Open(float right, float top) {
		_anchorRight = right;
		_anchorTop = top;
		MakePopup();
		InvalidateLayout();

		if (CanSave) {
			_name.RequestFocus();
			_name.SelectAll();
		}
		else {
			RequestFocus();
		}
	}

	private void Damage() {
		float bleed = (ShadowBlur + 2f) * Scale;
		Ui?.Repaint(PixelRect.Around(X - bleed, Y - bleed, Wide + (bleed * 2f), Tall + (bleed * 2f)));
	}

	private void Close() {
		if (!IsPopup) return;

		Damage();
		ClosePopup();
		Closed?.Invoke();
	}

	public override void OnPopupDismissed() => Close();

	private void Save() {
		if (_selected >= 0) {
			Choose(_selected);
			return;
		}

		if (!CanSave) return;

		string name = _name.Text.Trim().ToString();
		SavedSearch saved = _current with { Name = name.Length > 0 ? name : _current.Pattern };

		if (_existing >= 0) _items[_existing] = saved;
		else _items.Insert(0, saved);

		Changed?.Invoke(_items);
		Close();
	}

	private void Choose(int index) {
		SavedSearch chosen = _items[index];
		Close();
		Chosen?.Invoke(chosen);
	}

	private void Remove(int index) {
		SavedSearch removed = _items[index];
		Damage();
		_items.RemoveAt(index);
		Changed?.Invoke(_items);

		if (removed.Matches(_current)) {
			Close();
			return;
		}

		_selected = -1;
		_hoverRemove = false;
		_first = Math.Clamp(_first, 0, Math.Max(0, _items.Count - MaximumRows));
		InvalidateLayout();
		Damage();
	}

	public override void PerformLayout() {
		if (Ui is not { } ui) return;

		float scale = Scale;
		float width = Width * scale;
		float height = ListTop + ((_items.Count == 0 ? MessageHeight : (VisibleRows * RowHeight) + (Padding / 2f)) * scale);

		SetBounds(Math.Clamp(_anchorRight - width, 0f, Math.Max(0f, ui.GetViewportWidth() - width)), Math.Max(0f, Math.Min(_anchorTop, ui.GetViewportHeight() - height)), width, height);
		_name.SetBounds(Padding * scale, Padding * scale, width - (((Padding * 3f) + SaveWidth) * scale), EntryHeight * scale);
		base.PerformLayout();
	}

	private int RowAt(float y) {
		if (y < ListTop) return -1;

		int row = (int)((y - ListTop) / (RowHeight * Scale));
		return row < VisibleRows ? row + _first : -1;
	}

	private bool InSave(float x, float y) => CanSave && x >= Wide - ((Padding + SaveWidth) * Scale) && x < Wide - (Padding * Scale) && y >= Padding * Scale && y < (Padding + EntryHeight) * Scale;

	public override void OnCursorMoved(float x, float y) {
		int row = RowAt(y);
		bool remove = row >= 0 && x >= Wide - ((Padding + RemoveSize) * Scale);
		bool save = InSave(x, y);
		Cursor = row >= 0 || save ? CursorCode.Hand : CursorCode.Arrow;

		if (row == _selected && remove == _hoverRemove && save == _hoverSave) return;

		_selected = row;
		_hoverRemove = remove;
		_hoverSave = save;
		Repaint();
	}

	public override void OnCursorExited() {
		_selected = -1;
		_hoverRemove = false;
		_hoverSave = false;
		Repaint();
	}

	public override bool OnMousePressed(MouseButton button, float x, float y) {
		if (button != MouseButton.Left) return true;

		if (InSave(x, y)) {
			_selected = -1;
			Save();
			return true;
		}

		int row = RowAt(y);

		if (row < 0) return true;

		if (x >= Wide - ((Padding + RemoveSize) * Scale)) Remove(row);
		else Choose(row);

		return true;
	}

	public override bool OnMouseWheeled(int delta, float x, float y) {
		_first = Math.Clamp(_first - Math.Sign(delta), 0, Math.Max(0, _items.Count - MaximumRows));
		_selected = RowAt(y);
		Repaint();
		return true;
	}

	public override bool OnKeyCodePressed(uint key, KeyModifiers modifiers) {
		switch (key) {
			case VirtualKey.Escape:
				Close();
				return true;

			case VirtualKey.Down when _items.Count > 0:
				Move(Math.Min(_items.Count - 1, _selected + 1));
				return true;

			case VirtualKey.Up when _items.Count > 0:
				Move(Math.Max(CanSave ? -1 : 0, _selected - 1));
				return true;

			case VirtualKey.Return when _selected >= 0:
				Choose(_selected);
				return true;
		}

		return false;
	}

	private void Move(int index) {
		_selected = index;
		_hoverRemove = false;

		if (index >= 0) _first = Math.Clamp(_first, Math.Max(0, index - MaximumRows + 1), index);

		Repaint();
	}

	public override void PaintBackground(IPainter painter) {
		float scale = Scale;
		float radius = Metrics.RadiusLarge * scale;

		for (int step = ShadowSteps; step >= 1; step--) {
			float spread = ShadowBlur * scale * step / ShadowSteps;
			painter.FillRoundedRectangle(ScreenX - spread, ScreenY - spread, Wide + (spread * 2f), Tall + (spread * 2f), radius + spread, Theme.HoverShadow.Transparency(1f / ShadowSteps));
		}

		painter.FillRoundedRectangle(ScreenX, ScreenY, Wide, Tall, radius, Theme.EditorWidgetBackground);
		painter.StrokeRoundedRectangle(ScreenX, ScreenY, Wide, Tall, radius, scale, Theme.WidgetBorder);
	}

	public override void Paint(IPainter painter) {
		float scale = Scale;
		ITextFont font = painter.GetUi();

		if (CanSave) {
			float width = SaveWidth * scale;
			float left = ScreenX + Wide - (Padding * scale) - width;
			float top = ScreenY + (Padding * scale);
			string label = _existing >= 0 ? "Rename" : "Save";
			painter.FillRoundedRectangle(left, top, width, EntryHeight * scale, Metrics.RadiusSmall * scale, _hoverSave ? Theme.ButtonHoverBackground : Theme.ButtonBackground);
			painter.DrawText(font, label, left + ((width - font.Measure(label)) / 2f), top + (((EntryHeight * scale) - font.GetLineHeight()) / 2f) + font.GetBaseline(), Theme.ButtonForeground);
		}

		if (_items.Count == 0) {
			string message = CanSave ? "Saved searches show up here, in every project." : "Nothing saved yet. Type a search first.";
			painter.DrawText(painter.GetUi(12f), message, ScreenX + (Padding * scale), ScreenY + ListTop + (((MessageHeight * scale) - font.GetLineHeight()) / 2f) + font.GetBaseline(), Theme.DescriptionForeground);
			return;
		}

		for (int i = 0; i < VisibleRows; i++) PaintRow(painter, font, i + _first, ScreenY + ListTop + (i * RowHeight * scale), scale);
	}

	private void PaintRow(IPainter painter, ITextFont font, int index, float top, float scale) {
		SavedSearch item = _items[index];
		bool selected = index == _selected;
		float height = RowHeight * scale;
		float centre = top + (height / 2f);
		float inset = 4f * scale;
		float left = ScreenX + (Padding * scale);
		float right = ScreenX + Wide - (Padding * scale);
		float icon = Metrics.IconSize * scale;

		if (selected) painter.FillRoundedRectangle(ScreenX + inset, top, Wide - (inset * 2f), height, Metrics.RadiusSmall * scale, Theme.ListHoverBackground);

		if (selected) {
			float size = RemoveSize * scale;

			if (_hoverRemove) painter.FillRoundedRectangle(right - size, centre - (size / 2f), size, size, Metrics.RadiusSmall * scale, Theme.ToolbarHoverBackground);

			painter.DrawIcon(Codicon.Close, right - (size / 2f), centre, icon, Theme.Foreground);
			right -= size;
		}
		else {
			foreach ((bool on, Codicon glyph) in ((bool, Codicon)[])[(item.Regex, Codicon.Regex), (item.WholeWord, Codicon.WholeWord), (item.MatchCase, Codicon.CaseSensitive)]) {
				if (!on) continue;

				painter.DrawIcon(glyph, right - (icon / 2f), centre, icon, Theme.DescriptionForeground);
				right -= icon + inset;
			}
		}

		painter.PushClip(left, top, Math.Max(0f, right - left - inset), height);

		ITextFont small = painter.GetUi(12f);
		bool named = item.Name != item.Pattern;
		string detail = Detail(item, named);
		float text = font.GetLineHeight() + (detail.Length > 0 ? small.GetLineHeight() : 0f);
		float baseline = centre - (text / 2f) + font.GetBaseline();
		painter.DrawText(font, item.Name, left, baseline, index == _existing ? Theme.TextLinkForeground : Theme.Foreground);

		if (detail.Length > 0) painter.DrawText(small, detail, left, centre - (text / 2f) + font.GetLineHeight() + small.GetBaseline(), Theme.DescriptionForeground);

		painter.PopClip();
	}

	private static string Detail(SavedSearch item, bool named) {
		string files = item.Include.Length > 0 ? "in " + item.Include : string.Empty;

		if (item.Exclude.Length > 0) files += (files.Length > 0 ? ", " : string.Empty) + "not " + item.Exclude;

		return !named ? files : files.Length > 0 ? item.Pattern + "   " + files : item.Pattern;
	}
}
