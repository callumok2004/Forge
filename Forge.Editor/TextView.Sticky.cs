using Forge.Common.Render;
using Forge.Core;
using Forge.Theming;

namespace Forge.Editor;

public sealed partial class TextView
{
	private const float MaximumStickyShare = 0.25f;

	private readonly List<StickyLine> _sticky = [];
	private readonly List<int> _stickyEnds = [];

	private (int Start, int End)[] _stickyScopes = [];
	private object? _stickySource;
	private int _stickyCount;
	private PixelRect _stickyArea;

	private readonly record struct StickyLine(int Line, float Offset);

	public int StickyLineCount {
		get => _stickyCount;
		set {
			if (_stickyCount == value) return;

			_stickyCount = value;
			_rendered = false;
		}
	}

	public int HoveredStickyLine { get; private set; } = -1;

	public IReadOnlyList<int> StickyLines => [.. _sticky.Select(static sticky => sticky.Line)];

	public void SetStickyScopes(object source, Func<IEnumerable<(int Start, int End)>> scopes) {
		if (ReferenceEquals(source, _stickySource)) return;

		_stickySource = source;
		_stickyScopes = [.. scopes().Where(static scope => scope.End > scope.Start + 1).OrderBy(static scope => scope.Start).ThenByDescending(static scope => scope.End)];
		_rendered = false;
	}

	public void UseFoldingForStickyScopes() {
		if (Folding is { } folding) SetStickyScopes(folding.Scopes, () => folding.Scopes);
		else if (_stickyScopes.Length > 0) SetStickyScopes(this, static () => []);
	}

	public void ComputeSticky(float lineHeight, float viewportHeight) {
		_sticky.Clear();
		_stickyEnds.Clear();

		int limit = Math.Min((int)MathF.Round(viewportHeight / lineHeight * MaximumStickyShare), _stickyCount);

		if (limit <= 0 || ScrollY <= 0f) return;

		int first = LineAtY(ScrollY, lineHeight);
		int last = LineAtY(ScrollY + viewportHeight, lineHeight);
		int previous = -1;

		foreach ((int start, int end) in _stickyScopes) {
			if (start - 1 > last || _sticky.Count == limit) break;
			if (end + 1 < first || start == previous || end >= Snapshot.LineCount || IsHiddenLine(start)) continue;

			while (_stickyEnds.Count > 0 && _stickyEnds[^1] <= start) _stickyEnds.RemoveAt(_stickyEnds.Count - 1);

			previous = start;
			float top = _stickyEnds.Count * lineHeight;
			float scopeTop = TopOf(start, lineHeight) - ScrollY;
			float scopeBottom = TopOf(end - 1, lineHeight) + lineHeight - ScrollY;
			_stickyEnds.Add(end);

			if (top > scopeTop && top <= scopeBottom) _sticky.Add(new StickyLine(start, Math.Min(0f, scopeBottom - (top + lineHeight))));
		}
	}

	private int EnclosingScopes(int line) {
		int count = 0;
		int previous = -1;

		foreach ((int start, int end) in _stickyScopes) {
			if (start >= line) break;
			if (end <= line || start == previous) continue;

			previous = start;
			count++;
		}

		return Math.Min(count, _stickyCount);
	}

	private void DrawSticky(IPainter painter, float x, float y, float width, float gutterWidth, float textLeft, float lineHeight) {
		_stickyArea = default;

		if (_sticky.Count == 0) return;

		float height = (_sticky.Count * lineHeight) + _sticky[^1].Offset;
		_stickyArea = PixelRect.Around(x, y, width, height);

		for (int i = 0; i < 4; i++) painter.FillRectangle(x, y + height + (i * Scale), width, Scale, Theme.WidgetShadow.WithAlpha(Theme.WidgetShadow.A * (0.5f - (i * 0.12f))));

		for (int i = _sticky.Count - 1; i >= 0; i--) {
			float top = y + (i * lineHeight) + _sticky[i].Offset;
			int line = _sticky[i].Line;

			painter.FillRectangle(x, top, width, lineHeight, Background);

			if (line == HoveredStickyLine) painter.FillRectangle(x + gutterWidth, top, width - gutterWidth, lineHeight, Theme.ListHoverBackground);

			painter.PushClip(x + gutterWidth, top, Math.Max(0f, width - gutterWidth), lineHeight);
			DrawLineText(painter, line, textLeft, top);
			painter.PopClip();
			DrawLineNumber(painter, line, -1, x, top, gutterWidth);
		}
	}

	public bool HoverSticky(float x, float y) {
		int line = StickyAt(x, y, out _);

		if (line == HoveredStickyLine) return false;

		HoveredStickyLine = line;
		_rendered = false;
		return true;
	}

	private int StickyAt(float x, float y, out int index) {
		index = -1;

		if (_sticky.Count == 0 || x < _stickyArea.Left || x >= _stickyArea.Right || y < _stickyArea.Top || y >= _stickyArea.Bottom) return -1;

		index = Math.Clamp((int)((y - _stickyArea.Top) / LastLineHeight), 0, _sticky.Count - 1);
		return _sticky[index].Line;
	}

	public bool ClickSticky(ITextFont font, float x, float y, float viewportX) {
		int line = StickyAt(x, y, out int index);

		if (line < 0) return false;

		int column = Math.Max(0, (int)MathF.Round((x - (viewportX + GutterWidth(font) + TextPaddingLeft - ScrollX)) / font.GetCellWidth()));
		MoveTo(OffsetForVisualColumn(line, column), extend: false);
		ScrollY = Math.Max(0f, TopOf(line, LastLineHeight) - (index * LastLineHeight));
		HoveredStickyLine = -1;
		return true;
	}
}
