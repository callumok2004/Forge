using Forge.Common.Commands;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Common.Workspace;
using Forge.Core;
using Forge.Core.Native;
using Forge.Theming;
using Forge.UI.Controls;
using Forge.Workspace;

namespace Forge.Workbench;

public sealed class BreadcrumbPicker : Panel
{
	private const float RowHeight = 22f;
	private const float MaximumHeight = 300f;
	private const float MinimumWidth = 240f;
	private const float ArrowSize = 8f;
	private const float PaddingTop = 2f;
	private const float Radius = 3f;
	private const float Indent = 8f;
	private const float ShadowBlur = 10f;
	private const int ShadowSteps = 5;
	private const long TypingTimeout = 800;

	private readonly record struct Row(FileNode? File, int Symbol, int Depth, bool HasChildren);

	private readonly ListPanel _list;
	private readonly List<Row> _rows = [];
	private readonly HashSet<int> _expanded = [];

	private List<FileNode> _files = [];
	private IReadOnlyList<DocumentSymbol> _symbols = [];
	private bool _showsSymbols;
	private float _arrow;
	private string _typed = string.Empty;
	private long _typedAt;

	public BreadcrumbPicker() {
		Name = "BreadcrumbPicker";
		KeyboardInputEnabled = true;
		AddChild(_list = new ListPanel { Dock = DockType.None, RowHeight = RowHeight, RowPainter = PaintRow, Activated = Activate });
	}

	public Action<string>? FileChosen { get; set; }

	public Action<DocumentSymbol>? SymbolChosen { get; set; }

	public Action<DocumentSymbol>? SymbolPreviewed { get; set; }

	public Action<bool>? Closed { get; set; }

	public Action<int>? Moved { get; set; }

	public void ShowFiles(string path, in PixelRect anchor, float pointerX) {
		string directory = Path.GetDirectoryName(path) ?? path;
		_showsSymbols = false;
		_files = FileTree.ReadChildren(directory);
		Rebuild();
		Open(_rows.FindIndex(row => string.Equals(row.File!.FullPath, path, StringComparison.OrdinalIgnoreCase)), anchor, pointerX);
	}

	public void ShowSymbols(IReadOnlyList<DocumentSymbol> symbols, int current, in PixelRect anchor, float pointerX) {
		_showsSymbols = true;
		_symbols = symbols;
		_expanded.Clear();

		int depth = current >= 0 ? symbols[current].Depth : 0;

		for (int i = current - 1; i >= 0 && depth > 0; i--) {
			if (symbols[i].Depth >= depth) continue;

			depth = symbols[i].Depth;
			_expanded.Add(i);
		}

		Rebuild();
		Open(_rows.FindIndex(row => row.Symbol == current), anchor, pointerX);
	}

	private void Open(int focused, in PixelRect anchor, float pointerX) {
		if (Ui is not { } ui || _rows.Count == 0) return;

		float scale = Scale;
		float inner = ui.GetViewportWidth() - (8f * scale);
		float width = MathF.Min(inner, MathF.Max(MinimumWidth * scale, inner / 4.17f));
		float arrow = ArrowSize * scale;
		float top = anchor.Bottom;
		float height = MathF.Min(ui.GetViewportHeight() * 0.7f, MaximumHeight * scale);

		if (top + arrow + height >= ui.GetViewportHeight()) height = MathF.Max(RowHeight * 3f * scale, ui.GetViewportHeight() - top - arrow - (30f * scale));

		float left = MathF.Min(anchor.Left, inner - width);
		_arrow = Math.Clamp(pointerX - left, 0f, width - (arrow * 2f));
		_maximum = height;
		SetBounds(left, top, width, height);
		Fit();
		MakePopup();
		RequestFocus();

		if (focused < 0) return;

		_list.Select(focused, reveal: false);
		_list.RevealCentered(focused);
	}

	private float _maximum;

