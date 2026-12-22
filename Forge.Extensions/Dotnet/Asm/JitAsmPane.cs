using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core.Native;
using Forge.Extensions.DotnetProfiler.Views;
using Forge.Syntax.TextMate;
using Forge.Theming;
using Forge.UI.Controls;

namespace Forge.Extensions.Dotnet.Asm;

public sealed class JitAsmPane : EditorPane
{
	private const float HeaderHeight = 31f;
	private const float RowSize = 20f;
	private const float Inset = 14f;
	private const float OffsetColumn = 52f;
	private const float NameColumn = 84f;
	private const float Gap = 8f;
	private const float AsmShare = 0.6f;
	private const float AsmMinimum = 340f;
	private const float AsmMaximum = 520f;
	private const int ExplainedTab = 0;
	private const int LoweredTab = 2;

	private static readonly Color MnemonicColor = Grammars.ColorFor(["variable.parameter"]);
	private static readonly Color JumpColor = Grammars.ColorFor(["keyword.control"]);
	private static readonly Color CallColor = Grammars.ColorFor(["entity.name.function"]);
	private static readonly Color NumberColor = Grammars.ColorFor(["constant.numeric"]);

	private readonly Header _header;
	private readonly TabBar _tabs;
	private readonly ActionButton _copy;
	private readonly ActionButton _refresh;
	private readonly ListPanel _list;
	private readonly Action<int> _navigate;
	private readonly Action _closed;
	private readonly List<AsmRow> _rows = [];
	private readonly Dictionary<string, (int Start, int Length, Color Color)[]> _colors = [];

	private IReadOnlyList<AsmMethod> _methods = [];
	private Func<int, string> _source = static _ => string.Empty;
	private string _path = string.Empty;
	private string _status = string.Empty;
	private bool _failed;
	private bool _inlining;
	private string[]? _lowered;

	public JitAsmPane(Action<int> navigate, Action<bool> select, Action refresh, Action closed) {
		_navigate = navigate;
		_closed = closed;
		Name = "JitAsm";
		_header = new Header(this) { Name = "JitAsmHeader", Dock = DockType.Top };
		_tabs = new TabBar(["Explained", "Assembly", "Lowered C#"]) { Dock = DockType.Left, Changed = index => SelectTab(index, select) };
		_copy = new ActionButton { Name = "Copy", Icon = Codicon.Copy, Dock = DockType.Right, Action = Copy };
		_refresh = new ActionButton { Name = "Refresh", Icon = Codicon.Refresh, Dock = DockType.Right, Action = refresh };
		_header.AddChild(_tabs);
		_header.AddChild(_refresh);
		_header.AddChild(_copy);
		_list = new ListPanel { Name = "JitAsmRows", Dock = DockType.Fill, RowHeight = RowSize, RowPainter = PaintRow, Activated = Activate };
		AddChild(_header);
		AddChild(_list);
	}

	public override string Title => "Compiled Output";

	public bool ShowLowered {
		get => _tabs.Selected == LoweredTab;
		set {
			if (value != ShowLowered) _tabs.Selected = value ? LoweredTab : ExplainedTab;
		}
	}

	private void SelectTab(int index, Action<bool> select) {
		bool lowered = index == LoweredTab;

		if (lowered || _methods.Count == 0) {
			select(lowered);
			return;
		}

		Rebuild();
		_list.ClearSelection();
	}

	public override Codicon Icon => Codicon.FileBinary;

	public override void OnClosed() => _closed();

	public void SetBusy(string path) {
		_path = path;
		_status = "Building Release…";
		_failed = false;
		_header.Repaint();
	}

	public void SetResult(AsmResult result, Func<int, string> source) {
		_failed = result.Error is not null;
		_status = result.Error ?? string.Empty;

		if (!_failed) {
			_methods = result.Methods;
			_lowered = result.Lowered;
			_source = source;
			_colors.Clear();
			Rebuild();
			_list.ClearSelection();
		}

		_header.Repaint();
	}

