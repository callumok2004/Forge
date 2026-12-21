using Forge.Common.Render;
using Forge.Text;
using Forge.Theming;

namespace Forge.Editor;

public sealed partial class TextView
{
	private const int FoldingLaneWidth = 16;
	private const int FoldingPaddingRight = 10;
	private const float FoldFadeSeconds = 0.5f;

	private readonly List<(int Start, int End)> _hiddenRanges = [];
	private readonly List<int> _foldZones = [];

	private float[] _heights = [];
	private float[] _heightsBefore = [];
	private int[] _hiddenBefore = [];
	private bool _layoutDirty = true;
	private int _renderedFolds;
	private float _foldOpacity;

	public FoldingModel? Folding { get; set; }

	public int FoldGeneration { get; private set; }

	public static bool AlwaysShowFoldIcons { get; set; }

	public static bool NeverShowFoldIcons { get; set; }

	public static bool HighlightFolds { get; set; } = true;

	public bool GutterHovered { get; set; }

	public bool FoldFading => Folding is not null && _foldOpacity != (GutterHovered ? 1f : 0f);

	public int GutterRight => Folding is null ? GutterPaddingRight : FoldingPaddingRight + FoldingLaneWidth;

	public void TickFoldFade(float deltaSeconds) {
		float step = deltaSeconds / FoldFadeSeconds;
		_foldOpacity = GutterHovered ? Math.Min(1f, _foldOpacity + step) : Math.Max(0f, _foldOpacity - step);
	}

	private void EnsureLayout() {
		if (!_layoutDirty) return;

		_layoutDirty = false;

		if (_heights.Length < _zones.Count) {
			_heights = new float[_zones.Count * 2];
			_heightsBefore = new float[(_zones.Count * 2) + 1];
			_hiddenBefore = new int[(_zones.Count * 2) + 1];
		}

		if (_heightsBefore.Length == 0) {
			_heightsBefore = new float[1];
			_hiddenBefore = new int[1];
		}

		int hiddenThrough = -1;

		for (int i = 0; i < _zones.Count; i++) {
			ViewZone zone = _zones[i];
			bool covered = zone.Kind == ZoneKind.Lens && (zone.AfterLine + 1 <= hiddenThrough || CoversNext(i));

			_heights[i] = covered ? 0f : zone.Height;
			_heightsBefore[i + 1] = _heightsBefore[i] + _heights[i];
			_hiddenBefore[i + 1] = _hiddenBefore[i] + zone.Hide;

			if (zone.Hide > 0) hiddenThrough = zone.AfterLine + zone.Hide;
		}
	}

	private bool CoversNext(int index) {
		for (int i = index + 1; i < _zones.Count && _zones[i].AfterLine == _zones[index].AfterLine; i++)
			if (_zones[i].Hide > 0) return true;

		return false;
	}

	private int ZonesAbove(int line) {
		EnsureLayout();

		int low = 0;
		int high = _zones.Count;

		while (low < high) {
			int mid = (low + high) >>> 1;

			if (_zones[mid].AfterLine < line) low = mid + 1;
			else high = mid;
		}

		return low;
	}

	private int HiddenAbove(int line, int zones) {
		if (_hiddenZones == 0) return 0;

		int at = LastHiding(zones);
		return at < 0 ? 0 : _hiddenBefore[at] + Math.Min(_zones[at].Hide, line - _zones[at].AfterLine - 1);
	}

	private int LastHiding(int zones) {
		int hidden = _hiddenBefore[zones];

		if (hidden == 0) return -1;

		int low = 0;
		int high = zones;

		while (low < high) {
			int mid = (low + high) >>> 1;

			if (_hiddenBefore[mid + 1] >= hidden) high = mid;
			else low = mid + 1;
		}

		return low;
	}

	private int HiddenEnd(int line, out int header) {
		header = line;

		if (_hiddenZones == 0) return line;

		int at = LastHiding(ZonesAbove(line));

		if (at < 0 || line > _zones[at].AfterLine + _zones[at].Hide) return line;

		header = _zones[at].AfterLine;
		return _zones[at].AfterLine + _zones[at].Hide;
	}

	private int ViewLine(int line) => line - HiddenAbove(line, ZonesAbove(line));

	private int ModelLine(int viewLine) {
		int line = viewLine;

		foreach (ViewZone zone in _zones) {
			if (zone.Hide == 0) continue;
			if (zone.AfterLine >= line) break;

			line += zone.Hide;
		}

		return line;
	}

	private int SkipHidden(int offset, int direction) {
		if (_hiddenZones == 0) return offset;

		int line = Snapshot.GetLineAt(Math.Clamp(offset, 0, Snapshot.Length));
		int end = HiddenEnd(line, out int header);

		if (end == line && header == line) return offset;

		return direction > 0 && end + 1 < Snapshot.LineCount ? Snapshot.GetLineStartOffset(end + 1) : Snapshot.GetLineSpan(Math.Max(0, header)).End;
	}