	private void Fit() {
		float scale = Scale;
		float border = MathF.Max(1f, scale);
		float arrow = ArrowSize * scale;
		float content = (_rows.Count * RowHeight * scale) + (PaddingTop * scale) + (border * 2f);

		Damage();
		SetSize(Wide, arrow + MathF.Min(_maximum, content));
		_list.SetBounds(border, arrow + border + (PaddingTop * scale), Wide - (border * 2f), Tall - arrow - (border * 2f) - (PaddingTop * scale));
		_list.SetCount(_rows.Count);
		Damage();
	}

	private void Damage() {
		float bleed = (ShadowBlur + 2f) * Scale;
		Ui?.Repaint(PixelRect.Around(X - bleed, Y - bleed, Wide + (bleed * 2f), Tall + (bleed * 2f)));
	}

	private void Close(bool picked) {
		if (!IsPopup) return;

		Damage();
		ClosePopup();
		Closed?.Invoke(picked);
	}

	public override void OnPopupDismissed() => Close(false);

	private void Rebuild() {
		_rows.Clear();

		if (!_showsSymbols) {
			Append(_files);
			return;
		}

		int hidden = int.MaxValue;

		for (int i = 0; i < _symbols.Count; i++) {
			int depth = _symbols[i].Depth;

			if (depth > hidden) continue;

			bool children = i + 1 < _symbols.Count && _symbols[i + 1].Depth > depth;
			hidden = children && !_expanded.Contains(i) ? depth : int.MaxValue;
			_rows.Add(new Row(null, i, depth, children));
		}
	}

	private void Append(List<FileNode> nodes) {
		foreach (FileNode node in nodes) {
			_rows.Add(new Row(node, -1, node.Depth, node.IsDirectory));

			if (node is { IsExpanded: true, Children: { } children }) Append(children);
		}
	}

	private bool IsExpanded(in Row row) => row.File?.IsExpanded ?? _expanded.Contains(row.Symbol);

	private void Toggle(int index) {
		Row row = _rows[index];

		if (row.File is { } file) {
			if (!file.IsExpanded && file.Children is null) FileTree.LoadChildren(file);

			file.IsExpanded = !file.IsExpanded;
		}
		else if (!_expanded.Remove(row.Symbol)) _expanded.Add(row.Symbol);

		Rebuild();
		Fit();
		_list.Select(index, reveal: false);
	}

	private void Activate(int index) {
		if ((uint)index >= (uint)_rows.Count) return;

		Row row = _rows[index];
		float twistie = (Metrics.Space8 + (row.Depth * Indent) + Metrics.IconSize) * Scale;

		if (row.HasChildren && (row.File is not null || (_list.IsPointerPress && _list.PressX < twistie))) {
			Toggle(index);
			return;
		}

		Close(true);

		if (row.File is { } file) FileChosen?.Invoke(file.FullPath);
		else SymbolChosen?.Invoke(_symbols[row.Symbol]);
	}

	public override bool OnKeyCodePressed(uint key, KeyModifiers modifiers) {
		int selected = _list.Selected;

		switch (key) {
			case VirtualKey.Escape:
				Close(false);
				return true;

			case VirtualKey.Left or VirtualKey.Right when (modifiers & KeyModifiers.Control) != 0:
				Moved?.Invoke(key == VirtualKey.Left ? -1 : 1);
				return true;

			case VirtualKey.Right when (uint)selected < (uint)_rows.Count:
				if (!_rows[selected].HasChildren) return true;

				if (!IsExpanded(_rows[selected])) Toggle(selected);
				else _list.Select(selected + 1);

				Preview();
				return true;

			case VirtualKey.Left when (uint)selected < (uint)_rows.Count:
				if (_rows[selected].HasChildren && IsExpanded(_rows[selected])) Toggle(selected);
				else if (_rows.FindLastIndex(selected, row => row.Depth < _rows[selected].Depth) is >= 0 and int parent) _list.Select(parent);

				Preview();
				return true;
		}

		_list.ClearPress();

		if (!_list.Navigate(key)) return false;

		Preview();
		return true;
	}

