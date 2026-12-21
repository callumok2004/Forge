using Forge.Common.Commands;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Syntax;
using Forge.Syntax.TextMate;
using Forge.Theming;
using Forge.UI.Controls;

namespace Forge.Workbench;

public sealed class ReferencesView : Panel
{
	private const float HeaderHeight = 26f;
	private const float Inset = 12f;
	private const float Twistie = 16f;
	private const float Gap = 6f;
	private const float LineNumberWidth = 40f;
	private const float ColumnGap = 24f;
	private const float MaximumMethodShare = 0.65f;
	private const int MaximumPreview = 250;

	private readonly PanelPart _part;
	private readonly Header _header;
	private readonly ListPanel _list;
	private readonly List<ReferenceRow> _rows = [];
	private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<int, (int Start, int Length, Color Color)[]> _colors = [];

	private StackLine[] _stack = [];
	private string _summary = string.Empty;
	private float _methodWidth;
	private float _methodScale;

	public ReferencesView(PanelPart part) {
		_part = part;
		Name = "References";
		Dock = DockType.Fill;
		MouseInputEnabled = false;

		_header = new Header(this) { Name = "ReferencesHeader", Dock = DockType.Top };
		_list = new ListPanel { Name = "ReferencesList", Dock = DockType.Fill, RowPainter = PaintRow, Activated = Activate };
		AddChild(_header);
		AddChild(_list);
	}

	private bool IsStack => _part.ReferencesAreStack;

	public void Sync() {
		IReadOnlyList<HostLocation> locations = _part.References;
		_collapsed.Clear();
		_colors.Clear();
		_methodScale = 0f;
		_stack = IsStack ? [.. locations.Select(static (location, index) => ReferenceRows.ParseStackLine(location, index == 0))] : [];

		Rebuild(out int files);

		if (IsStack) {
			int frames = _stack.Count(static line => line.Kind == StackLineKind.Frame);
			int resolved = locations.Count(static location => location.Path.Length > 0);
			_summary = $"{frames} {(frames == 1 ? "frame" : "frames")}, {resolved} in this workspace";
		}
		else _summary = $"{locations.Count} {(locations.Count == 1 ? "result" : "results")} in {files} {(files == 1 ? "file" : "files")}";

		_list.ClearSelection();
		_header.Repaint();
	}

	private void Rebuild(out int files) {
		files = 0;

		if (!IsStack) ReferenceRows.Group(_part.References, _collapsed, _rows, out files);

		_list.SetCount(IsStack ? _stack.Length : _rows.Count);
	}

	public override void PerformLayout() {
		_header.SetSize(Wide, HeaderHeight * Scale);
		base.PerformLayout();
	}

	private void Activate(int index) {
		if ((uint)index >= (uint)_list.Count) return;

		HostLocation location = _part.References[IsStack ? index : _rows[index].Location];

		if (!IsStack && _rows[index].IsFile) {
			if (!_collapsed.Remove(location.Path)) _collapsed.Add(location.Path);

			Rebuild(out _);
			return;
		}

		if (location.Path.Length > 0) _part.Navigate?.Invoke(location.Path, location.Line, location.Column);
	}

	private void PaintRow(IPainter painter, int index, float left, float top, float width, float height, bool selected) {
		ITextFont font = painter.GetUi();
		float baseline = top + ((height - font.GetLineHeight()) / 2f) + font.GetBaseline();
		left += Inset * Scale;

		if (IsStack) PaintStackLine(painter, font, index, left, top, width, height, baseline);
		else if (_rows[index].IsFile) PaintFile(painter, font, _rows[index], left, top + (height / 2f), baseline);
		else PaintReference(painter, font, _rows[index].Location, left, top, height, baseline);
	}

