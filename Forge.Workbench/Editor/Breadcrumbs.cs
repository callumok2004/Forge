using Forge.Common.Commands;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core;
using Forge.Theming;

namespace Forge.Workbench;

public sealed class Breadcrumbs : Panel
{
	private const float LeadingSpace = 16f;
	private const float TrailingSpace = 8f;
	private const float FileIconGap = 6f;
	private const float SymbolIconGap = 3f;
	private const float MaximumItemWidth = 0.8f;
	private const long ReopenGuard = 50;
	private const int More = -1;
	private const int NotSymbol = -2;

	private record struct Item(string Text, string Path, int Symbol, bool IsFile, float Left, float Width);

	private readonly List<Item> _items = [];
	private readonly List<int> _chain = [];
	private readonly List<int> _nextChain = [];

	private BreadcrumbPicker? _picker;
	private IReadOnlyList<DocumentSymbol> _symbols = [];
	private string? _root;
	private string? _path;
	private (bool Icons, string Files, string Symbols) _options;
	private (float Scale, float Width) _measured;
	private float _total;
	private float _scroll;
	private bool _dirty = true;
	private int _hovered = -1;
	private int _pressed = -1;
	private int _open = -1;
	private int _closed = -1;
	private long _closedAt;

	public Breadcrumbs() {
		Name = "Breadcrumbs";
		Dock = DockType.Top;
	}

	public Action<string>? FileChosen { get; set; }

	public Action<DocumentSymbol>? SymbolChosen { get; set; }

	public Action<DocumentSymbol>? SymbolPreviewed { get; set; }

	public Action? PickerOpened { get; set; }

	public Action<bool>? PickerClosed { get; set; }

	public static float Height(float scale) => Settings.Current.BreadcrumbsEnabled ? Metrics.BreadcrumbHeight * scale : 0f;

	public void SetPath(string? rootPath, string? fullPath) {
		if (_root == rootPath && _path == fullPath) return;

		_root = rootPath;
		_path = fullPath;
		_symbols = [];
		_chain.Clear();
		Rebuild();
	}

	public void SetSymbols(IReadOnlyList<DocumentSymbol> symbols, int line, int column) {
		(bool, string, string) options = (Settings.Current.BreadcrumbsIcons, Settings.Current.BreadcrumbsFilePath, Settings.Current.BreadcrumbsSymbolPath);

		_nextChain.Clear();
		Enclosing(symbols, line, column, _nextChain);

		if (ReferenceEquals(symbols, _symbols) && options == _options && _nextChain.SequenceEqual(_chain)) return;

		_symbols = symbols;
		_options = options;
		_chain.Clear();
		_chain.AddRange(_nextChain);
		Rebuild();
	}

	public static void Enclosing(IReadOnlyList<DocumentSymbol> symbols, int line, int column, List<int> chain) {
		int depth = 0;

		for (int i = 0; i < symbols.Count; i++) {
			DocumentSymbol symbol = symbols[i];

			if (symbol.Depth < depth) return;
			if (symbol.Depth > depth || !symbol.Contains(line, column)) continue;

			chain.Add(i);
			depth++;
		}
	}

	private void Rebuild() {
		_items.Clear();
		_dirty = true;
		_hovered = -1;
		Repaint();

		if (string.IsNullOrEmpty(_path)) return;

		string files = Settings.Current.BreadcrumbsFilePath;

		if (files != "off") {
			AddPath(_path);

			if (files == "last") _items.RemoveRange(0, _items.Count - 1);
		}

		string shown = Settings.Current.BreadcrumbsSymbolPath;

		if (shown == "off" || _symbols.Count == 0) return;

		if (_chain.Count == 0) _items.Add(new Item("…", string.Empty, More, false, 0f, 0f));

		for (int i = shown == "last" ? Math.Max(0, _chain.Count - 1) : 0; i < _chain.Count; i++) _items.Add(new Item(_symbols[_chain[i]].Name, string.Empty, _chain[i], false, 0f, 0f));
	}

	private void AddPath(string path) {
		string? current = path;
		string? root = _root is null ? null : Path.TrimEndingDirectorySeparator(_root);

		while (current is { Length: > 0 } && !string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) {
			ReadOnlySpan<char> name = Path.GetFileName(current.AsSpan());
			_items.Insert(0, new Item(name.IsEmpty ? current.TrimEnd('\\', '/') : new string(name), current, NotSymbol, ReferenceEquals(current, path), 0f, 0f));
			current = Path.GetDirectoryName(current);
		}
	}

	private void Measure() {
		if (Ui is null || (!_dirty && _measured == (Scale, Wide))) return;

		_dirty = false;
		_measured = (Scale, Wide);

		ITextFont font = Ui.GetFonts().GetUi();
		float scale = Scale;
		float chevron = Metrics.IconSize * scale;
		float x = LeadingSpace * scale;

		for (int i = 0; i < _items.Count; i++) {
			Item item = _items[i];
			float width = MathF.Min(IconSpace(item) + font.Measure(item.Text), Wide * MaximumItemWidth);

			_items[i] = item with { Left = x, Width = width };
			x += width + (i < _items.Count - 1 ? chevron : TrailingSpace * scale);
		}

		_total = x;
		_scroll = MathF.Max(0f, _total - Wide);
	}