	private void Rebuild() {
		_rows.Clear();

		foreach (string line in _lowered ?? []) _rows.Add(new AsmRow(AsmRowKind.Code, line.Replace("\t", "    ")));

		foreach (AsmMethod method in _methods) {
			List<AsmRow> rows = AsmListing.Build(method, _source, _inlining);
			_rows.AddRange(_tabs.Selected == ExplainedTab ? AsmExplainer.Simplify(rows) : rows);
		}

		_list.SetCount(_rows.Count);
	}

	public override void PerformLayout() {
		float scale = Scale;
		_header.SetSize(Wide, HeaderHeight * scale);
		_tabs.SetSize(_tabs.PreferredWidth, HeaderHeight * scale);

		foreach (ActionButton button in (ReadOnlySpan<ActionButton>)[_copy, _refresh]) {
			button.SetSize(22f * scale, 22f * scale);
			button.DockMargin = new Thickness(0f, 4f * scale, 6f * scale, 5f * scale);
		}

		base.PerformLayout();
	}

	private void Copy() => Clipboard.SetText(string.Join('\n', _rows.Select(static row => row.Kind switch {
		AsmRowKind.Code => row.Text,
		AsmRowKind.Method => $"; {row.Text}  {row.Detail}",
		AsmRowKind.Source => $"; {row.Line}: {row.Text}",
		AsmRowKind.Label => row.Text + ":",
		AsmRowKind.Instruction => row.Hint.Length > 0 ? $"    {row.Text,-10} {row.Detail,-40} ; {row.Hint}" : $"    {row.Text,-10} {row.Detail}".TrimEnd(),
		_ => $"; {row.Text} {row.Detail}".TrimEnd(),
	})));

	private void Activate(int index) {
		if ((uint)index >= (uint)_rows.Count) return;

		AsmRow row = _rows[index];

		if (row.Kind == AsmRowKind.Inlining) {
			_inlining = !_inlining;
			Rebuild();
			return;
		}

		if (row.Kind == AsmRowKind.Verdict) {
			int found = row.Good ? -1 : _rows.FindIndex(index, candidate => candidate.Kind == AsmRowKind.Instruction && candidate.Cost == row.Cost && candidate.Loop == row.Loop);

			if (found >= 0) _list.Select(found);

			return;
		}

		if (row.Kind == AsmRowKind.Instruction && row.Text[0] == 'j' && row.Detail.StartsWith('L')) {
			int start = index;

			while (start > 0 && _rows[start].Kind != AsmRowKind.Method) start--;

			int target = _rows.FindIndex(start, candidate => candidate.Kind == AsmRowKind.Label && candidate.Text == row.Detail);

			if (target >= 0) _list.Select(target);

			return;
		}

		if (row.Line > 0) _navigate(row.Line);
	}