	private void PaintFile(IPainter painter, ITextFont font, in ReferenceRow row, float left, float centreY, float baseline) {
		float scale = Scale;
		float iconSize = Metrics.IconSize * scale;
		string path = _part.References[row.Location].Path;
		ReadOnlySpan<char> name = Path.GetFileName(path.AsSpan());
		ReadOnlySpan<char> directory = DirectoryOf(path);

		painter.DrawIcon(_collapsed.Contains(path) ? Codicon.ChevronRight : Codicon.ChevronDown, left + (Twistie * scale / 2f), centreY, iconSize, Theme.Foreground);
		left += (Twistie + Gap) * scale;
		painter.DrawFileIcon(name, left + (iconSize / 2f), centreY, iconSize);
		left += iconSize + (Gap * scale);

		ITextFont strong = painter.GetUi(Metrics.FontSizeBody, strong: true);
		painter.DrawText(strong, name, left, baseline, Theme.Foreground);
		left += strong.Measure(name) + (Gap * scale);

		if (!directory.IsEmpty) {
			painter.DrawText(font, directory, left, baseline, Theme.DescriptionForeground);
			left += font.Measure(directory) + (Gap * scale);
		}

		Badge.Draw(painter, row.Count, left + (Metrics.Space4 * scale), centreY, scale, Theme.BadgeBackground, Theme.BadgeForeground);
	}

	private void PaintReference(IPainter painter, ITextFont font, int index, float left, float top, float height, float baseline) {
		float scale = Scale;
		HostLocation location = _part.References[index];
		painter.FillRectangle(left + (Twistie * scale / 2f), top, Metrics.StrokeThickness * scale, height, Theme.TreeIndentGuide);
		left += (Twistie + Gap) * scale;

		Span<char> digits = stackalloc char[11];
		location.Line.TryFormat(digits, out int count);
		ReadOnlySpan<char> number = digits[..count];
		float numberWidth = Math.Max(LineNumberWidth * scale, font.Measure(number));
		painter.DrawText(font, number, left + numberWidth - font.Measure(number), baseline, Theme.DescriptionForeground);
		left += numberWidth + (Inset * scale);

		string line = location.Preview;
		int from = line.Length - line.AsSpan().TrimStart().Length;
		int to = Math.Min(line.AsSpan().TrimEnd().Length, from + MaximumPreview);

		if (to <= from) return;

		(int start, int end) = ReferenceRows.MatchOf(location);
		start = Math.Clamp(start, from, to);
		end = Math.Clamp(end, start, to);

		if (end > start) {
			float matchLeft = left + font.Measure(line.AsSpan(from, start - from));
			painter.FillRoundedRectangle(matchLeft, top + (2f * scale), font.Measure(line.AsSpan(start, end - start)), height - (4f * scale), Metrics.RadiusSmall * scale / 2f, Theme.FindMatchHighlightBackground);
		}

		int drawn = from;

		foreach ((int tokenStart, int length, Color color) in ColorsOf(index, location, to)) {
			int first = Math.Max(tokenStart, drawn);
			int last = Math.Min(tokenStart + length, to);

			if (last <= first) continue;

			Draw(drawn, first, Theme.EditorForeground);
			Draw(first, last, color);
			drawn = last;
		}

		Draw(drawn, to, Theme.EditorForeground);

		void Draw(int first, int last, Color color) {
			if (last > first) painter.DrawText(font, line.AsSpan(first, last - first), left + font.Measure(line.AsSpan(from, first - from)), baseline, color);
		}
	}

	private (int Start, int Length, Color Color)[] ColorsOf(int index, in HostLocation location, int end) {
		if (_colors.TryGetValue(index, out (int Start, int Length, Color Color)[]? known)) return known;
		if (Grammars.For(Languages.GrammarForPath(location.Path)) is not { } grammar) return _colors[index] = [];

		List<ScopedToken> tokens = [];
		new GrammarTokenizer(grammar).Tokenize(location.Preview[..end], GrammarState.Root, tokens);
		return _colors[index] = [.. tokens.Where(static token => token.Scopes.Count > 0).Select(static token => (token.Start, token.Length, Grammars.ColorFor(token.Scopes)))];
	}