	private float IconSpace(in Item item) {
		if (item.IsFile) return (Metrics.IconSize + FileIconGap) * Scale;

		return item.Symbol >= 0 && Settings.Current.BreadcrumbsIcons ? (Metrics.IconSize + SymbolIconGap) * Scale : 0f;
	}

	private int ItemAt(float x) {
		Measure();
		x += _scroll;

		for (int i = 0; i < _items.Count; i++)
			if (x >= _items[i].Left && x < _items[i].Left + _items[i].Width + (Metrics.IconSize * Scale)) return i;

		return -1;
	}

	public void OpenLast() => Open(_items.Count - 1, null);

	private void Open(int index, float? pointerX) {
		if ((uint)index >= (uint)_items.Count) return;

		Measure();

		if (_picker is null) {
			_picker = new BreadcrumbPicker {
				FileChosen = path => FileChosen?.Invoke(path),
				SymbolChosen = symbol => SymbolChosen?.Invoke(symbol),
				SymbolPreviewed = symbol => SymbolPreviewed?.Invoke(symbol),
			};

			_picker.Closed = picked => {
				_closed = _open;
				_closedAt = Environment.TickCount64;
				_open = -1;
				Repaint();
				PickerClosed?.Invoke(picked);
			};

			_picker.Moved = delta => {
				int next = _open + delta;

				if ((uint)next >= (uint)_items.Count) return;

				_picker.OnPopupDismissed();
				Open(next, null);
			};
		}

		Item item = _items[index];
		float left = ScreenX + item.Left - _scroll;
		PixelRect anchor = PixelRect.Around(left, ScreenY, item.Width, Tall);
		float pointer = pointerX ?? left + (item.Width * 0.3f);

		_open = index;
		PickerOpened?.Invoke();



		if (item.Symbol == NotSymbol) _picker.ShowFiles(item.Path, anchor, pointer);
		else _picker.ShowSymbols(_symbols, item.Symbol, anchor, pointer);

		if (!_picker.IsPopup) _open = -1;

		Repaint();
	}

	public override void OnCursorMoved(float x, float y) => Hover(ItemAt(x));

	public override void OnCursorExited() => Hover(-1);

	private void Hover(int index) {
		if (index == _hovered) return;

		_hovered = index;
		Cursor = index >= 0 ? CursorCode.Hand : CursorCode.Arrow;
		Repaint();
	}

	public override bool OnMousePressed(MouseButton button, float x, float y) {
		if (button != MouseButton.Left) return false;

		int index = ItemAt(x);
		_pressed = index == _closed && Environment.TickCount64 - _closedAt < ReopenGuard ? -1 : index;
		return true;
	}

	public override bool OnMouseReleased(MouseButton button, float x, float y) {
		int pressed = _pressed;
		_pressed = -1;

		if (button != MouseButton.Left || pressed < 0 || y < 0f || y >= Tall || ItemAt(x) != pressed) return false;

		Open(pressed, ScreenX + x);
		return true;
	}

	public override bool OnMouseWheeled(int delta, float x, float y) {
		Measure();
		float scroll = Math.Clamp(_scroll - (delta * 0.5f * Scale), 0f, MathF.Max(0f, _total - Wide));

		if (scroll == _scroll) return true;

		_scroll = scroll;
		Hover(ItemAt(x));
		Repaint();
		return true;
	}

	public override void Paint(IPainter painter) {
		Measure();

		ITextFont font = painter.GetUi();
		float scale = Scale;
		float size = Metrics.IconSize * scale;
		float centre = ScreenY + (Tall / 2f);
		float baseline = ScreenY + ((Tall - font.GetLineHeight()) / 2f) + font.GetBaseline();

		painter.PushClip(ScreenX, ScreenY, Wide, Tall);

		for (int i = 0; i < _items.Count; i++) {
			Item item = _items[i];
			float left = ScreenX + item.Left - _scroll;

			if (left + item.Width + size < ScreenX || left > ScreenX + Wide) continue;

			Color color = i == _open ? Theme.BreadcrumbSelectionForeground : i == _hovered ? Theme.BreadcrumbActiveForeground : Theme.BreadcrumbForeground;
			float space = IconSpace(item);

			if (item.IsFile) {
				if (!painter.DrawFileIcon(item.Text, left + (size / 2f), centre, size)) painter.DrawIcon(Codicon.File, left + (size / 2f), centre, size, color);
			}
			else if (space > 0f) {
				SymbolKind kind = _symbols[item.Symbol].Kind;
				painter.DrawIcon(SymbolIcons.Icon(kind), left + (size / 2f), centre, size, SymbolIcons.Foreground(kind));
			}

			painter.PushClip(left, ScreenY, item.Width, Tall);
			painter.DrawText(font, item.Text, left + space, baseline, color);
			painter.PopClip();

			if (i == _open) painter.FillRectangle(left + space, baseline + (2f * scale), item.Width - space, MathF.Max(1f, scale), color);
			if (i < _items.Count - 1) painter.DrawIcon(Codicon.ChevronRight, left + item.Width + (size / 2f), centre, size, Theme.BreadcrumbForeground);
		}

		painter.PopClip();
	}
}