	private void PaintRow(IPainter painter, int index, float left, float top, float width, float height, bool selected) {
		AsmRow row = _rows[index];
		float scale = Scale;
		float iconSize = Metrics.IconSize * scale;
		float centreY = top + (height / 2f);
		ITextFont ui = painter.GetUi();
		ITextFont code = painter.GetCode();
		float uiBaseline = top + ((height - ui.GetLineHeight()) / 2f) + ui.GetBaseline();
		float baseline = top + ((height - code.GetLineHeight()) / 2f) + code.GetBaseline();
		float x = left + (Inset * scale);

		switch (row.Kind) {
			case AsmRowKind.Method:
				ITextFont strong = painter.GetUi(Metrics.FontSizeBody, strong: true);
				painter.DrawIcon(Codicon.SymbolMethod, x + (iconSize / 2f), centreY, iconSize, Theme.SymbolIconMethodForeground);
				x += iconSize + (Gap * scale);
				painter.DrawText(strong, row.Text, x, uiBaseline, Theme.Foreground);
				painter.DrawText(ui, row.Detail, x + strong.Measure(row.Text) + (Inset * scale), uiBaseline, Theme.DescriptionForeground);
				break;

			case AsmRowKind.Verdict:
				Color tone = ToneOf(row);
				painter.DrawIcon(row.Good ? Codicon.Check : Codicon.Warning, x + (iconSize / 2f), centreY, iconSize, tone);
				x += iconSize + (Gap * scale);
				painter.DrawText(ui, row.Text, x, uiBaseline, row.Good ? Theme.Foreground : tone);
				painter.DrawText(ui, row.Detail, x + ui.Measure(row.Text) + (Gap * scale), uiBaseline, Theme.DescriptionForeground);
				break;

			case AsmRowKind.Inlining:
				painter.DrawIcon(row.Good ? Codicon.ChevronDown : Codicon.ChevronRight, x + (iconSize / 2f), centreY, iconSize, Theme.DescriptionForeground);
				painter.DrawText(ui, row.Text, x + iconSize + (Gap * scale), uiBaseline, Theme.DescriptionForeground);
				break;

			case AsmRowKind.Inline:
				x += iconSize + (Gap * scale);
				painter.DrawIcon(row.Good ? Codicon.Check : Codicon.Close, x + (iconSize / 2f), centreY, iconSize, row.Good ? Theme.GitAddedForeground : Theme.DescriptionForeground);
				x += iconSize + (Gap * scale);
				painter.DrawText(ui, row.Text, x, uiBaseline, Theme.Foreground);
				painter.DrawText(ui, row.Detail, x + ui.Measure(row.Text) + (Inset * scale), uiBaseline, Theme.DescriptionForeground);
				break;

			case AsmRowKind.Note:
				painter.DrawText(ui, row.Text, x + iconSize + (Gap * scale), uiBaseline, Theme.DescriptionForeground);
				break;

			case AsmRowKind.Code:
				DrawSource(painter, code, row.Text, x, baseline);
				break;

			case AsmRowKind.Source:
				if (!selected) painter.FillRectangle(left, top, width, height, Theme.EditorForeground.WithAlpha(0.05f));

				DrawNumber(painter, code, row.Line, x, baseline);
				DrawSource(painter, code, row.Text, x + (OffsetColumn * scale), baseline);
				break;

			case AsmRowKind.Label:
				painter.DrawText(code, row.Text, x + (OffsetColumn * scale), baseline, JumpColor);
				painter.DrawText(code, ":", x + (OffsetColumn * scale) + code.Measure(row.Text), baseline, Theme.DescriptionForeground);
				break;

			case AsmRowKind.Instruction:
				if (_tabs.Selected == ExplainedTab) {
					PaintExplained(painter, ui, code, row, left, top, width, height, uiBaseline, baseline);
					break;
				}

				DrawOffset(painter, code, row.Offset, x, baseline);
				x += (OffsetColumn + Inset) * scale;
				bool call = row.Text == "call" || row.Detail.Contains(':');
				bool jump = row.Text[0] == 'j' || row.Text == "ret";
				painter.DrawText(code, row.Text, x, baseline, jump ? JumpColor : call ? CallColor : MnemonicColor);
				DrawOperands(painter, code, row.Detail, x + Math.Max(NameColumn * scale, code.Measure(row.Text) + (Gap * scale)), baseline, call ? CallColor : jump ? JumpColor : null);
				break;
		}
	}

	private void PaintExplained(IPainter painter, ITextFont ui, ITextFont code, in AsmRow row, float left, float top, float width, float height, float uiBaseline, float baseline) {
		float scale = Scale;
		float start = left + ((Inset + OffsetColumn) * scale);
		float split = left + Math.Clamp(width * AsmShare, AsmMinimum * scale, AsmMaximum * scale);
		float hint = start + ui.Measure(row.Hint);

		if (row.Cost != AsmCost.None) painter.DrawIcon(Codicon.Warning, start - (Inset * scale), top + (height / 2f), 14f * scale, ToneOf(row));

		painter.DrawText(ui, row.Hint, start, uiBaseline, row.Cost == AsmCost.None ? Theme.EditorForeground : ToneOf(row));

		float x = row.Hint.Length == 0 ? start : Math.Max(split, hint + (Inset * scale));
		Color faint = Theme.DescriptionForeground.WithAlpha(0.6f);
		painter.DrawText(code, row.Text, x, baseline, faint);
		painter.DrawText(code, row.Detail, x + code.Measure(row.Text) + (Gap * scale), baseline, faint);
	}