	private void PaintStackLine(IPainter painter, ITextFont font, int index, float left, float top, float width, float height, float baseline) {
		float scale = Scale;
		float iconSize = Metrics.IconSize * scale;
		float centreY = top + (height / 2f);
		StackLine line = _stack[index];
		HostLocation location = _part.References[index];
		bool resolved = location.Path.Length > 0;
		ITextFont strong = painter.GetUi(Metrics.FontSizeBody, strong: true);
		ITextFont emphasis = line.Kind == StackLineKind.Error || resolved ? strong : font;
		ReadOnlySpan<char> text = line.Text;

		if (line.Kind == StackLineKind.Error) painter.DrawIcon(Codicon.Error, left + (iconSize / 2f), centreY, iconSize, Theme.ProblemsErrorIcon);
		else if (line.Kind == StackLineKind.Frame) painter.DrawIcon(Codicon.SymbolMethod, left + (iconSize / 2f), centreY, iconSize, resolved ? Theme.SymbolIconMethodForeground : Theme.DescriptionForeground);

		left += iconSize + (Gap * scale);

		float methodWidth = MethodWidth(font, strong, width);
		float limit = line.Kind == StackLineKind.Frame && resolved ? methodWidth : width;
		Color outer = line.Kind == StackLineKind.Error ? Theme.Foreground : Theme.DescriptionForeground;
		Color inner = line.Kind == StackLineKind.Error || resolved ? Theme.Foreground : Theme.DescriptionForeground;
		float x = left;

		painter.PushClip(left, top, limit, height);
		painter.DrawText(font, text[..line.StrongStart], x, baseline, outer);
		x += font.Measure(text[..line.StrongStart]);
		painter.DrawText(emphasis, text[line.StrongStart..line.StrongEnd], x, baseline, inner);
		x += emphasis.Measure(text[line.StrongStart..line.StrongEnd]);
		painter.DrawText(font, text[line.StrongEnd..], x, baseline, outer);
		painter.PopClip();

		if (!resolved) return;

		x = left + methodWidth + (ColumnGap * scale);
		ReadOnlySpan<char> name = Path.GetFileName(location.Path.AsSpan());
		painter.DrawFileIcon(name, x + (iconSize / 2f), centreY, iconSize);
		x += iconSize + (Gap * scale);
		painter.DrawText(font, name, x, baseline, Theme.TextLinkForeground);
		x += font.Measure(name);

		Span<char> digits = stackalloc char[12];
		digits[0] = ':';
		location.Line.TryFormat(digits[1..], out int count);
		painter.DrawText(font, digits[..(count + 1)], x, baseline, Theme.TextLinkForeground);
		x += font.Measure(digits[..(count + 1)]) + (Inset * scale);
		painter.DrawText(font, DirectoryOf(location.Path), x, baseline, Theme.DescriptionForeground);
	}

	private float MethodWidth(ITextFont font, ITextFont strong, float width) {
		if (_methodScale != Scale) {
			_methodScale = Scale;
			_methodWidth = 0f;

			for (int i = 0; i < _stack.Length; i++) {
				if (_part.References[i].Path.Length == 0) continue;

				StackLine line = _stack[i];
				ReadOnlySpan<char> text = line.Text;
				_methodWidth = Math.Max(_methodWidth, font.Measure(text[..line.StrongStart]) + strong.Measure(text[line.StrongStart..line.StrongEnd]) + font.Measure(text[line.StrongEnd..]));
			}
		}

		return Math.Min(_methodWidth, width * MaximumMethodShare);
	}

	private ReadOnlySpan<char> DirectoryOf(string path) {
		ReadOnlySpan<char> directory = Path.GetDirectoryName(path.AsSpan());

		if (_part.WorkspaceRoot is not { Length: > 0 } root) return directory;

		ReadOnlySpan<char> trimmed = Path.TrimEndingDirectorySeparator(root.AsSpan());

		if (!directory.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)) return directory;
		if (directory.Length == trimmed.Length) return [];

		return directory[trimmed.Length] is '\\' or '/' ? directory[(trimmed.Length + 1)..] : directory;
	}

	private sealed class Header(ReferencesView owner) : Panel
	{
		public override void Paint(IPainter painter) {
			float scale = Scale;
			ITextFont font = painter.GetUi();
			ITextFont strong = painter.GetUi(Metrics.FontSizeBody, strong: true);
			float baseline = ScreenY + ((Tall - font.GetLineHeight()) / 2f) + font.GetBaseline();
			float x = ScreenX + (Inset * scale);

			painter.PushClip(ScreenX, ScreenY, Wide, Tall);
			painter.DrawText(strong, owner._part.ReferencesTitle, x, baseline, Theme.Foreground);
			painter.DrawText(font, owner._summary, x + strong.Measure(owner._part.ReferencesTitle) + (Inset * scale), baseline, Theme.DescriptionForeground);
			painter.PopClip();
		}
	}
}