	public override bool OnKeyTyped(char character) {
		if (char.IsControl(character)) return false;

		long now = Environment.TickCount64;
		_typed = now - _typedAt > TypingTimeout ? character.ToString() : _typed + character;
		_typedAt = now;

		int start = Math.Max(0, _list.Selected) + (_typed.Length == 1 ? 1 : 0);

		for (int i = 0; i < _rows.Count; i++) {
			int candidate = (start + i) % _rows.Count;

			if (!NameOf(_rows[candidate]).StartsWith(_typed, StringComparison.OrdinalIgnoreCase)) continue;

			_list.Select(candidate);
			Preview();
			break;
		}

		return true;
	}

	private void Preview() {
		if (IsPopup && _showsSymbols && (uint)_list.Selected < (uint)_rows.Count) SymbolPreviewed?.Invoke(_symbols[_rows[_list.Selected].Symbol]);
	}

	private string NameOf(in Row row) => row.File?.Name ?? _symbols[row.Symbol].Name;

	public override void PaintBackground(IPainter painter) {
		float scale = Scale;
		float border = MathF.Max(1f, scale);
		float arrow = ArrowSize * scale;
		float top = ScreenY + arrow;
		float height = Tall - arrow;

		for (int step = ShadowSteps; step >= 1; step--) {
			float spread = ShadowBlur * scale * step / ShadowSteps;
			painter.FillRoundedRectangle(ScreenX - spread, top - spread, Wide + (spread * 2f), height + (spread * 2f), (Radius * scale) + spread, Theme.HoverShadow.Transparency(1f / ShadowSteps));
		}

		painter.FillTriangle(ScreenX + _arrow, top + border, ScreenX + _arrow + arrow, ScreenY, ScreenX + _arrow + (arrow * 2f), top + border, Theme.BreadcrumbPickerBackground);
		painter.FillRoundedRectangle(ScreenX, top, Wide, height, Radius * scale, Theme.BreadcrumbPickerBackground);
		painter.StrokeRoundedRectangle(ScreenX, top, Wide, height, Radius * scale, border, Theme.WidgetBorder);
	}

	private void PaintRow(IPainter painter, int index, float left, float top, float width, float height, bool selected) {
		Row row = _rows[index];
		ITextFont font = painter.GetUi();
		float scale = Scale;
		float size = Metrics.IconSize * scale;
		float x = left + ((Metrics.Space8 + (row.Depth * Indent)) * scale);
		float centre = top + (height / 2f);
		float icon = x + size + (size / 2f);

		if (row.HasChildren) painter.DrawIcon(IsExpanded(row) ? Codicon.ChevronDown : Codicon.ChevronRight, x + (size / 2f), centre, size, Theme.SectionHeaderForeground);

		if (row.File is not { } file) {
			SymbolKind kind = _symbols[row.Symbol].Kind;
			painter.DrawIcon(SymbolIcons.Icon(kind), icon, centre, size, SymbolIcons.Foreground(kind));
		}
		else if (file.IsDirectory) {
			if (!painter.DrawFolderIcon(file.Name, file.IsExpanded, icon, centre, size)) painter.DrawIcon(file.IsExpanded ? Codicon.FolderOpened : Codicon.Folder, icon, centre, size, Theme.Foreground);
		}
		else if (!painter.DrawFileIcon(file.Name, icon, centre, size)) painter.DrawIcon(Codicon.File, icon, centre, size, Theme.Foreground);

		painter.PushClip(left, top, width - (Metrics.Space8 * scale), height);
		painter.DrawText(font, NameOf(row), x + (size * 2f) + (Metrics.Space4 * scale), top + ((height - font.GetLineHeight()) / 2f) + font.GetBaseline(), selected ? Theme.ListActiveSelectionForeground : Theme.Foreground);
		painter.PopClip();
	}
}