	private static Color ToneOf(in AsmRow row) => row.Good ? Theme.GitAddedForeground : row.Loop || row.Cost is AsmCost.Allocation or AsmCost.String or AsmCost.Linq ? Theme.ProblemsWarningIcon : Theme.ProblemsInfoIcon;

	private void DrawNumber(IPainter painter, ITextFont font, int number, float x, float baseline) {
		Span<char> digits = stackalloc char[11];
		number.TryFormat(digits, out int count);
		painter.DrawText(font, digits[..count], x + ((OffsetColumn - Inset) * Scale) - font.Measure(digits[..count]), baseline, Theme.DescriptionForeground);
	}

	private void DrawOffset(IPainter painter, ITextFont font, int offset, float x, float baseline) {
		Span<char> digits = stackalloc char[8];
		offset.TryFormat(digits, out int count, "x3");
		painter.DrawText(font, digits[..count], x + ((OffsetColumn - Inset) * Scale) - font.Measure(digits[..count]), baseline, Theme.DescriptionForeground.WithAlpha(0.55f));
	}

	private void DrawSource(IPainter painter, ITextFont font, string text, float x, float baseline) {
		if (!_colors.TryGetValue(text, out (int Start, int Length, Color Color)[]? colors)) _colors[text] = colors = Grammars.ColorLine(_path, text);

		int drawn = 0;

		foreach ((int start, int length, Color color) in colors) {
			int end = Math.Min(start + length, text.Length);

			if (start < drawn || end <= start) continue;

			Emit(text.AsSpan(drawn, start - drawn), Theme.EditorForeground);
			Emit(text.AsSpan(start, end - start), color);
			drawn = end;
		}

		Emit(text.AsSpan(drawn), Theme.EditorForeground);

		void Emit(ReadOnlySpan<char> piece, Color color) {
			if (piece.IsEmpty) return;

			painter.DrawText(font, piece, x, baseline, color);
			x += font.Measure(piece);
		}
	}

	private static void DrawOperands(IPainter painter, ITextFont font, ReadOnlySpan<char> text, float x, float baseline, Color? color) {
		if (color is { } whole) {
			painter.DrawText(font, text, x, baseline, whole);
			return;
		}

		int start = 0;

		while (start < text.Length) {
			bool word = char.IsLetterOrDigit(text[start]);
			int end = start + 1;

			while (end < text.Length && char.IsLetterOrDigit(text[end]) == word) end++;

			ReadOnlySpan<char> piece = text[start..end];
			Color shade = !word || piece is "ptr" or "byte" or "word" or "dword" or "qword" or "xmmword" or "ymmword" or "zmmword" or "gword" or "bword" or "reloc" ? Theme.DescriptionForeground : char.IsDigit(piece[0]) ? NumberColor : Theme.EditorForeground;
			painter.DrawText(font, piece, x, baseline, shade);
			x += font.Measure(piece);
			start = end;
		}
	}

	private sealed class Header(JitAsmPane owner) : Panel
	{
		public override void Paint(IPainter painter) {
			float scale = Scale;
			ITextFont font = painter.GetUi();
			float baseline = ScreenY + ((Tall - font.GetLineHeight()) / 2f) + font.GetBaseline();
			float x = ScreenX + owner._tabs.Wide + (Inset * scale);

			painter.PushClip(ScreenX, ScreenY, Math.Max(0f, Wide - (64f * scale)), Tall);

			if (owner._failed) {
				float iconSize = Metrics.IconSize * scale;
				painter.DrawIcon(Codicon.Error, x + (iconSize / 2f), ScreenY + (Tall / 2f), iconSize, Theme.ProblemsErrorIcon);
				x += iconSize + (Gap * scale);
			}

			painter.DrawText(font, owner._status, x, baseline, owner._failed ? Theme.Foreground : Theme.DescriptionForeground);
			painter.PopClip();
		}

		public override void PaintBorder(IPainter painter) => painter.FillRectangle(ScreenX, ScreenY + Tall - Scale, Wide, Scale, Theme.PanelBorder);
	}
}