	private void TrackFolds(TextSnapshot before, in TextChange change, int removed, int inserted) {
		if (Folding is not { } folding || (removed == 0 && inserted == 0)) return;

		folding.Track(before, Snapshot, change);
		RebuildFoldZones();
	}

	private void RebuildFoldZones() {
		if (Folding is null) return;

		foreach (int zone in _foldZones) RemoveZone(zone);

		_foldZones.Clear();
		Folding.Hidden(_hiddenRanges);

		foreach ((int start, int end) in _hiddenRanges) {
			int last = Math.Min(end, Snapshot.LineCount - 1);

			if (last > start) _foldZones.Add(AddZone(start, 0f, last - start, ZoneKind.Folded));
		}

		FoldGeneration++;
	}

	public void ApplyFolds(bool keepCaret = true) {
		StableScroll stable = CaptureScroll();

		RebuildFoldZones();

		if (keepCaret) {
			CaretOffset = SkipHidden(CaretOffset, -1);
			SelectionAnchor = SkipHidden(SelectionAnchor, -1);
		}

		if (LastLineHeight > 0f) RestoreScroll(stable);
	}

	public void Fold(Func<FoldingModel, int, bool> action) {
		if (Folding is { } folding && action(folding, CaretLine)) ApplyFolds();
	}

	public bool RevealFolded() {
		if (Folding is not { HasCollapsed: true } folding) return false;

		int line = Snapshot.GetLineAt(Math.Clamp(SelectionAnchor, 0, Snapshot.Length));

		if (!IsHiddenLine(line) || !folding.Reveal(line)) return false;

		RebuildFoldZones();
		return true;
	}

	public bool TakeFoldRanges() {
		if (Folding?.TakePending() is not { } result || result.Version != Buffer.Version) return false;
		if (!Folding.Update(result.Ranges, CaretLine, result.Final)) return false;

		ApplyFolds();
		return true;
	}

	public bool ClickFold(float x, float y, float viewportX, float viewportY, ITextFont font, bool recursive, bool surrounding) {
		if (Folding is not { } folding) return false;

		float contentY = y - viewportY + ScrollY;
		int line = LineAtY(contentY, font.GetLineHeight());

		if (contentY >= ContentHeight(font.GetLineHeight()) || !folding.IsFoldable(line, out bool collapsed)) return false;

		float laneRight = viewportX + GutterWidth(font);
		bool onIcon = !NeverShowFoldIcons && x >= laneRight - FoldingLaneWidth - 2 && x < laneRight;
		(float Left, float Right) placeholder = PlaceholderBounds(line, viewportX + GutterWidth(font) + TextPaddingLeft - ScrollX, font);

		if (!onIcon && !(collapsed && x >= placeholder.Left && x < placeholder.Right && x >= laneRight)) return false;

		if (folding.Click(line, recursive, surrounding)) ApplyFolds();

		return true;
	}

	private (float Left, float Right) PlaceholderBounds(int line, float textLeft, ITextFont font) {
		float cell = font.GetCellWidth();
		float left = textLeft + (VisualColumnAt(line, Snapshot.GetLineSpan(line).End) * cell);
		return (left, left + (cell * 2f));
	}

	private bool IsFolded(int line) => Folding is { HasCollapsed: true } folding && folding.IsFoldable(line, out bool collapsed) && collapsed;

	private float DrawFoldPlaceholder(IPainter painter, int line, float textLeft, float lineTop, float lineHeight) {
		(float left, float right) = PlaceholderBounds(line, textLeft, painter.GetCode());
		float centre = (left + right) / 2f;
		float cell = painter.GetCode().GetCellWidth();
		float radius = MathF.Max(1f, cell * 0.13f);

		for (int i = -1; i <= 1; i++) painter.FillCircle(centre + (i * cell * 0.4f), lineTop + (lineHeight / 2f), radius, Theme.EditorFoldPlaceholderForeground);

		return right;
	}

	private void DrawFoldIcon(IPainter painter, int line, float divider, float lineTop, float lineHeight) {
		if (Folding is not { } folding || NeverShowFoldIcons || !folding.IsFoldable(line, out bool collapsed)) return;

		float opacity = collapsed || AlwaysShowFoldIcons ? 1f : _foldOpacity;

		if (opacity <= 0f) return;

		painter.DrawIcon(collapsed ? Codicon.ChevronRight : Codicon.ChevronDown, divider - (FoldingLaneWidth / 2f) - 1f, lineTop + (lineHeight / 2f), MathF.Min(lineHeight, FoldingLaneWidth), Theme.IconForeground.WithAlpha(Theme.IconForeground.A * opacity));
	}
}
