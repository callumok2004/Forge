using System.Text;
using Forge.Common.Commands;
using Forge.Common.Editor;
using Forge.Common.Git;
using Forge.Common.Debug;
using Forge.Common.Render;
using Forge.Core;
using Forge.Syntax;
using Forge.Text;
using Forge.Theming;

namespace Forge.Editor;

public sealed partial class TextView : ITextView
{
	public TextView(TextBuffer buffer, string? path = null) {
		Path = path;
		Highlighter = new Highlighter(Languages.ForPath(path));
		Buffer = buffer;
		Snapshot = buffer.CreateSnapshot();
		buffer.CursorState = CurrentSelection;
		buffer.Changed += OnBufferChanged;
	}

	public enum ZoneKind : byte
	{
		Space,
		Diagonal,
		Hidden,
		Moved,
		Lens,
		Folded,
	}

	public readonly record struct ViewZone(int Id, int AfterLine, float Height, int Hide = 0, ZoneKind Kind = ZoneKind.Space);

	private readonly List<ViewZone> _zones = [];
	private int _zoneCounter;
	private int _hiddenZones;

	public IReadOnlyList<ViewZone> Zones => _zones;

	public int AddZone(int afterLine, float height) => AddZone(afterLine, height, 0, ZoneKind.Space);

	public int AddZone(int afterLine, float height, int hide, ZoneKind kind) {
		ViewZone zone = new(++_zoneCounter, afterLine, height, hide, kind);

		if (hide > 0) _hiddenZones++;
		int index = 0;

		while (index < _zones.Count && (_zones[index].AfterLine < afterLine || (_zones[index].AfterLine == afterLine && _zones[index].Kind != ZoneKind.Folded))) index++;

		_zones.Insert(index, zone);
		_layoutDirty = true;
		return zone.Id;
	}

	public void ResizeZone(int id, float height) {
		int index = _zones.FindIndex(zone => zone.Id == id);

		if (index >= 0) _zones[index] = _zones[index] with { Height = height };

		_layoutDirty = true;
	}

	public void RemoveZone(int id) {
		int index = _zones.FindIndex(zone => zone.Id == id);

		if (index < 0) return;

		if (_zones[index].Hide > 0) _hiddenZones--;

		_zones.RemoveAt(index);
		_layoutDirty = true;
	}

	public bool HasHiddenLines => _hiddenZones > 0;

	public bool IsHiddenLine(int line) {
		if (_hiddenZones == 0) return false;

		int at = LastHiding(ZonesAbove(line));
		return at >= 0 && line <= _zones[at].AfterLine + _zones[at].Hide;
	}

	private float ZonesBefore(int line, float lineHeight) {
		if (_zones.Count == 0) return 0f;

		int above = ZonesAbove(line);
		return _heightsBefore[above] - (HiddenAbove(line, above) * lineHeight);
	}

	public float Scale { get; set; } = 1f;

	public (float Top, float Bottom)? CaretMarker { get; private set; }

	public bool ScrollBeyondLastLine { get; set; } = true;

	public int ScrollBeyondLastColumn { get; set; } = 4;

	public float ScrollHeight(float lineHeight, float viewportHeight) => ContentHeight(lineHeight) + (ScrollBeyondLastLine ? Math.Max(0f, viewportHeight - lineHeight) : 0f);

	public readonly record struct LensSegment(string Text, bool IsCommand, int Index);

	public readonly record struct LensLine(int Line, LensSegment[] Segments);

	private sealed class LensRow(int zoneId, LensSegment[] segments)
	{
		public readonly int ZoneId = zoneId;
		public LensSegment[] Segments = segments;
		public long ShownAt;
	}

	public const int CodeLensFadeMilliseconds = 100;

	public bool IsCodeLensFading {
		get {
			long now = Environment.TickCount64;

			foreach (LensRow row in _lensRows)
				if (row.ShownAt != 0 && now - row.ShownAt < CodeLensFadeMilliseconds) return true;

			return false;
		}
	}

	private static void MarkShown(LensRow row) {
		if (row.ShownAt != 0) return;

		foreach (LensSegment segment in row.Segments) {
			if (segment.Text.Length == 0) continue;

			row.ShownAt = Environment.TickCount64;
			return;
		}
	}

	private readonly List<LensRow> _lensRows = [];
	private readonly List<(float Left, float Top, float Right, float Bottom, int Index)> _lensHits = [];

	public int HoveredLens { get; set; } = -1;

	public bool CodeLensEnabled {
		get;
		set {
			field = value;

			if (!value) ApplyCodeLenses([], 0f);
		}
	} = true;

	public void SetCodeLenses(ReadOnlySpan<LensLine> lines, float rowHeight) {
		if (!CodeLensEnabled) lines = [];

		StableScroll stable = CaptureScroll();

		ApplyCodeLenses(lines, rowHeight);
		RestoreScroll(stable);
	}

	public readonly record struct StableScroll(float ScrollTop, float ContentHeight, int Line, float Delta);

	public StableScroll CaptureScroll() {
		float lineHeight = LastLineHeight;

		if (ScrollY == 0f) return new StableScroll(0f, ContentHeight(lineHeight), -1, 0f);

		int line = LineAtY(ScrollY, lineHeight);

		return new StableScroll(ScrollY, ContentHeight(lineHeight), line, ScrollY - TopOf(line, lineHeight));
	}

	public void RestoreScroll(StableScroll stable) {
		float lineHeight = LastLineHeight;

		if (stable.Line < 0 || (stable.ContentHeight == ContentHeight(lineHeight) && stable.ScrollTop == ScrollY)) return;

		ScrollY = MathF.Max(0f, TopOf(stable.Line, lineHeight) + stable.Delta);
	}

	public float CaretViewportTop() => TopOf(CaretLine, LastLineHeight) - ScrollY;

	public void RestoreCaretViewportTop(float top) {
		if (LastLineHeight <= 0f) return;

		ScrollY = MathF.Max(0f, TopOf(CaretLine, LastLineHeight) - top);
	}

	private void ApplyCodeLenses(ReadOnlySpan<LensLine> lines, float rowHeight) {
		int previous = _lensRows.Count;
		Span<bool> kept = previous <= 256 ? stackalloc bool[previous] : new bool[previous];

		foreach (LensLine line in lines) {
			int existing = -1;

			for (int i = 0; i < previous; i++) {
				if (kept[i] || ZoneLine(_lensRows[i].ZoneId) != line.Line) continue;

				existing = i;
				break;
			}

			if (existing >= 0) {
				kept[existing] = true;
				_lensRows[existing].Segments = line.Segments;
				MarkShown(_lensRows[existing]);
				ResizeZone(_lensRows[existing].ZoneId, rowHeight);
				continue;
			}

			LensRow added = new(AddZone(line.Line - 1, rowHeight, 0, ZoneKind.Lens), line.Segments);
			MarkShown(added);
			_lensRows.Add(added);
		}

		for (int i = kept.Length - 1; i >= 0; i--) {
			if (kept[i]) continue;

			RemoveZone(_lensRows[i].ZoneId);
			_lensRows.RemoveAt(i);
		}
	}

	public void ResolveCodeLens(int index, string text, bool isCommand) {
		foreach (LensRow row in _lensRows) {
			for (int i = 0; i < row.Segments.Length; i++)
				if (row.Segments[i].Index == index) row.Segments[i] = new LensSegment(text, isCommand, index);

			MarkShown(row);
		}
	}

	public void VisibleCodeLenses(List<int> destination, float lineHeight) {
		destination.Clear();

		foreach (LensRow row in _lensRows) {
			float top = ZoneTop(row.ZoneId, lineHeight);

			if (top + lineHeight < ScrollY || top > ScrollY + LastViewportHeight) continue;

			foreach (LensSegment segment in row.Segments)
				if (segment.Text.Length == 0) destination.Add(segment.Index);
		}
	}

	private readonly List<(float Top, float Bottom)> _lensZones = [];

	public bool IsInCodeLensRow(float y) {
		foreach ((float top, float bottom) in _lensZones)
			if (y >= top && y < bottom) return true;

		return false;
	}

	public int CodeLensAt(float x, float y) {
		foreach ((float left, float top, float right, float bottom, int index) in _lensHits)
			if (x >= left && x < right && y >= top && y < bottom) return index;

		return -1;
	}

	private int ZoneLine(int id) {
		foreach (ViewZone zone in _zones)
			if (zone.Id == id) return zone.AfterLine + 1;

		return -1;
	}

	private const string LensSeparator = " | ";

	#region Inline diff

	private string? _diffBase;
	private string[] _diffBaseLines = [];
	private int _diffVersion = -1;
	private float _diffLineHeight;
	private readonly List<LineHunk> _diffHunks = [];
	private readonly List<(int Zone, int Hunk)> _diffZones = [];

	public string? DiffBase {
		get => _diffBase;
		set {
			_diffBase = value;
			_diffBaseLines = value is null ? [] : value.Replace("\r\n", "\n").Split('\n');
			_diffVersion = -1;

			if (value is null) ClearDiffZones();
		}
	}

	public IReadOnlyList<LineHunk> DiffHunks => _diffHunks;

	public int FirstVisibleLine => LastLineHeight > 0f ? LineAtY(ScrollY, LastLineHeight) : 0;

	public int LastVisibleLine => LastLineHeight > 0f ? LineAtY(ScrollY + LastViewportHeight, LastLineHeight) : 0;

	private void ClearDiffZones() {
		foreach ((int zone, _) in _diffZones) RemoveZone(zone);

		_diffZones.Clear();
		_diffHunks.Clear();
	}

	private void SyncDiff(float lineHeight) {
		if (_diffBase is null || (_diffVersion == Buffer.Version && _diffLineHeight == lineHeight)) return;

		_diffVersion = Buffer.Version;
		_diffLineHeight = lineHeight;
		ClearDiffZones();
		_diffHunks.AddRange(LineDiff.Compute(_diffBase, Buffer.GetText()));

		for (int i = 0; i < _diffHunks.Count; i++) {
			LineHunk hunk = _diffHunks[i];

			if (hunk.OriginalCount > 0) _diffZones.Add((AddZone(hunk.ModifiedStart - 1, hunk.OriginalCount * lineHeight), i));
		}
	}

	private bool IsDiffInserted(int line) {
		if (_diffHunks.Count == 0) return false;

		int low = 0;
		int high = _diffHunks.Count - 1;

		while (low <= high) {
			int middle = (low + high) >> 1;
			LineHunk hunk = _diffHunks[middle];

			if (line < hunk.ModifiedStart) high = middle - 1;
			else if (line >= hunk.ModifiedStart + hunk.ModifiedCount) low = middle + 1;
			else return true;
		}

		return false;
	}

	private void DrawDiffZones(IPainter painter, float x, float y, float width, float height, float textLeft, float lineHeight) {
		if (_diffZones.Count == 0) return;

		ITextFont font = painter.GetCode();
		float baseline = font.GetBaseline();
		float cell = font.GetCellWidth();
		string tab = new(' ', TabWidth);

		foreach ((int zoneId, int hunkIndex) in _diffZones) {
			float top = y + ZoneTop(zoneId, lineHeight) - ScrollY;
			LineHunk hunk = _diffHunks[hunkIndex];
			float zoneHeight = hunk.OriginalCount * lineHeight;

			if (top + zoneHeight < y || top > y + height || !painter.NeedsPaint(x, top, width, zoneHeight)) continue;

			painter.FillRectangle(x, top, width, zoneHeight, Theme.DiffRemovedLineBackground);

			for (int i = 0; i < hunk.OriginalCount; i++) {
				int source = hunk.OriginalStart + i;
				float lineTop = top + (i * lineHeight);

				if (source >= _diffBaseLines.Length || lineTop > y + height) break;

				if (lineTop + lineHeight < y) continue;

				painter.DrawText(font, "-", x + cell, lineTop + baseline, Theme.GitDeletedForeground);
				painter.PushClip(x + GutterWidth(font), lineTop, Math.Max(0f, width - GutterWidth(font)), lineHeight);
				painter.DrawText(font, _diffBaseLines[source].Replace("\t", tab), textLeft, lineTop + baseline, Theme.EditorForeground.WithAlpha(0.75f));
				painter.PopClip();
			}
		}
	}

	public DiffMarks? DiffMarks { get; set; }

	private void DrawDiffChars(IPainter painter, int line, float textLeft, float lineTop, float lineHeight) {
		DiffMarks marks = DiffMarks!;
		TextSpan span = Snapshot.GetLineSpan(line);
		float cellWidth = painter.GetCode().GetCellWidth();

		for (int i = marks.FirstChar(line); i < marks.Chars.Count && marks.Chars[i].Line == line; i++) {
			CharRange range = marks.Chars[i];
			int start = VisualColumnAt(line, span.Start + Math.Min(range.Start, span.Length));
			float left = textLeft + (start * cellWidth);

			if (range.Start == range.End) {
				painter.FillRectangle(left, lineTop, 3f * Scale, lineHeight, marks.TextBackground);
				continue;
			}

			int end = range.End == int.MaxValue ? VisualColumnAt(line, span.End) + 1 : VisualColumnAt(line, span.Start + Math.Min(range.End, span.Length));
			painter.FillRectangle(left, lineTop, (end - start) * cellWidth, lineHeight, marks.TextBackground);
		}
	}

	#endregion

	private void DrawCodeLenses(IPainter painter, float y, float textLeft, float width, float lineHeight) {
		_lensHits.Clear();
		_lensZones.Clear();

		if (_lensRows.Count == 0) return;

		ITextFont font = painter.GetCodeLens();
		float cellWidth = painter.GetCode().GetCellWidth();
		long now = Environment.TickCount64;

		foreach (LensRow row in _lensRows) {
			float opacity = row.ShownAt == 0 ? 0f : Math.Clamp((now - row.ShownAt) / (float)CodeLensFadeMilliseconds, 0f, 1f);
			Theming.Color foreground = Theme.EditorCodeLensForeground.WithAlpha(Theme.EditorCodeLensForeground.A * opacity);

			if (_zones.Find(zone => zone.Id == row.ZoneId) is not { Id: > 0 } zone || IsHiddenLine(zone.AfterLine + 1)) continue;

			float top = y + ZoneTop(zone.Id, lineHeight) - ScrollY;

			if (top + zone.Height < y || top > y + LastViewportHeight) continue;

			bool paint = painter.NeedsPaint(textLeft, top, width, zone.Height);
			_lensZones.Add((top, top + zone.Height));

			int line = Math.Clamp(zone.AfterLine + 1, 0, Snapshot.LineCount - 1);
			TextSpan span = Snapshot.GetLineSpan(line);
			int indent = 0;

			while (indent < span.Length && Snapshot[span.Start + indent] is ' ' or '\t') indent++;

			float x = textLeft + (VisualColumnAt(line, span.Start + indent) * cellWidth);
			float baseline = top + ((zone.Height - font.GetLineHeight()) / 2f) + font.GetBaseline();
			bool first = true;

			foreach (LensSegment segment in row.Segments) {
				if (segment.Text.Length == 0) continue;

				if (!first) {
					if (paint) painter.DrawText(font, LensSeparator, x, baseline, foreground);

					x += font.Measure(LensSeparator);
				}

				first = false;

				float segmentWidth = font.Measure(segment.Text);
				bool hovered = segment.IsCommand && segment.Index == HoveredLens;

				if (paint) painter.DrawText(font, segment.Text, x, baseline, hovered ? Theme.EditorLinkActiveForeground : foreground);

				if (segment.IsCommand) _lensHits.Add((x, top, x + segmentWidth, top + zone.Height, segment.Index));

				x += segmentWidth;
			}
		}
	}

	public float TopOf(int line, float lineHeight) => (line * lineHeight) + ZonesBefore(line, lineHeight);

	public float ZoneTop(int id, float lineHeight) {
		int index = _zones.FindIndex(zone => zone.Id == id);

		if (index < 0) return 0f;

		EnsureLayout();
		return ((_zones[index].AfterLine + 1 - _hiddenBefore[index]) * lineHeight) + _heightsBefore[index];
	}

	public float ContentHeight(float lineHeight) {
		EnsureLayout();
		return ((Snapshot.LineCount - _hiddenBefore[_zones.Count]) * lineHeight) + _heightsBefore[_zones.Count];
	}

	public int LineAtY(float contentY, float lineHeight) {
		float consumed = 0f;

		EnsureLayout();

		for (int i = 0; i < _zones.Count; i++) {
			ViewZone zone = _zones[i];
			float zoneTop = ((zone.AfterLine + 1) * lineHeight) + consumed;

			if (contentY < zoneTop) break;

			if (contentY < zoneTop + _heights[i]) return Math.Clamp(zone.AfterLine, 0, Math.Max(0, Snapshot.LineCount - 1));

			consumed += _heights[i] - (zone.Hide * lineHeight);
		}

		return Math.Clamp((int)((contentY - consumed) / lineHeight), 0, Math.Max(0, Snapshot.LineCount - 1));
	}

	private int _editedLine = -1;

	public int TakeEditedLine() {
		int line = _editedLine;
		_editedLine = -1;
		return line;
	}

	public float TextAreaWidth => _textAreaWidth;

	public float ContentWidth => _contentWidth;

	private void OnBufferChanged(TextBuffer buffer, TextChange change) {
		TextSnapshot before = Snapshot;
		int editedLine = before.GetLineAt(Math.Clamp(change.Offset, 0, before.Length));
		_editedLine = _editedLine < 0 ? editedLine : Math.Min(_editedLine, editedLine);
		int removedEnd = change.Offset + change.RemovedLength;
		bool caretInside = change.RemovedLength > 0 && CaretOffset > change.Offset && CaretOffset < removedEnd;
		bool anchorInside = change.RemovedLength > 0 && SelectionAnchor > change.Offset && SelectionAnchor < removedEnd;
		(int caretLine, int caretColumn) = Position(before, CaretOffset);
		(int anchorLine, int anchorColumn) = Position(before, SelectionAnchor);

		CaretOffset = MapThrough(CaretOffset, change);
		SelectionAnchor = MapThrough(SelectionAnchor, change);

		if (Snapshot.Version != buffer.Version) {
			Snapshot = buffer.CreateSnapshot();
			Highlighter.Edit(editedLine, before.GetLineAt(Math.Min(removedEnd, before.Length)) - editedLine, Snapshot.GetLineAt(Math.Min(change.Offset + change.InsertedLength, Snapshot.Length)) - editedLine);
		}

		if (caretInside) CaretOffset = ClampedOffset(Snapshot, caretLine, caretColumn, change);
		if (anchorInside) SelectionAnchor = ClampedOffset(Snapshot, anchorLine, anchorColumn, change);

		if (_zones.Count == 0 && Folding is null) return;

		int removed = buffer.RemovedText(change).Count('\n');
		int inserted = buffer.InsertedText(change).Count('\n');

		if (removed == inserted) {
			TrackFolds(before, change, removed, inserted);
			return;
		}

		int line = Snapshot.GetLineAt(Math.Min(change.Offset, Snapshot.Length));

		for (int i = 0; i < _zones.Count; i++) {
			if (_zones[i].AfterLine < line) continue;

			_zones[i] = _zones[i] with { AfterLine = Math.Max(line, _zones[i].AfterLine - removed + inserted) };
		}

		_layoutDirty = true;
		TrackFolds(before, change, removed, inserted);
	}

	private static (int Line, int Column) Position(TextSnapshot snapshot, int offset) {
		int clamped = Math.Clamp(offset, 0, snapshot.Length);
		int line = snapshot.GetLineAt(clamped);
		return (line, clamped - snapshot.GetLineStartOffset(line));
	}

	private static int ClampedOffset(TextSnapshot snapshot, int line, int column, in TextChange change) {
		int target = Math.Clamp(line, 0, Math.Max(0, snapshot.LineCount - 1));
		int offset = snapshot.GetLineStartOffset(target) + Math.Min(column, snapshot.GetLineLength(target));
		return Math.Clamp(offset, change.Offset, change.Offset + change.InsertedLength);
	}

	private static int MapThrough(int offset, in TextChange change) {
		if (offset <= change.Offset) return offset;

		int removedEnd = change.Offset + change.RemovedLength;

		return offset >= removedEnd ? offset - change.RemovedLength + change.InsertedLength : change.Offset + change.InsertedLength;
	}

	public void ClaimBuffer() => Buffer.CursorState = CurrentSelection;

	public void Detach() => Buffer.Changed -= OnBufferChanged;

	public void Retarget(string? path) {
		Path = path;
		Highlighter.SetLanguage(Languages.ForPath(path));
		Semantics = [];
	}

	public void CopyState(TextView from) {
		Highlighter.SetLanguage(from.Highlighter.Language);
		Semantics = from.Semantics;
		LineHints = from.LineHints;
		LineBackgrounds = from.LineBackgrounds;
		SelectionAnchor = from.SelectionAnchor;
		CaretOffset = from.CaretOffset;

		if (Folding is not null && from.Folding is { } folding) {
			Folding = folding.Clone();
			RebuildFoldZones();
		}

		ScrollX = from.ScrollX;
		ScrollY = from.ScrollY;
	}

	private TextBuffer.Selection CurrentSelection() => new(SelectionAnchor, CaretOffset);

	public void PushUndoStop() => Buffer.PushStackElement();

	public TextSnapshot GetSnapshot() => Snapshot;

	public int GetCaretOffset() => CaretOffset;

	public int GetCaretLine() => CaretLine;

	public int GetCaretColumn() => CaretColumn;

	public int GetSelectionLength() => HasSelection ? Selection.Length : 0;

	public int GetTabWidth() => TabWidth;

	public LineEnding GetLineEnding() => Buffer.LineEnding;

	public string GetLanguageName() => Highlighter.Language.Name;

	(float X, float Y) ITextView.PointForOffset(ITextFont font, int offset, float viewportX, float viewportY) =>
		PointForOffset((ITextFont)font, offset, viewportX, viewportY);

	private const float ChangeMarkWidth = 3f;

	public const float GlyphMarginWidth = 20f;

	private const int GutterPaddingLeft = 12;
	private const int GutterPaddingRight = 16;
	public const int TextPaddingLeft = 8;
	private const int LinesPerWheelNotch = 3;
	private const int ColumnsPerWheelNotch = 6;
	private const float ScrollbarWidth = 14f;
	private const float HorizontalScrollbarHeight = 12f;
	private const float ScrollbarMinThumb = 28f;

	private char[] _raw = new char[512];
	private char[] _expanded = new char[512];

	private int[] _columns = new int[513];

	private int _desiredColumn = -1;

	private float _contentWidth;

	private float _textAreaWidth;

	public float LastLineHeight { get; private set; } = 1f;

	public float LastViewportHeight { get; private set; }

	public string? Path { get; private set; }

	public Highlighter Highlighter { get; }

	public TextBuffer Buffer { get; private set; }

	public TextSnapshot Snapshot { get; private set; }

	public float ScrollY { get; private set; }

	public void SetScrollY(float value) => ScrollY = Math.Max(0f, value);

	public bool ShowVerticalScrollbar { get; set; } = true;

	public float ScrollX { get; private set; }

	public int TabWidth { get; set; } = 4;

	public bool CaretVisible { get; set; } = true;

	public IFileDiff? Diff { get; set; }

	public float ScrollbarOffset { get; set; }

	public IReadOnlyList<GitChange> GitChanges() {
		if (Diff is not { } diff || diff.GetPath() != Path) return [];

		if (_bufferTextOwner != Buffer) {
			_bufferTextOwner = Buffer;
			_bufferText = Buffer.GetText;
		}

		diff.Sync(Buffer.Version, _bufferText!);
		return diff.GetChanges();
	}

	private Func<string>? _bufferText;
	private TextBuffer? _bufferTextOwner;

	public void ResetBlink() {
		CaretVisible = true;
		_caretSince = System.Diagnostics.Stopwatch.GetTimestamp();
	}

	private long _caretSince = System.Diagnostics.Stopwatch.GetTimestamp();
	private long _caretMoveSince;
	private bool _caretPlaced;
	private (float X, float Y) _caretFrom;
	private (float X, float Y) _caretTarget;
	private int _drawnCaretStep;
	private bool _drawnCaretMoving;
	private PixelRect _drawnCaret;

	public PixelRect HideCaret() {
		if (!CaretVisible) return PixelRect.Empty;

		CaretVisible = false;
		return _drawnCaret;
	}

	private static int CaretStep(float phase, float lineHeight) => EditorCaret.Blinking == "expand" ? (int)MathF.Round(phase * lineHeight / 2f) : (int)MathF.Round(phase * 32f);

	public PixelRect TickCaret(ITextFont font) {
		if (!CaretVisible) ResetBlink();
		if (!_rendered) return PixelRect.Empty;
		if (!_drawnCaretMoving && CaretStep(EditorCaret.Phase(_caretSince), font.GetLineHeight()) == _drawnCaretStep) return PixelRect.Empty;

		(float x, float y) = CaretPosition();
		float originX = _renderedX + GutterWidth(font) + TextPaddingLeft - ScrollX;
		PixelRect next = PixelRect.Around(originX + x - 2f, _renderedY + y - ScrollY - 1f, EditorCaret.WidthInPixels(font.GetCellWidth(), Scale) + 4f, font.GetLineHeight() + 2f);
		return next.Union(_drawnCaret).Intersect(PixelRect.Around(_renderedX, _renderedY, _renderedWidth, _renderedHeight));
	}

	private (float X, float Y) CaretPosition() {
		float progress = EditorCaret.Smooth ? EditorCaret.MoveProgress(_caretMoveSince) : 1f;
		return progress >= 1f ? _caretTarget : (float.Lerp(_caretFrom.X, _caretTarget.X, progress), float.Lerp(_caretFrom.Y, _caretTarget.Y, progress));
	}

	public int CaretOffset { get; private set; }

	public int SelectionAnchor { get; private set; }

	public bool HasSelection => CaretOffset != SelectionAnchor;

	public TextSpan Selection => TextSpan.FromBounds(
		Math.Min(CaretOffset, SelectionAnchor),
		Math.Max(CaretOffset, SelectionAnchor));

	public int CaretLine => Snapshot.GetLineAt(CaretOffset);

	public int CaretColumn => CaretOffset - Snapshot.GetLineStartOffset(CaretLine);

	public void SetBuffer(TextBuffer buffer) {
		Buffer.Changed -= OnBufferChanged;
		Buffer = buffer;
		buffer.CursorState = CurrentSelection;
		buffer.Changed += OnBufferChanged;
		_zones.Clear();
		_foldZones.Clear();
		_layoutDirty = true;
		_hiddenZones = 0;

		if (Folding is not null) Folding = new FoldingModel();

		_lensRows.Clear();
		Snapshot = buffer.CreateSnapshot();
		Highlighter.InvalidateFrom(0);
		ScrollY = 0;
		ScrollX = 0;
		CaretOffset = 0;
		SelectionAnchor = 0;
		_desiredColumn = -1;
		_contentWidth = 0f;
	}

	private void SyncSnapshot(int changedOffset) {
		if (Snapshot.Version == Buffer.Version) return;

		Snapshot = Buffer.CreateSnapshot();
		Highlighter.InvalidateFrom(Snapshot.GetLineAt(Math.Clamp(changedOffset, 0, Snapshot.Length)));
	}

	public void ExternalEdit(int changedOffset) {
		SyncSnapshot(changedOffset);

		CaretOffset = Math.Clamp(CaretOffset, 0, Snapshot.Length);
		SelectionAnchor = Math.Clamp(SelectionAnchor, 0, Snapshot.Length);
		_desiredColumn = -1;
	}

	#region Caret movement

	public int GetSelectionAnchor() => SelectionAnchor;

	public void Select(int anchor, int caret) {
		SelectionAnchor = Math.Clamp(anchor, 0, Snapshot.Length);
		CaretOffset = Math.Clamp(caret, 0, Snapshot.Length);
		_desiredColumn = -1;
		ResetBlink();
	}

	public void MoveTo(int offset, bool extend) {
		CaretOffset = Math.Clamp(offset, 0, Snapshot.Length);
		if (!extend) SelectionAnchor = CaretOffset;

		_desiredColumn = -1;
		PruneAutoClosed();
		ResetBlink();
	}

	public void MoveHorizontal(int delta, bool extend) {
		if (!extend && HasSelection) {
			TextSpan selection = Selection;
			MoveTo(delta < 0 ? selection.Start : selection.End, extend: false);
			return;
		}

		int target = CaretOffset + delta;

		if (delta > 0 && target < Snapshot.Length && Snapshot[target] == '\n' && Snapshot[target - 1] == '\r') {
			target++;
		}
		else if (delta < 0 && target > 0 && Snapshot[target] == '\n' && Snapshot[target - 1] == '\r') target--;

		if (target > 0 && target < Snapshot.Length && char.IsLowSurrogate(Snapshot[target]) && char.IsHighSurrogate(Snapshot[target - 1])) target += delta > 0 ? 1 : -1;

		MoveTo(SkipHidden(target, delta), extend);
	}

	public void MoveVertical(int deltaLines, bool extend) {
		int line = CaretLine;

		if (deltaLines < 0 ? line == 0 : line == Snapshot.LineCount - 1) {
			CaretOffset = deltaLines < 0 ? 0 : Snapshot.Length;
			if (!extend) SelectionAnchor = CaretOffset;

			_desiredColumn = -1;
			PruneAutoClosed();
			return;
		}

		int column = _desiredColumn >= 0 ? _desiredColumn : VisualColumnAt(line, CaretOffset);

		int targetLine = _hiddenZones == 0 ? Math.Clamp(line + deltaLines, 0, Snapshot.LineCount - 1) : ModelLine(Math.Clamp(ViewLine(line) + deltaLines, 0, ViewLine(Snapshot.LineCount - 1)));
		int offset = OffsetForVisualColumn(targetLine, column);

		CaretOffset = Math.Clamp(offset, 0, Snapshot.Length);
		if (!extend) SelectionAnchor = CaretOffset;

		_desiredColumn = column;
	}

	public void MoveToLineStart(bool extend) {
		int line = CaretLine;
		int start = Snapshot.GetLineStartOffset(line);

		int firstText = start;
		TextSpan span = Snapshot.GetLineSpan(line);
		while (firstText < span.End && (Snapshot[firstText] == ' ' || Snapshot[firstText] == '\t')) firstText++;

		MoveTo(CaretOffset == firstText ? start : firstText, extend);
	}

	public void MoveToLineEnd(bool extend) => MoveTo(Snapshot.GetLineSpan(CaretLine).End, extend);

	public void MoveToDocumentStart(bool extend) => MoveTo(0, extend);

	public void MoveToDocumentEnd(bool extend) => MoveTo(Snapshot.Length, extend);

	public void MoveWord(int direction, bool extend) {
		int offset = CaretOffset;

		if (direction > 0) {
			while (offset < Snapshot.Length && !IsWordCharacter(Snapshot[offset])) offset++;

			while (offset < Snapshot.Length && IsWordCharacter(Snapshot[offset])) offset++;
		}
		else {
			while (offset > 0 && !IsWordCharacter(Snapshot[offset - 1])) offset--;

			while (offset > 0 && IsWordCharacter(Snapshot[offset - 1])) offset--;
		}

		MoveTo(SkipHidden(offset, direction), extend);
	}

	public void SelectWordAt(int offset) {
		offset = Math.Clamp(offset, 0, Snapshot.Length);

		TextSpan line = Snapshot.GetLineSpan(Snapshot.GetLineAt(offset));

		if (line.Length == 0) {
			MoveTo(offset, extend: false);
			return;
		}

		(int start, int end) = Forge.Common.UI.WordRange.At(Snapshot.GetText(line).AsSpan(), offset - line.Start, Forge.Common.UI.WordRange.EditorSeparators);
		SelectionAnchor = line.Start + start;
		CaretOffset = line.Start + end;
		_desiredColumn = -1;
	}

	public void SelectLineAt(int offset) {
		int line = Snapshot.GetLineAt(Math.Clamp(offset, 0, Snapshot.Length));

		SelectionAnchor = Snapshot.GetLineStartOffset(line);
		CaretOffset = line + 1 < Snapshot.LineCount
			? Snapshot.GetLineStartOffset(line + 1)
			: Snapshot.GetLineSpan(line).End;

		_desiredColumn = -1;
	}

	public void SelectAll() {
		SelectionAnchor = 0;
		CaretOffset = Snapshot.Length;
		_desiredColumn = -1;
	}

	private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '_';

	#endregion

	#region Editing

	public void InsertText(ReadOnlySpan<char> text) => InsertText(text.Length > 1 && text.ContainsAny('\r', '\n') ? Buffer.LineEnding.Normalize(text.ToString()) : text, text.Length == 1 && !HasSelection ? Buffer.TypingKindFor(text[0]) : TextBuffer.EditKind.Other);

	private void InsertText(ReadOnlySpan<char> text, TextBuffer.EditKind kind) {
		if (text.IsEmpty) return;

		bool tracks = !HasSelection && !text.Contains('\n');
		if (!tracks) _autoClosed.Clear();

		Buffer.SetEditKind(kind);

		Buffer.BeginEdit();
		int at = DeleteSelectionCore();
		Buffer.Insert(at, text);
		Buffer.EndEdit();

		if (tracks) ShiftAutoClosed(at, text.Length);

		SyncSnapshot(at);
		MoveTo(at + text.Length, extend: false);
	}

	public void InsertNewLine() {
		Buffer.PushStackElement();

		if (HasSelection) DeleteSelection();

		TextSpan span = Snapshot.GetLineSpan(CaretLine);

		string before = Buffer.GetText(span.Start, CaretOffset - span.Start);
		string after = Buffer.GetText(CaretOffset, span.End - CaretOffset);
		string newline = Buffer.LineEnding.ToSpan().ToString();

		string indent = before[..(before.Length - before.TrimStart(' ', '\t').Length)];
		string trimmed = before.TrimEnd();

		if (trimmed.TrimStart().StartsWith("///", StringComparison.Ordinal)) {
			InsertText(newline + indent + "/// ", TextBuffer.EditKind.TypingOther);
			return;
		}

		if ((trimmed.TrimStart().StartsWith("//", StringComparison.Ordinal) ||
				trimmed.Contains(" // ", StringComparison.Ordinal)) &&
			after.Trim().Length > 0) {
			InsertText(newline + indent + "// ", TextBuffer.EditKind.TypingOther);
			return;
		}

		bool opens = trimmed.Length > 0 && trimmed[^1] is '{' or '[' or '(';
		bool closesNext = after.TrimStart() is { Length: > 0 } rest && rest[0] is '}' or ']' or ')';

		if (opens && closesNext) {
			string inner = indent + IndentUnit(indent);

			InsertText(newline + inner + newline + indent, TextBuffer.EditKind.TypingOther);
			MoveTo(CaretOffset - newline.Length - indent.Length, extend: false);
			return;
		}

		InsertText(newline + indent + (opens ? IndentUnit(indent) : string.Empty), TextBuffer.EditKind.TypingOther);
	}

	private string IndentUnit(string indent) =>
		indent.Length > 0 && indent[^1] == ' ' ? new string(' ', TabWidth) : "\t";

	public void InsertTab() => InsertText("\t");

	#region Auto-closing pairs

	private static readonly (char Open, char Close)[] AutoClosingPairs =
		[('{', '}'), ('[', ']'), ('(', ')'), ('\'', '\''), ('"', '"')];

	private const string AutoCloseBeforeBrackets = "'\"`;:.,=}])> \n\t";

	private const string AutoCloseBeforeQuotes = ";:.,=}])> \n\t";

	private readonly List<(int Open, int Close)> _autoClosed = [];

	private void ShiftAutoClosed(int at, int delta) {
		int removedEnd = at - delta;

		for (int i = _autoClosed.Count - 1; i >= 0; i--) {
			(int open, int close) = _autoClosed[i];

			if (delta < 0 && (open >= at && open < removedEnd || close >= at && close < removedEnd)) {
				_autoClosed.RemoveAt(i);
				continue;
			}

			int shift = delta < 0 ? removedEnd : at;
			_autoClosed[i] = (open >= shift ? open + delta : open, close >= shift ? close + delta : close);
		}
	}

	private int AutoClosedAt(int close, char character) {
		for (int i = 0; i < _autoClosed.Count; i++) {
			(int open, int end) = _autoClosed[i];

			if (end != close || close >= Snapshot.Length || Snapshot[close] != character || open >= close || CaretOffset <= open) continue;

			char opener = Snapshot[open];
			if (Array.Exists(AutoClosingPairs, p => p.Open == opener && p.Close == character)) return i;
		}

		return -1;
	}

	private void PruneAutoClosed() => _autoClosed.RemoveAll(e => CaretOffset <= e.Open || CaretOffset > e.Close || e.Close >= Snapshot.Length);

	public bool TryAutoClose(char character) {
		if (HasSelection && Array.FindIndex(AutoClosingPairs, p => p.Open == character) is >= 0 and int surround) {
			TextSpan selection = Selection;
			string text = Buffer.GetText(selection);

			Buffer.SetEditKind(TextBuffer.EditKind.Other);
			Buffer.BeginEdit();
			Buffer.Replace(selection.Start, selection.Length,
				character + text + AutoClosingPairs[surround].Close);

			Buffer.EndEdit();
			SyncSnapshot(selection.Start);

			SelectionAnchor = selection.Start + 1;
			CaretOffset = selection.Start + 1 + text.Length;
			_desiredColumn = -1;

			return true;
		}

		if (HasSelection) return false;

		char afterCaret = CaretOffset < Snapshot.Length ? Snapshot[CaretOffset] : '\0';

		if (afterCaret == character && AutoClosedAt(CaretOffset, character) is >= 0 and int tracked) {
			bool escaped = character is '\'' or '"' && CaretOffset > 0 && Snapshot[CaretOffset - 1] == '\\';

			if (!escaped) {
				_autoClosed.RemoveAt(tracked);
				MoveTo(CaretOffset + 1, extend: false);
				return true;
			}
		}

		int pair = Array.FindIndex(AutoClosingPairs, p => p.Open == character);

		if (pair < 0) return false;

		char close = AutoClosingPairs[pair].Close;
		bool isQuote = character is '\'' or '"';

		if (afterCaret != '\0') {
			string allowed = isQuote ? AutoCloseBeforeQuotes : AutoCloseBeforeBrackets;

			bool beforeClosingBrace = Array.Exists(AutoClosingPairs, p => p.Close == afterCaret) &&
				!Array.Exists(AutoClosingPairs, p => p.Open == afterCaret);

			if (!beforeClosingBrace && allowed.IndexOf(afterCaret) < 0) return false;
		}

		if (isQuote && CaretOffset > 0 && IsWordCharacter(Snapshot[CaretOffset - 1])) return false;

		int at = CaretOffset;

		Buffer.PushStackElement();
		Buffer.SetEditKind(TextBuffer.EditKind.TypingOther);
		Buffer.BeginEdit();
		Buffer.Insert(at, [character, close]);
		Buffer.EndEdit();

		ShiftAutoClosed(at, 2);
		SyncSnapshot(at);
		MoveTo(at + 1, extend: false);

		_autoClosed.Add((at, at + 1));

		return true;
	}

	public void ForgetAutoClosed() => _autoClosed.Clear();

	#endregion

	public void Backspace() {
		if (DeleteSelectedMatches()) return;

		if (HasSelection) {
			DeleteSelection();
			return;
		}

		if (CaretOffset == 0) return;

		Buffer.SetEditKind(TextBuffer.EditKind.DeletingLeft);

		if (CaretOffset < Snapshot.Length && AutoClosedAt(CaretOffset, Snapshot[CaretOffset]) is >= 0 and int tracked && _autoClosed[tracked].Open == CaretOffset - 1) {
			int pairStart = CaretOffset - 1;

			Buffer.BeginEdit();
			Buffer.Delete(pairStart, 2);
			Buffer.EndEdit();

			ShiftAutoClosed(pairStart, -2);
			SyncSnapshot(pairStart);
			MoveTo(pairStart, extend: false);
			return;
		}

		int start = CaretOffset - 1;
		if (start > 0 && Snapshot[start] == '\n' && Snapshot[start - 1] == '\r') start--;
		else if (start > 0 && char.IsLowSurrogate(Snapshot[start]) && char.IsHighSurrogate(Snapshot[start - 1])) start--;

		ShiftAutoClosed(start, start - CaretOffset);
		Buffer.Delete(start, CaretOffset - start);
		SyncSnapshot(start);
		MoveTo(start, extend: false);
	}

	public void DeleteForward() {
		if (DeleteSelectedMatches()) return;

		if (HasSelection) {
			DeleteSelection();
			return;
		}

		if (CaretOffset >= Snapshot.Length) return;

		Buffer.SetEditKind(TextBuffer.EditKind.DeletingRight);

		int end = CaretOffset + 1;
		if (Snapshot[CaretOffset] == '\r' && end < Snapshot.Length && Snapshot[end] == '\n') end++;
		else if (char.IsHighSurrogate(Snapshot[CaretOffset]) && end < Snapshot.Length && char.IsLowSurrogate(Snapshot[end])) end++;

		ShiftAutoClosed(CaretOffset, CaretOffset - end);
		Buffer.Delete(CaretOffset, end - CaretOffset);
		SyncSnapshot(CaretOffset);
		MoveTo(CaretOffset, extend: false);
	}

	public void DeleteSelection() {
		if (!HasSelection) return;

		int at = DeleteSelectionCore();
		SyncSnapshot(at);
		MoveTo(at, extend: false);
	}

	private int DeleteSelectionCore() {
		if (!HasSelection) return CaretOffset;

		TextSpan selection = Selection;
		Buffer.Delete(selection.Start, selection.Length);
		return selection.Start;
	}

	public void DeleteWord(int direction) {
		if (HasSelection) {
			DeleteSelection();
			return;
		}

		int offset = CaretOffset;

		if (direction > 0) {
			while (offset < Snapshot.Length && !IsWordCharacter(Snapshot[offset]) &&
				Snapshot[offset] is not ('\n' or '\r')) offset++;

			while (offset < Snapshot.Length && IsWordCharacter(Snapshot[offset])) offset++;

			if (offset == CaretOffset && offset < Snapshot.Length) {
				DeleteForward();
				return;
			}

			Buffer.Delete(CaretOffset, offset - CaretOffset);
			SyncSnapshot(CaretOffset);
			MoveTo(CaretOffset, extend: false);
			return;
		}

		while (offset > 0 && !IsWordCharacter(Snapshot[offset - 1]) &&
			Snapshot[offset - 1] is not ('\n' or '\r')) offset--;

		while (offset > 0 && IsWordCharacter(Snapshot[offset - 1])) offset--;

		if (offset == CaretOffset) {
			Backspace();
			return;
		}

		Buffer.Delete(offset, CaretOffset - offset);
		SyncSnapshot(offset);
		MoveTo(offset, extend: false);
	}

	public void DeleteLines() {
		(int first, int last) = SelectedLines();

		int start = Snapshot.GetLineStartOffset(first);
		int end = last + 1 < Snapshot.LineCount
			? Snapshot.GetLineStartOffset(last + 1)
			: Snapshot.GetLineSpan(last).End;

		if (end == start && start > 0) start = Snapshot.GetLineSpan(first - 1).End;

		Buffer.BeginEdit();
		Buffer.Delete(start, end - start);
		Buffer.EndEdit();

		SyncSnapshot(start);
		MoveTo(Math.Min(start, Snapshot.Length), extend: false);
	}

	public void MoveLines(int direction) {
		(int first, int last) = SelectedLines();

		int target = direction < 0 ? first - 1 : last + 1;

		if (target < 0 || target >= Snapshot.LineCount) return;

		int blockStart = Snapshot.GetLineStartOffset(Math.Min(first, target));
		int blockEnd = Snapshot.GetLineSpan(Math.Max(last, target)).End;

		string moving = Buffer.GetText(Snapshot.GetLineStartOffset(first),
			Snapshot.GetLineSpan(last).End - Snapshot.GetLineStartOffset(first));

		string other = Buffer.GetText(Snapshot.GetLineStartOffset(target),
			Snapshot.GetLineSpan(target).End - Snapshot.GetLineStartOffset(target));

		string separator = Buffer.LineEnding.ToSpan().ToString();

		string replacement = direction < 0
			? moving + separator + other
			: other + separator + moving;

		int caretOffsetInLine = CaretOffset - Snapshot.GetLineStartOffset(CaretLine);
		int caretLineWithinBlock = CaretLine - first;

		Buffer.BeginEdit();
		Buffer.Replace(blockStart, blockEnd - blockStart, replacement);
		Buffer.EndEdit();

		SyncSnapshot(blockStart);

		int movedFirst = direction < 0 ? first - 1 : first + 1;
		int caretLine = Math.Clamp(movedFirst + caretLineWithinBlock, 0, Snapshot.LineCount - 1);
		TextSpan caretSpan = Snapshot.GetLineSpan(caretLine);

		int anchorLine = Math.Clamp(movedFirst, 0, Snapshot.LineCount - 1);
		int movedLast = Math.Clamp(movedFirst + (last - first), 0, Snapshot.LineCount - 1);

		if (first != last) {
			SelectionAnchor = Snapshot.GetLineStartOffset(anchorLine);
			CaretOffset = Snapshot.GetLineSpan(movedLast).End;
			_desiredColumn = -1;
			return;
		}

		MoveTo(Math.Min(caretSpan.Start + caretOffsetInLine, caretSpan.End), extend: false);
	}

	public void CopyLines(int direction) {
		(int first, int last) = SelectedLines();

		int start = Snapshot.GetLineStartOffset(first);
		int end = Snapshot.GetLineSpan(last).End;

		string text = Buffer.GetText(start, end - start);
		string separator = Buffer.LineEnding.ToSpan().ToString();

		Buffer.BeginEdit();
		Buffer.Insert(direction < 0 ? start : end, direction < 0 ? text + separator : separator + text);
		Buffer.EndEdit();

		SyncSnapshot(start);

		int lines = last - first + 1;
		int caretLine = Math.Clamp(CaretLine + (direction < 0 ? 0 : lines), 0, Snapshot.LineCount - 1);

		TextSpan span = Snapshot.GetLineSpan(caretLine);
		MoveTo(Math.Min(span.Start + CaretColumn, span.End), extend: false);
	}

	public void IndentLines(int direction) {
		(int first, int last) = SelectedLines();

		int start = Snapshot.GetLineStartOffset(first);
		int end = Snapshot.GetLineSpan(last).End;

		string text = Buffer.GetText(start, end - start);
		string separator = Buffer.LineEnding.ToSpan().ToString();

		string[] lines = text.Split('\n');
		System.Text.StringBuilder builder = new(text.Length + lines.Length);

		for (int i = 0; i < lines.Length; i++) {
			string line = lines[i].TrimEnd('\r');

			if (direction > 0) builder.Append(line.Length == 0 ? line : "\t" + line);
			else if (line.StartsWith('\t')) builder.Append(line[1..]);
			else {
				int spaces = 0;

				while (spaces < line.Length && spaces < TabWidth && line[spaces] == ' ') spaces++;

				builder.Append(line[spaces..]);
			}

			if (i < lines.Length - 1) builder.Append(separator);
		}

		Buffer.BeginEdit();
		Buffer.Replace(start, end - start, builder.ToString());
		Buffer.EndEdit();

		SyncSnapshot(start);

		SelectionAnchor = Snapshot.GetLineStartOffset(Math.Clamp(first, 0, Snapshot.LineCount - 1));
		CaretOffset = Snapshot.GetLineSpan(Math.Clamp(last, 0, Snapshot.LineCount - 1)).End;
		_desiredColumn = -1;
	}

	public void ToggleLineComment(string marker = "//") {
		(int first, int last) = SelectedLines();

		int start = Snapshot.GetLineStartOffset(first);
		int end = Snapshot.GetLineSpan(last).End;

		string text = Buffer.GetText(start, end - start);
		string separator = Buffer.LineEnding.ToSpan().ToString();
		string[] lines = text.Split('\n');

		bool allCommented = true;
		int indent = int.MaxValue;

		foreach (string raw in lines) {
			string line = raw.TrimEnd('\r');

			if (line.Trim().Length == 0) continue;

			if (!line.TrimStart().StartsWith(marker, StringComparison.Ordinal)) allCommented = false;

			indent = Math.Min(indent, line.Length - line.TrimStart().Length);
		}

		if (indent == int.MaxValue) indent = 0;

		System.Text.StringBuilder builder = new(text.Length + (lines.Length * 3));

		for (int i = 0; i < lines.Length; i++) {
			string line = lines[i].TrimEnd('\r');

			if (line.Trim().Length == 0) builder.Append(line);
			else if (allCommented) {
				int at = line.IndexOf(marker, StringComparison.Ordinal);

				int after = at + marker.Length;

				if (after < line.Length && line[after] == ' ') after++;

				builder.Append(line[..at]).Append(line[after..]);
			}
			else {
				builder.Append(line[..Math.Min(indent, line.Length)])
					.Append(marker)
					.Append(' ')
					.Append(line[Math.Min(indent, line.Length)..]);
			}

			if (i < lines.Length - 1) builder.Append(separator);
		}

		Buffer.BeginEdit();
		Buffer.Replace(start, end - start, builder.ToString());
		Buffer.EndEdit();

		SyncSnapshot(start);

		if (first != last) {
			SelectionAnchor = Snapshot.GetLineStartOffset(first);
			CaretOffset = Snapshot.GetLineSpan(Math.Clamp(last, 0, Snapshot.LineCount - 1)).End;
			_desiredColumn = -1;
			return;
		}

		TextSpan span = Snapshot.GetLineSpan(Math.Clamp(first, 0, Snapshot.LineCount - 1));
		MoveTo(Math.Min(span.Start + CaretColumn, span.End), extend: false);
	}

	public void InsertLine(int direction) {
		int line = CaretLine;
		TextSpan span = Snapshot.GetLineSpan(line);

		string current = Buffer.GetText(span.Start, span.Length);
		string indent = current[..(current.Length - current.TrimStart(' ', '\t').Length)];
		string separator = Buffer.LineEnding.ToSpan().ToString();

		int at = direction < 0 ? span.Start : span.End;
		string inserted = direction < 0 ? indent + separator : separator + indent;

		Buffer.BeginEdit();
		Buffer.Insert(at, inserted);
		Buffer.EndEdit();

		SyncSnapshot(at);
		MoveTo(direction < 0 ? at + indent.Length : at + inserted.Length, extend: false);
	}

	public void SelectLine() {
		(int first, int last) = SelectedLines();

		int end = last + 1 < Snapshot.LineCount
			? Snapshot.GetLineStartOffset(last + 1)
			: Snapshot.GetLineSpan(last).End;

		SelectionAnchor = Snapshot.GetLineStartOffset(first);
		CaretOffset = end;
		_desiredColumn = -1;
	}

	private (int First, int Last) SelectedLines() {
		if (!HasSelection) return (CaretLine, CaretLine);

		TextSpan selection = Selection;
		int first = Snapshot.GetLineAt(selection.Start);
		int last = Snapshot.GetLineAt(selection.End);

		if (last > first && selection.End == Snapshot.GetLineStartOffset(last)) last--;

		return (first, last);
	}

	public string GetSelectedText() => HasSelection ? Buffer.GetText(Selection) : string.Empty;

	public ReadOnlySpan<FindMatch> SelectedMatches => _selectedMatches.Length > 0 && _selectedMatchesVersion == Buffer.Version && _selectedMatchesPrimary == Selection ? _selectedMatches : [];

	public void SelectMatches(ReadOnlySpan<FindMatch> matches) {
		if (matches.IsEmpty) return;

		TextSpan selection = Selection;
		int primary = Math.Max(0, matches.IndexOf(new FindMatch(selection.Start, selection.Length)));
		MoveTo(matches[primary].Start, extend: false);
		MoveTo(matches[primary].Start + matches[primary].Length, extend: true);
		_selectedMatches = matches.ToArray();
		_selectedMatchesVersion = Buffer.Version;
		_selectedMatchesPrimary = Selection;
	}

	private bool DeleteSelectedMatches() {
		ReadOnlySpan<FindMatch> matches = SelectedMatches;

		if (matches.Length < 2) return false;

		int at = matches[0].Start;
		PushUndoStop();
		Buffer.BeginEdit();

		for (int i = matches.Length - 1; i >= 0; i--) Buffer.Delete(matches[i].Start, matches[i].Length);

		Buffer.EndEdit();
		_selectedMatches = [];
		ExternalEdit(at);
		PushUndoStop();
		return true;
	}

	private string CopySelectedMatches(ReadOnlySpan<FindMatch> matches) {
		StringBuilder text = new();

		foreach (FindMatch match in matches) {
			if (text.Length > 0) text.Append(Buffer.LineEnding.ToSpan());

			text.Append(Buffer.GetText(match.Start, match.Length));
		}

		return text.ToString();
	}

	public string CopyText() {
		if (SelectedMatches is { Length: > 1 } matches) return CopySelectedMatches(matches);

		if (HasSelection) return Buffer.GetText(Selection);

		TextSpan span = Snapshot.GetLineSpan(CaretLine);
		return Buffer.GetText(span.Start, span.Length) + Buffer.LineEnding.ToSpan().ToString();
	}

	public void Cut() {
		if (DeleteSelectedMatches()) return;

		if (HasSelection) {
			DeleteSelection();
			return;
		}

		DeleteLines();
	}

	public void SelectNextOccurrence() {
		if (!HasSelection) {
			SelectWordAt(CaretOffset);
			return;
		}

		string word = GetSelectedText();

		if (word.Length == 0 || word.Contains('\n')) return;

		string text = Buffer.GetText(0, Snapshot.Length);
		int from = Math.Max(Selection.Start + 1, 0);

		int found = text.IndexOf(word, Math.Min(from, text.Length), StringComparison.Ordinal);

		if (found < 0) found = text.IndexOf(word, StringComparison.Ordinal);

		if (found < 0) return;

		SelectionAnchor = found;
		CaretOffset = found + word.Length;
		_desiredColumn = -1;
	}

	public void GoToMatchingBracket() {
		const string open = "([{";
		const string close = ")]}";

		int at = CaretOffset;

		if (at >= Snapshot.Length || (open.IndexOf(Snapshot[at]) < 0 && close.IndexOf(Snapshot[at]) < 0)) at--;

		if (at < 0 || at >= Snapshot.Length) return;

		char bracket = Snapshot[at];
		int opening = open.IndexOf(bracket);
		int closing = close.IndexOf(bracket);

		if (opening >= 0) {
			char wanted = close[opening];
			int depth = 0;

			for (int i = at; i < Snapshot.Length; i++) {
				if (Snapshot[i] == bracket) depth++;
				else if (Snapshot[i] == wanted && --depth == 0) {
					MoveTo(i, extend: false);
					return;
				}
			}
		}
		else if (closing >= 0) {
			char wanted = open[closing];
			int depth = 0;

			for (int i = at; i >= 0; i--) {
				if (Snapshot[i] == bracket) depth++;
				else if (Snapshot[i] == wanted && --depth == 0) {
					MoveTo(i, extend: false);
					return;
				}
			}
		}
	}

	public void Undo() {
		if (!Buffer.Undo(out TextBuffer.Selection restore, out int caret)) return;

		Restore(restore, caret);
	}

	public void Redo() {
		if (!Buffer.Redo(out TextBuffer.Selection restore, out int caret)) return;

		Restore(restore, caret);
	}

	private void Restore(TextBuffer.Selection restore, int caret) {
		SyncSnapshot(caret < 0 ? 0 : caret);

		if (restore.IsSet) {
			MoveTo(restore.Anchor, extend: false);
			MoveTo(restore.Caret, extend: true);
			return;
		}

		MoveTo(caret < 0 ? Math.Min(CaretOffset, Snapshot.Length) : caret, extend: false);
	}

	#endregion

	#region Scrolling

	public void ScrollByLines(float lines, float lineHeight, float viewportHeight) {
		ScrollY += lines * lineHeight;
		ClampScroll(lineHeight, viewportHeight);
	}

	public void ScrollByWheel(int wheelDelta, float lineHeight, float viewportHeight) {
		ScrollByLines(-(wheelDelta / 120f) * LinesPerWheelNotch, lineHeight, viewportHeight);
	}

	public void ScrollByColumns(float columns, float cellWidth) {
		ScrollX += columns * cellWidth;
		ClampScrollX();
	}

	public void ScrollByHorizontalWheel(int wheelDelta, float cellWidth) {
		ScrollByColumns((wheelDelta / 120f) * ColumnsPerWheelNotch, cellWidth);
	}

	private void ClampScrollX() {
		float maxScroll = Math.Max(0f, _contentWidth - _textAreaWidth);
		ScrollX = Math.Clamp(ScrollX, 0f, maxScroll);
	}

	private void ClampScroll(float lineHeight, float viewportHeight) {
		float maxScroll = Math.Max(0f, ScrollHeight(lineHeight, viewportHeight) - viewportHeight);
		ScrollY = Math.Clamp(ScrollY, 0f, maxScroll);
	}

	public void RestoreViewState(int anchor, int caret, float scrollTop) {
		SelectionAnchor = Math.Clamp(anchor, 0, Snapshot.Length);
		CaretOffset = Math.Clamp(caret, 0, Snapshot.Length);
		ScrollY = Math.Max(0f, scrollTop);
		_desiredColumn = -1;
	}

	public int? CenterLineOnNextRender { get; set; }

	public void RevealLineInCenter(int line, float lineHeight, float viewportHeight) {
		RevealFolded();
		ScrollY = TopOf(line, lineHeight) - ((viewportHeight - lineHeight) / 2f);
		ClampScroll(lineHeight, viewportHeight);
	}

	public void RevealLineInCenterIfOutsideViewport(int line, float lineHeight, float viewportHeight) {
		RevealFolded();
		float top = TopOf(line, lineHeight);

		if (top >= ScrollY && top + lineHeight <= ScrollY + viewportHeight) return;

		ScrollY = top - ((viewportHeight - lineHeight) / 2f);
		ClampScroll(lineHeight, viewportHeight);
	}

	public void EnsureCaretVisible(ITextFont font, float viewportWidth, float viewportHeight) {
		RevealFolded();

		float lineHeight = font.GetLineHeight();
		float caretTop = TopOf(CaretLine, lineHeight);

		float covered = EnclosingScopes(CaretLine) * lineHeight;

		if (caretTop < ScrollY + covered) ScrollY = caretTop - covered;
		else if (caretTop + lineHeight > ScrollY + viewportHeight) {
			ScrollY = caretTop + lineHeight - viewportHeight;
		}

		ClampScroll(lineHeight, viewportHeight);

		float textWidth = Math.Max(0f, viewportWidth - GutterWidth(font) - TextPaddingLeft);
		float caretX = VisualColumnAt(CaretLine, CaretOffset) * font.GetCellWidth();
		float caretWidth = EditorCaret.WidthInPixels(font.GetCellWidth(), Scale);

		if (caretX < ScrollX) ScrollX = caretX;
		else if (caretX + caretWidth > ScrollX + textWidth) ScrollX = caretX + caretWidth - textWidth;

		ScrollX = Math.Max(0f, ScrollX);
	}

	#endregion

	#region Coordinate mapping

	public float GutterWidth(ITextFont font) {
		int digits = Math.Max(2, DigitCount(Snapshot.LineCount));
		return GlyphMarginWidth + GutterPaddingLeft + (digits * font.GetCellWidth()) + GutterRight;
	}

	public int OffsetFromPoint(ITextFont font, float x, float y, float viewportX, float viewportY) {
		int line = LineAtY(y - viewportY + ScrollY, font.GetLineHeight());

		float textLeft = viewportX + GutterWidth(font) + TextPaddingLeft - ScrollX;

		int column = Math.Max(0, (int)MathF.Round((x - textLeft) / font.GetCellWidth()));
		return OffsetForVisualColumn(line, column);
	}

	public (float X, float Y) PointForOffset(ITextFont font, int offset, float viewportX,
		float viewportY) {
		int line = Snapshot.GetLineAt(offset);

		return (viewportX + GutterWidth(font) + TextPaddingLeft - ScrollX +
				(VisualColumnAt(line, offset) * font.GetCellWidth()),
			viewportY + TopOf(line, font.GetLineHeight()) - ScrollY);
	}

	public PixelRect CaretRect(ITextFont font, float viewportX, float viewportY, float viewportWidth,
		float viewportHeight) {
		(float caretX, float caretY) = PointForOffset(font, CaretOffset, viewportX, viewportY);

		PixelRect caret = PixelRect.Around(caretX - 1f, caretY - 1f, EditorCaret.WidthInPixels(font.GetCellWidth(), Scale) + 2f, font.GetLineHeight() + 2f);

		return caret.Intersect(PixelRect.Around(viewportX, viewportY, viewportWidth, viewportHeight));
	}

	private bool _rendered;
	private float _renderedX;
	private float _renderedY;
	private float _renderedWidth;
	private float _renderedHeight;
	private float _renderedScrollX;
	private float _renderedScrollY;
	private int _renderedVersion;
	private int _renderedCaret;
	private int _renderedSelectionStart;
	private int _renderedSelectionEnd;

	public PixelRect PendingDamage(ITextFont font, float viewportX, float viewportY,
		float viewportWidth, float viewportHeight) {
		PixelRect viewport = PixelRect.Around(viewportX, viewportY, viewportWidth, viewportHeight);

		Occurrences.Update(Snapshot, Selection, FindSettings, RevealedQuery);

		if (!_rendered || _renderedOccurrences != Occurrences.Generation || _renderedSelectedMatches != SelectedMatches.Length || _renderedFolds != FoldGeneration ||
			_renderedX != viewportX || _renderedY != viewportY ||
			_renderedWidth != viewportWidth || _renderedHeight != viewportHeight ||
			_renderedScrollX != ScrollX || _renderedScrollY != ScrollY) return viewport;

		PixelRect damage = PixelRect.Empty;

		int caretLine = CaretLine;
		int previousCaretLine = Snapshot.GetLineAt(Math.Clamp(_renderedCaret, 0, Snapshot.Length));

		if (_renderedVersion != Buffer.Version) {
			int from = Math.Min(caretLine, previousCaretLine);
			damage = damage.Union(RowsFrom(font, from, viewportX, viewportY, viewportHeight));
		}
		else if (_renderedCaret != CaretOffset) {
			damage = damage.Union(RowRect(font, previousCaretLine, viewportX, viewportY, viewportWidth));
			damage = damage.Union(RowRect(font, caretLine, viewportX, viewportY, viewportWidth));
		}

		if (_renderedVersion != Buffer.Version || _renderedCaret != CaretOffset) damage = damage.Union(_drawnCaret);

		TextSpan selection = Selection;

		if (_renderedSelectionStart != selection.Start || _renderedSelectionEnd != selection.End) {
			int from = Math.Min(
				Snapshot.GetLineAt(Math.Clamp(Math.Min(_renderedSelectionStart, selection.Start), 0, Snapshot.Length)),
				caretLine);

			int to = Math.Max(
				Snapshot.GetLineAt(Math.Clamp(Math.Max(_renderedSelectionEnd, selection.End), 0, Snapshot.Length)),
				caretLine);

			damage = damage.Union(RowSpanRect(font, from, to, viewportX, viewportY, viewportWidth));
		}

		return damage.Intersect(viewport);
	}

	private void RecordRendered(float x, float y, float width, float height) {
		TextSpan selection = Selection;

		_rendered = true;
		_renderedOccurrences = Occurrences.Generation;
		_renderedSelectedMatches = SelectedMatches.Length;
		_renderedFolds = FoldGeneration;
		_renderedX = x;
		_renderedY = y;
		_renderedWidth = width;
		_renderedHeight = height;
		_renderedScrollX = ScrollX;
		_renderedScrollY = ScrollY;
		_renderedVersion = Buffer.Version;
		_renderedCaret = CaretOffset;
		_renderedSelectionStart = selection.Start;
		_renderedSelectionEnd = selection.End;
	}

	private PixelRect RowRect(ITextFont font, int line, float viewportX, float viewportY,
		float viewportWidth) =>
		RowSpanRect(font, line, line, viewportX, viewportY, viewportWidth);

	private PixelRect RowSpanRect(ITextFont font, int firstLine, int lastLine, float viewportX,
		float viewportY, float viewportWidth) {
		float lineHeight = font.GetLineHeight();
		float top = viewportY + TopOf(firstLine, lineHeight) - ScrollY;
		float bottom = viewportY + TopOf(lastLine, lineHeight) + lineHeight - ScrollY;

		return PixelRect.Around(viewportX, top, viewportWidth, bottom - top);
	}

	private PixelRect RowsFrom(ITextFont font, int line, float viewportX, float viewportY,
		float viewportHeight) {
		float top = viewportY + TopOf(line, font.GetLineHeight()) - ScrollY;

		return PixelRect.Around(viewportX, top, _renderedWidth,
			(viewportY + viewportHeight) - top);
	}

	public int VisualColumnAt(int line, int offset) {
		TextSpan span = Snapshot.GetLineSpan(line);
		int limit = Math.Clamp(offset, span.Start, span.End) - span.Start;
		if (limit <= 0) return 0;

		EnsureCapacity(ref _raw, span.Length);
		Snapshot.CopyTo(span.Start, span.Length, _raw);

		int column = 0;
		for (int i = 0; i < limit; i++) {
			column = _raw[i] == '\t' ? ((column / TabWidth) + 1) * TabWidth : column + 1;
		}

		return column;
	}

	public int OffsetForVisualColumn(int line, int visualColumn) {
		TextSpan span = Snapshot.GetLineSpan(line);
		if (span.Length == 0 || visualColumn <= 0) return span.Start;

		EnsureCapacity(ref _raw, span.Length);
		Snapshot.CopyTo(span.Start, span.Length, _raw);

		int column = 0;
		for (int i = 0; i < span.Length; i++) {
			if (column >= visualColumn) return span.Start + i;

			column = _raw[i] == '\t' ? ((column / TabWidth) + 1) * TabWidth : column + 1;
		}

		return span.End;
	}

	#endregion

	#region Rendering

	public Theming.Color Background { get; set; } = Theme.EditorBackground;

	public void Render(IPainter painter, float x, float y, float width, float height) {
		ITextFont font = painter.GetCode();
		float lineHeight = font.GetLineHeight();

		painter.FillRectangle(x, y, width, height, Background);

		float gutterWidth = GutterWidth(font);
		float textLeft = x + gutterWidth + TextPaddingLeft - ScrollX;
		float textAreaLeft = x + gutterWidth;
		float textAreaWidth = Math.Max(0f, width - gutterWidth);

		_textAreaWidth = Math.Max(0f, width - gutterWidth - TextPaddingLeft);
		LastLineHeight = lineHeight;
		LastViewportHeight = height;
		SyncDiff(lineHeight);
		ClampScroll(lineHeight, height);
		ClampScrollX();

		int firstLine = LineAtY(ScrollY, lineHeight);
		int lastLine = Math.Min(Snapshot.LineCount - 1, LineAtY(ScrollY + height, lineHeight) + 1);

		int caretLine = CaretLine;
		TextSpan selection = Selection;
		Occurrences.Update(Snapshot, selection, FindSettings, RevealedQuery);

		painter.PushClip(x, y, width, height);
		CaretMarker = null;

		for (int line = firstLine; line <= lastLine; line++) {
			float lineTop = y + TopOf(line, lineHeight) - ScrollY;

			if (!painter.NeedsPaint(x, lineTop, width, lineHeight) || IsHiddenLine(line)) continue;

			bool inserted = IsDiffInserted(line);

			if (inserted) painter.FillRectangle(x, lineTop, width, lineHeight, Theme.DiffInsertedLineBackground);

			bool marked = DiffMarks is { } marks && marks.Contains(line);

			if (marked) {
				painter.FillRectangle(x, lineTop, width, lineHeight, DiffMarks!.LineBackground);
				painter.DrawIcon(DiffMarks.Removed ? Codicon.Remove : Codicon.Add, x + gutterWidth - (GutterPaddingRight / 2f), lineTop + (lineHeight / 2f), 11f * Scale, Theme.EditorForeground.WithAlpha(0.7f));
			}

			if (line == caretLine && !HasSelection && !marked) {
				painter.FillRectangle(x + gutterWidth, lineTop, width - gutterWidth, lineHeight,
					inserted ? Theme.DiffInsertedTextBackground.Over(Theme.DiffInsertedLineBackground) : Theme.CurrentLineBackground);

				CaretMarker = (Math.Max(y, lineTop), Math.Min(y + height, lineTop + lineHeight));
			}

			if (LineBackgrounds is not null && LineBackgrounds.TryGetValue(line, out Color background)) painter.FillRectangle(x + gutterWidth, lineTop, width - gutterWidth, lineHeight, background);

			if (ProblemLenses is not null && ProblemLenses.TryGetValue(line, out ProblemLens lens)) painter.FillRectangle(x + gutterWidth, lineTop, width - gutterWidth, lineHeight, LensBackground(lens.Severity));

			bool folded = IsFolded(line);

			if (folded && HighlightFolds) painter.FillRectangle(x + gutterWidth, lineTop, width - gutterWidth, lineHeight, Theme.EditorFoldBackground);

			DrawExecutionLine(painter, line, x, lineTop, width, lineHeight);

			painter.PushClip(textAreaLeft, lineTop, textAreaWidth, lineHeight);

			if (marked) DrawDiffChars(painter, line, textLeft, lineTop, lineHeight);

			if (FindMatches is { Count: > 0 } || FindScope is not null) DrawFindMatches(painter, line, textLeft, lineTop, lineHeight);

			if (Occurrences.IsActive) DrawOccurrences(painter, line, selection, textLeft, lineTop, lineHeight);

			if (SelectedMatches is { Length: > 1 } selected) DrawSelectedMatches(painter, line, selected, textLeft, lineTop, lineHeight);

			if (HasSelection) DrawSelection(painter, line, selection, textLeft, lineTop, lineHeight);

			DrawDecorations(painter, line, textLeft, lineTop, lineHeight);
			DrawIndentGuides(painter, line, textLeft, lineTop, lineHeight, caretLine);
			DrawHoverHighlight(painter, line, textLeft, lineTop, lineHeight);

			if (Link is { } link && link.Line == line) DrawLinkedLine(painter, link, textLeft, lineTop, lineHeight, x + width);
			else DrawLineText(painter, line, textLeft, lineTop);

			DrawSquiggles(painter, line, textLeft, lineTop, lineHeight);

			float hintLeft = folded ? DrawFoldPlaceholder(painter, line, textLeft, lineTop, lineHeight) : DrawInlineValue(painter, line, textLeft, lineTop, lineHeight);
			float trailing = DrawLineHint(painter, line, hintLeft, textLeft, lineTop);
			trailing = DrawExecutionTiming(painter, line, trailing, lineTop);
			trailing = DrawProblemLens(painter, line, trailing, lineTop);

			if (line == caretLine) {
				_blameHit = null;

				if (BlameFor?.Invoke(line) is { Length: > 0 } blame) {
					float after = trailing;
					trailing = DrawBlame(painter, blame, trailing, lineTop);
					_blameHit = (line, PixelRect.Around(after, lineTop, trailing - after, lineHeight), ScrollX, ScrollY);
				}
			}

			GrowContentWidth(trailing - textLeft, painter.GetCode());

			painter.PopClip();

			DrawChangeMark(painter, line, x + gutterWidth, lineTop, lineHeight);
			DrawLineNumber(painter, line, caretLine, x, lineTop, gutterWidth);
			DrawFoldIcon(painter, line, x + gutterWidth, lineTop, lineHeight);
			DrawGlyphMargin(painter, line, x, lineTop, lineHeight);
			DrawLightbulb(painter, line, x, textLeft, lineTop, lineHeight);
		}

		DrawDiffZones(painter, x, y, width, height, textLeft, lineHeight);

		painter.PushClip(textAreaLeft, y, textAreaWidth, height);
		DrawCodeLenses(painter, y, textLeft, width, lineHeight);

		_drawnCaret = PixelRect.Empty;
		_drawnCaretMoving = false;

		if (CaretVisible) DrawCaret(painter, caretLine, firstLine, textLeft, y, lineHeight);

		painter.PopClip();

		ComputeSticky(lineHeight, height);
		DrawSticky(painter, x, y, width, gutterWidth, textLeft, lineHeight);

		painter.PopClip();

		painter.DrawVerticalLine(x + gutterWidth, y, y + height, Theme.ChromeBorder);

		if (ShowVerticalScrollbar) DrawScrollbar(painter, x, y, width, height, lineHeight);
		DrawHorizontalScrollbar(painter, x, y, width, height, gutterWidth);

		RecordRendered(x, y, width, height);
	}

	public IReadOnlyDictionary<int, string>? InlineValues { get; set; }

	public readonly record struct HoverRange(int Line, int StartColumn, int EndColumn);

	public HoverRange? HoverHighlight { get; set; }

	public HoverRange? NullHighlight { get; set; }

	private void DrawHoverHighlight(IPainter painter, int line, float textLeft, float lineTop, float lineHeight) {
		if (Conditions is not null && Conditions.TryGetValue(line, out IReadOnlyList<ConditionPart>? parts)) {
			foreach (ConditionPart part in parts) {
				if (part.Outcome is { } outcome && part.EndColumn > part.StartColumn) DrawRangeHighlight(painter, new HoverRange(line, part.StartColumn, part.EndColumn), (outcome ? Theme.GitAddedForeground : Theme.ErrorForeground).WithAlpha(ConditionAlpha), line, textLeft, lineTop, lineHeight);
			}
		}

		DrawRangeHighlight(painter, NullHighlight, Theme.EditorNullHighlightBackground, line, textLeft, lineTop, lineHeight);
		DrawRangeHighlight(painter, HoverHighlight, Theme.EditorHoverHighlightBackground, line, textLeft, lineTop, lineHeight);
	}

	private void DrawRangeHighlight(IPainter painter, HoverRange? highlight, Color color, int line, float textLeft, float lineTop, float lineHeight) {
		if (highlight is not { } range || range.Line != line) return;

		TextSpan span = Snapshot.GetLineSpan(line);
		float cellWidth = painter.GetCode().GetCellWidth();
		int start = VisualColumnAt(line, Math.Min(span.Start + range.StartColumn, span.End));
		int end = VisualColumnAt(line, Math.Min(span.Start + range.EndColumn, span.End));

		painter.FillRectangle(textLeft + (start * cellWidth), lineTop, (end - start) * cellWidth, lineHeight, color);
	}

	public readonly record struct ConditionPart(int StartColumn, int EndColumn, string Text, bool? Outcome, string Values);

	public IReadOnlyDictionary<int, IReadOnlyList<ConditionPart>>? Conditions { get; set; }

	private float DrawConditions(IPainter painter, IReadOnlyList<ConditionPart> parts, int line, float textLeft, float lineTop, float lineHeight) {
		ITextFont font = painter.GetCode();
		float cellWidth = font.GetCellWidth();
		float baseline = lineTop + font.GetBaseline();
		float iconSize = MathF.Round(lineHeight * 0.7f);
		float x = textLeft + ((VisualColumnAt(line, Snapshot.GetLineSpan(line).End) + ConditionMarginCells) * cellWidth);

		for (int i = 0; i < parts.Count; i++) {
			ConditionPart part = parts[i];

			if (i > 0) x += ConditionGapCells * cellWidth;

			if (part.Outcome is { } outcome) {
				painter.DrawIcon(outcome ? Codicon.Check : Codicon.Close, x + (iconSize / 2f), lineTop + (lineHeight / 2f), iconSize, outcome ? Theme.GitAddedForeground : Theme.ErrorForeground);
				x += iconSize + (cellWidth / 2f);
			}

			painter.DrawText(font, part.Text, x, baseline, part.Outcome == false ? Theme.ErrorForeground : Theme.EditorInlineValuesForeground);
			x += font.Measure(part.Text);

			if (part.Values.Length == 0) continue;

			x += cellWidth;
			painter.DrawText(font, part.Values, x, baseline, Theme.EditorInlineValuesForeground);
			x += font.Measure(part.Values);
		}

		return x;
	}

	private const float ConditionAlpha = 0.28f;
	private const float ConditionMarginCells = 2f;
	private const float ConditionGapCells = 2f;

	private float DrawInlineValue(IPainter painter, int line, float textLeft, float lineTop, float lineHeight) {
		if (Conditions is not null && Conditions.TryGetValue(line, out IReadOnlyList<ConditionPart>? parts)) return DrawConditions(painter, parts, line, textLeft, lineTop, lineHeight);

		if (InlineValues is null || !InlineValues.TryGetValue(line, out string? text)) return -1f;

		ITextFont font = painter.GetCode();
		float cellWidth = font.GetCellWidth();
		float left = textLeft + ((VisualColumnAt(line, Snapshot.GetLineSpan(line).End) + 1) * cellWidth);
		float width = font.Measure(text);

		painter.FillRectangle(left, lineTop, width, lineHeight, Theme.EditorInlineValuesBackground);
		painter.DrawText(font, text, left, lineTop + font.GetBaseline(), Theme.EditorInlineValuesForeground);

		return left + width;
	}

	public const float LineHintMarginCells = 2.5f;

	public IReadOnlyDictionary<int, LineHint>? LineHints { get; set; }

	public IReadOnlyDictionary<int, Color>? LineBackgrounds { get; set; }

	private float DrawLineHint(IPainter painter, int line, float after, float textLeft, float lineTop) {
		ITextFont font = painter.GetCode();
		float cellWidth = font.GetCellWidth();
		float end = after >= 0f ? after : textLeft + (VisualColumnAt(line, Snapshot.GetLineSpan(line).End) * cellWidth);

		if (LineHints is null || !LineHints.TryGetValue(line, out LineHint hint)) return end;

		float left = end + (LineHintMarginCells * cellWidth);
		painter.DrawText(font, hint.Text, left, lineTop + font.GetBaseline(), hint.Color ?? (hint.Warning ? Theme.WarningForeground : Theme.EditorInlayHintForeground));
		return left + font.Measure(hint.Text);
	}

	public readonly record struct ProblemLens(string Message, DiagnosticSeverity Severity);

	public readonly record struct Squiggle(int Line, int StartColumn, int EndLine, int EndColumn, DiagnosticSeverity Severity, string Message = "", string? Code = null, string? Href = null);

	public IReadOnlyDictionary<int, ProblemLens>? ProblemLenses { get; set; }

	public IReadOnlyList<Squiggle>? Squiggles { get; set; }

	public Func<int, string?>? BlameFor { get; set; }

	private (int Line, PixelRect Area, float ScrollX, float ScrollY)? _blameHit;

	public bool TryGetBlame(float x, float y, out int line, out PixelRect area) {
		line = -1;
		area = default;

		if (BlameFor is null || _blameHit is not { } hit || hit.Line != CaretLine || hit.ScrollX != ScrollX || hit.ScrollY != ScrollY) return false;

		line = hit.Line;
		area = hit.Area;
		return x >= area.Left && x < area.Right && y >= area.Top && y < area.Bottom;
	}

	private const float ErrorLensMarginCells = 4f;
	private const float GitLensMarginEm = 3f;

	private static Theming.Color LensBackground(DiagnosticSeverity severity) => severity switch {
		DiagnosticSeverity.Error => Theme.ErrorLensErrorBackground,
		DiagnosticSeverity.Warning => Theme.ErrorLensWarningBackground,
		_ => Theme.ErrorLensInfoBackground,
	};

	private static Theming.Color LensForeground(DiagnosticSeverity severity) => severity switch {
		DiagnosticSeverity.Error => Theme.ErrorLensErrorForeground,
		DiagnosticSeverity.Warning => Theme.ErrorLensWarningForeground,
		_ => Theme.ErrorLensInfoForeground,
	};

	private static Theming.Color SquiggleColor(DiagnosticSeverity severity) => severity switch {
		DiagnosticSeverity.Error => Theme.ErrorForeground,
		DiagnosticSeverity.Warning => Theme.WarningForeground,
		_ => Theme.InfoForeground,
	};

	private float DrawProblemLens(IPainter painter, int line, float after, float lineTop) {
		if (ProblemLenses is null || !ProblemLenses.TryGetValue(line, out ProblemLens lens)) return after;

		ITextFont font = painter.GetCode();
		float left = after + (ErrorLensMarginCells * font.GetCellWidth());
		painter.DrawText(font, lens.Message, left, lineTop + font.GetBaseline(), LensForeground(lens.Severity));
		return left + font.Measure(lens.Message);
	}

	public string? ExecutionTiming { get; set; }

	private float DrawExecutionTiming(IPainter painter, int line, float after, float lineTop) {
		if (line != ExecutionLine || ExecutionTiming is not { } timing) return after;

		ITextFont font = painter.GetCode();
		float left = after + (LineHintMarginCells * font.GetCellWidth());
		painter.DrawText(font, timing, left, lineTop + font.GetBaseline(), Theme.EditorForeground.WithAlpha(0.6f));
		return left + font.Measure(timing);
	}

	private static float DrawBlame(IPainter painter, string blame, float after, float lineTop) {
		ITextFont font = painter.GetCode();
		float left = after + (GitLensMarginEm * font.GetSizeInPixels());
		painter.DrawText(font, blame, left, lineTop + font.GetBaseline(), Theme.GitLensTrailingLineForeground);
		return left + font.Measure(blame);
	}

	private void GrowContentWidth(float extent, ITextFont font) {
		float width = extent + (ScrollBeyondLastColumn * font.GetCellWidth());

		if (width > _contentWidth) _contentWidth = width;
	}

	private void DrawSquiggles(IPainter painter, int line, float textLeft, float lineTop, float lineHeight) {
		if (Squiggles is not { Count: > 0 } squiggles) return;

		float cellWidth = painter.GetCode().GetCellWidth();
		TextSpan span = Snapshot.GetLineSpan(line);
		float scale = Scale;
		float bottom = lineTop + lineHeight;

		foreach (Squiggle squiggle in squiggles) {
			if (squiggle.Line > line || squiggle.EndLine < line) continue;

			int startColumn = squiggle.Line == line ? squiggle.StartColumn : 0;
			int endColumn = squiggle.EndLine == line ? squiggle.EndColumn : span.Length;
			int start = VisualColumnAt(line, Math.Min(span.Start + startColumn, span.End));
			int end = VisualColumnAt(line, Math.Min(span.Start + endColumn, span.End));

			if (end <= start) end = start + 1;

			DrawSquiggle(painter, textLeft + (start * cellWidth), textLeft + (end * cellWidth), bottom, scale, SquiggleColor(squiggle.Severity));
		}
	}

	private static void DrawSquiggle(IPainter painter, float left, float right, float bottom, float scale, Theming.Color color) {
		float step = 3f * scale;
		float high = bottom - (3f * scale);
		float low = bottom - (0.5f * scale);
		float x = left;
		bool up = false;

		while (x < right) {
			float next = MathF.Min(x + step, right);
			float rise = (low - high) * ((next - x) / step);
			float fromY = up ? high : low;
			painter.StrokeLine(x, fromY, next, up ? fromY + rise : fromY - rise, scale, color);
			x = next;
			up = !up;
		}
	}

	public IReadOnlyList<Decoration>? Decorations { get; set; }

	public Func<int, BreakpointMark>? BreakpointProvider { get; set; }

	public int ExecutionLine { get; set; } = -1;

	public int HoverGutterLine { get; set; } = -1;

	public readonly record struct LinkRange(int Line, int StartColumn, int EndColumn);

	public readonly record struct LightbulbMark(int Line, int Column, bool InGutter, bool AutoFix);

	public LightbulbMark? Lightbulb {
		get;
		set {
			if (field == value) return;

			field = value;
			LightbulbBounds = null;
		}
	}

	public (float Left, float Top, float Width, float Height)? LightbulbBounds { get; private set; }

	private void DrawLightbulb(IPainter painter, int line, float glyphX, float textLeft, float lineTop, float lineHeight) {
		if (Lightbulb is not { } mark || mark.Line != line) return;

		float size = MathF.Min(lineHeight, GlyphMarginWidth);
		float left = mark.InGutter ? glyphX : textLeft + (VisualColumnAt(line, Math.Min(Snapshot.GetLineSpan(line).Start + mark.Column, Snapshot.GetLineSpan(line).End)) * painter.GetCode().GetCellWidth());

		LightbulbBounds = (left, lineTop, size, lineHeight);
		painter.DrawIcon(mark.AutoFix ? Codicon.LightbulbAutofix : Codicon.LightBulb, left + (size / 2f), lineTop + (lineHeight / 2f), size, mark.AutoFix ? Theme.EditorLightBulbAutoFixForeground : Theme.EditorLightBulbForeground);
	}

	public LinkRange? Link { get; set; }

	private void DrawLinkedLine(IPainter painter, LinkRange link, float textLeft, float lineTop, float lineHeight, float right) {
		TextSpan span = Snapshot.GetLineSpan(link.Line);
		int start = Math.Min(span.Start + link.StartColumn, span.End);
		int end = Math.Min(span.Start + link.EndColumn, span.End);
		float cellWidth = painter.GetCode().GetCellWidth();
		float linkLeft = textLeft + (VisualColumnAt(link.Line, start) * cellWidth);
		float linkRight = textLeft + (VisualColumnAt(link.Line, end) * cellWidth);

		painter.PushClip(textLeft, lineTop, Math.Max(0f, linkLeft - textLeft), lineHeight);
		DrawLineText(painter, link.Line, textLeft, lineTop);
		painter.PopClip();

		painter.PushClip(linkRight, lineTop, Math.Max(0f, right - linkRight), lineHeight);
		DrawLineText(painter, link.Line, textLeft, lineTop);
		painter.PopClip();

		if (end <= start) return;

		ITextFont font = painter.GetCode();
		painter.DrawText(font, Snapshot.GetText(start, end - start), linkLeft, lineTop + font.GetBaseline(), Theme.EditorLinkActiveForeground);
		painter.DrawHorizontalLine(lineTop + font.GetBaseline() + MathF.Max(1f, MathF.Round(lineHeight * 0.08f)), linkLeft, linkRight, Theme.EditorLinkActiveForeground);
	}

	public bool ExecutionIsTopFrame { get; set; } = true;

	private void DrawGlyphMargin(IPainter painter, int line, float x, float lineTop, float lineHeight) {
		float centreX = x + GlyphMarginWidth * 0.5f;
		float centreY = lineTop + lineHeight * 0.5f;
		float size = MathF.Min(lineHeight, GlyphMarginWidth);

		BreakpointMark mark = BreakpointProvider?.Invoke(line + 1) ?? BreakpointMark.None;
		bool executing = line == ExecutionLine;

		if (mark == BreakpointMark.None) {
			if (executing) {
				painter.DrawIcon(Codicon.DebugStackframe, centreX, centreY, size,
					ExecutionIsTopFrame ? Theme.DebugStackframeForeground : Theme.DebugStackframeFocusedForeground);
				return;
			}

			if (line != HoverGutterLine) return;

			painter.DrawIcon(Codicon.DebugBreakpoint, centreX, centreY, size,
				Theme.DebugBreakpointHover);
			return;
		}

		Codicon icon = mark switch {
			BreakpointMark.Conditional => Codicon.DebugBreakpointConditional,
			BreakpointMark.LogPoint => Codicon.DebugBreakpointLog,
			BreakpointMark.ProfileStart => Codicon.DebugStart,
			BreakpointMark.ProfileStop => Codicon.DebugStop,
			BreakpointMark.Unverified => Codicon.DebugBreakpointUnverified,
			_ => Codicon.DebugBreakpoint,
		};

		Color color = mark switch {
			BreakpointMark.Disabled or BreakpointMark.Unverified => Theme.DebugBreakpointDisabled,
			BreakpointMark.LogPoint => Theme.DebugBreakpointLogPoint,
			BreakpointMark.ProfileStart => Theme.DebugIconStart,
			BreakpointMark.ProfileStop => Theme.DebugIconStop,
			_ => Theme.DebugBreakpointForeground,
		};

		painter.DrawIcon(icon, centreX, centreY, size, color);

		if (executing) {
			painter.DrawIcon(Codicon.DebugStackframe, centreX, centreY, size,
				ExecutionIsTopFrame ? Theme.DebugStackframeForeground : Theme.DebugStackframeFocusedForeground);
		}
	}

	private void DrawExecutionLine(IPainter painter, int line, float x, float lineTop, float width,
		float lineHeight) {
		if (line != ExecutionLine) return;

		painter.FillRectangle(x, lineTop, width, lineHeight,
			ExecutionIsTopFrame ? Theme.DebugExecutionBackground : Theme.DebugFocusedFrameBackground);
	}

	public readonly record struct Decoration(int Line, int StartColumn, int EndColumn, uint Color);

	public IReadOnlyList<SemanticSpan>? Semantics { get; set; }

	public readonly record struct SemanticSpan(int Line, int StartColumn, int Length, uint Color);

	private static int FirstSemantic(IReadOnlyList<SemanticSpan> spans, int line) {
		int low = 0;
		int high = spans.Count;

		while (low < high) {
			int middle = (low + high) / 2;

			if (spans[middle].Line < line) low = middle + 1;
			else high = middle;
		}

		return low;
	}

	private void DrawDecorations(IPainter painter, int line, float textLeft, float lineTop, float lineHeight) {
		if (Decorations is not { Count: > 0 } decorations) return;

		int index = FirstDecoration(decorations, line);

		TextSpan lineSpan = Snapshot.GetLineSpan(line);
		float cellWidth = painter.GetCode().GetCellWidth();

		for (int i = index; i < decorations.Count && decorations[i].Line == line; i++) {
			Decoration decoration = decorations[i];

			int start = Math.Min(lineSpan.Start + decoration.StartColumn, lineSpan.End);
			int end = Math.Min(lineSpan.Start + decoration.EndColumn, lineSpan.End);

			float left = textLeft + (VisualColumnAt(line, start) * cellWidth);
			float width = (VisualColumnAt(line, end) - VisualColumnAt(line, start)) * cellWidth;

			if (width > 0f) {
				painter.FillRectangle(left, lineTop, width, lineHeight,
					Color.FromBytes(
						(byte)(decoration.Color >> 16),
						(byte)(decoration.Color >> 8),
						(byte)decoration.Color,
						(byte)(decoration.Color >> 24)));
			}
		}
	}

	private static int FirstDecoration(IReadOnlyList<Decoration> decorations, int line) {
		int low = 0;
		int high = decorations.Count;

		while (low < high) {
			int middle = (low + high) / 2;

			if (decorations[middle].Line < line) low = middle + 1;
			else high = middle;
		}

		return low;
	}

	private void DrawIndentGuides(IPainter painter, int line, float textLeft, float lineTop, float lineHeight,
		int caretLine) {
		TextSpan span = Snapshot.GetLineSpan(line);
		if (span.Length == 0) return;

		EnsureCapacity(ref _raw, span.Length);
		Snapshot.CopyTo(span.Start, span.Length, _raw);

		int column = 0;
		int i = 0;
		while (i < span.Length && (_raw[i] == ' ' || _raw[i] == '\t')) {
			column = _raw[i] == '\t' ? ((column / TabWidth) + 1) * TabWidth : column + 1;
			i++;
		}

		if (i >= span.Length) return;

		float cellWidth = painter.GetCode().GetCellWidth();
		for (int guide = TabWidth; guide < column; guide += TabWidth) {
			Color color = line == caretLine ? Theme.IndentGuideActive : Theme.IndentGuide;
			painter.FillRectangle(MathF.Round(textLeft + (guide * cellWidth)), lineTop, 1f, lineHeight, color);
		}
	}

	public enum ScrollbarPart
	{
		None,
		Vertical,
		Horizontal,
	}

	private (float Left, float Top, float Width, float Height, float Thumb, float ThumbSize, float Max) _vertical;
	private (float Left, float Top, float Width, float Height, float Thumb, float ThumbSize, float Max) _horizontal;
	private ScrollbarPart _scrollbarDrag;
	private float _scrollbarGrab;

	public ScrollbarPart ScrollbarHovered { get; private set; }

	public bool IsDraggingScrollbar => _scrollbarDrag != ScrollbarPart.None;

	public ScrollbarPart ScrollbarAt(float absX, float absY) {
		if (_vertical.Max > 0f && absX >= _vertical.Left && absX < _vertical.Left + _vertical.Width && absY >= _vertical.Top && absY < _vertical.Top + _vertical.Height) return ScrollbarPart.Vertical;

		if (_horizontal.Max > 0f && absX >= _horizontal.Left && absX < _horizontal.Left + _horizontal.Width && absY >= _horizontal.Top && absY < _horizontal.Top + _horizontal.Height) return ScrollbarPart.Horizontal;

		return ScrollbarPart.None;
	}

	public bool HoverScrollbar(float absX, float absY) {
		ScrollbarPart part = ScrollbarAt(absX, absY);

		if (part == ScrollbarHovered) return false;

		ScrollbarHovered = part;
		return true;
	}

	public bool BeginScrollbarDrag(float absX, float absY) {
		ScrollbarPart part = ScrollbarAt(absX, absY);

		if (part == ScrollbarPart.None) return false;

		_scrollbarDrag = part;

		if (part == ScrollbarPart.Vertical) {
			bool onThumb = absY >= _vertical.Thumb && absY < _vertical.Thumb + _vertical.ThumbSize;
			_scrollbarGrab = onThumb ? absY - _vertical.Thumb : _vertical.ThumbSize / 2f;
		}
		else {
			bool onThumb = absX >= _horizontal.Thumb && absX < _horizontal.Thumb + _horizontal.ThumbSize;
			_scrollbarGrab = onThumb ? absX - _horizontal.Thumb : _horizontal.ThumbSize / 2f;
		}

		DragScrollbar(absX, absY);
		return true;
	}

	public void DragScrollbar(float absX, float absY) {
		if (_scrollbarDrag == ScrollbarPart.Vertical) {
			float range = Math.Max(1f, _vertical.Height - _vertical.ThumbSize);
			float progress = Math.Clamp((absY - _scrollbarGrab - _vertical.Top) / range, 0f, 1f);
			SetScrollY(progress * _vertical.Max);
		}
		else if (_scrollbarDrag == ScrollbarPart.Horizontal) {
			float range = Math.Max(1f, _horizontal.Width - _horizontal.ThumbSize);
			float progress = Math.Clamp((absX - _scrollbarGrab - _horizontal.Left) / range, 0f, 1f);
			ScrollX = progress * _horizontal.Max;
		}
	}

	public void EndScrollbarDrag() => _scrollbarDrag = ScrollbarPart.None;

	private Color SliderColor(ScrollbarPart part) => _scrollbarDrag == part ? Theme.ScrollbarSliderActive : ScrollbarHovered == part ? Theme.ScrollbarSliderHover : Theme.ScrollbarSlider;

	private void DrawScrollbar(IPainter painter, float x, float y, float width, float height, float lineHeight) {
		float contentHeight = ScrollHeight(lineHeight, height);

		if (contentHeight <= height) {
			_vertical = default;
			return;
		}

		float trackWidth = ScrollbarWidth * Scale;
		float trackX = x + width + ScrollbarOffset - trackWidth;
		float thumbHeight = Math.Max(ScrollbarMinThumb * Scale, height * (height / contentHeight));
		float maxScroll = Math.Max(1f, contentHeight - height);
		float progress = Math.Clamp(ScrollY / maxScroll, 0f, 1f);
		float thumbY = y + (progress * (height - thumbHeight));

		_vertical = (trackX, y, trackWidth, height, thumbY, thumbHeight, maxScroll);
		painter.FillRectangle(trackX, thumbY, trackWidth, thumbHeight, SliderColor(ScrollbarPart.Vertical));
	}

	private void DrawHorizontalScrollbar(IPainter painter, float x, float y, float width, float height, float gutterWidth) {
		if (_contentWidth <= _textAreaWidth) {
			_horizontal = default;
			return;
		}

		float trackHeight = HorizontalScrollbarHeight * Scale;
		float trackLeft = x + gutterWidth;
		float trackWidth = width - gutterWidth - (ShowVerticalScrollbar && _vertical.Max > 0f && ScrollbarOffset == 0f ? _vertical.Width : 0f);
		float trackY = y + height - trackHeight;
		float thumbWidth = Math.Max(ScrollbarMinThumb * Scale, trackWidth * (_textAreaWidth / _contentWidth));
		float maxScroll = Math.Max(1f, _contentWidth - _textAreaWidth);
		float progress = Math.Clamp(ScrollX / maxScroll, 0f, 1f);
		float thumbX = trackLeft + (progress * (trackWidth - thumbWidth));

		_horizontal = (trackLeft, trackY, trackWidth, trackHeight, thumbX, thumbWidth, maxScroll);
		painter.FillRectangle(thumbX, trackY, thumbWidth, trackHeight, SliderColor(ScrollbarPart.Horizontal));
	}

	public IReadOnlyList<FindMatch>? FindMatches { get; set; }

	public int CurrentFindMatch { get; set; } = -1;

	public FindOptions FindSettings { get; set; }

	public string? RevealedQuery { get; set; }

	public SelectionHighlight Occurrences { get; } = new();

	private int _renderedOccurrences;
	private int _renderedSelectedMatches;
	private FindMatch[] _selectedMatches = [];
	private int _selectedMatchesVersion;
	private TextSpan _selectedMatchesPrimary;

	private void DrawSelectedMatches(IPainter painter, int line, ReadOnlySpan<FindMatch> matches, float textLeft, float lineTop, float lineHeight) {
		TextSpan span = Snapshot.GetLineSpanWithTerminator(line);
		TextSpan selection = Selection;

		for (int i = FirstMatch(_selectedMatches, span.Start); i < matches.Length && matches[i].Start < span.End; i++) {
			if (matches[i].Start != selection.Start) FillColumns(painter, line, matches[i].Start, matches[i].Start + matches[i].Length, textLeft, lineTop, lineHeight, Theme.SelectionBackground);
		}
	}

	private void DrawOccurrences(IPainter painter, int line, TextSpan selection, float textLeft, float lineTop, float lineHeight) {
		TextSpan span = Snapshot.GetLineSpanWithTerminator(line);
		IReadOnlyList<FindMatch> matches = Occurrences.Matches;

		for (int i = FirstMatch(matches, span.Start); i < matches.Count && matches[i].Start < span.End; i++) {
			int end = matches[i].Start + matches[i].Length;

			if (matches[i].Start < selection.End && end > selection.Start) continue;

			FillColumns(painter, line, matches[i].Start, end, textLeft, lineTop, lineHeight, Theme.SelectionHighlightBackground);
		}
	}

	private static int FirstMatch(IReadOnlyList<FindMatch> matches, int offset) {
		int low = 0;
		int high = matches.Count;

		while (low < high) {
			int mid = (low + high) >>> 1;

			if (matches[mid].Start + matches[mid].Length <= offset) low = mid + 1;
			else high = mid;
		}

		return low;
	}

	public (int Start, int End)? FindScope { get; set; }

	private void FillColumns(IPainter painter, int line, int from, int to, float textLeft, float lineTop, float lineHeight, Color color) {
		TextSpan visible = Snapshot.GetLineSpan(line);
		int start = Math.Clamp(from, visible.Start, visible.End);
		int end = Math.Clamp(to, visible.Start, visible.End);

		if (end <= start && to <= visible.End) return;

		float cell = painter.GetCode().GetCellWidth();
		float left = VisualColumnAt(line, start) * cell;
		float right = VisualColumnAt(line, end) * cell + (to > visible.End ? cell : 0f);

		painter.FillRectangle(textLeft + left, lineTop, right - left, lineHeight, color);
	}

	private void DrawFindMatches(IPainter painter, int line, float textLeft, float lineTop, float lineHeight) {
		TextSpan span = Snapshot.GetLineSpanWithTerminator(line);

		if (FindScope is { } scope && scope.End > span.Start && scope.Start < span.End) FillColumns(painter, line, scope.Start, scope.End, textLeft, lineTop, lineHeight, Theme.FindRangeHighlightBackground);

		if (FindMatches is not { Count: > 0 } matches) return;

		for (int i = FirstMatch(matches, span.Start); i < matches.Count && matches[i].Start < span.End; i++) {
			FindMatch match = matches[i];
			FillColumns(painter, line, match.Start, match.Start + match.Length, textLeft, lineTop, lineHeight, i == CurrentFindMatch ? Theme.FindMatchBackground : Theme.FindMatchHighlightBackground);
		}
	}

	private void DrawSelection(IPainter painter, int line, TextSpan selection, float textLeft, float lineTop,
		float lineHeight) {
		TextSpan lineSpan = Snapshot.GetLineSpanWithTerminator(line);
		if (selection.End <= lineSpan.Start || selection.Start >= lineSpan.End) return;

		TextSpan visible = Snapshot.GetLineSpan(line);
		int from = Math.Max(selection.Start, visible.Start);
		int to = Math.Min(selection.End, visible.End);

		float startColumn = VisualColumnAt(line, from);
		float endColumn = VisualColumnAt(line, to);

		float width = (endColumn - startColumn) * painter.GetCode().GetCellWidth();
		if (selection.End > visible.End) width += painter.GetCode().GetCellWidth();

		if (width <= 0f) return;

		painter.FillRectangle(textLeft + (startColumn * painter.GetCode().GetCellWidth()), lineTop, width, lineHeight,
			Theme.SelectionBackground);
	}

	private void DrawCaret(IPainter painter, int caretLine, int firstLine, float textLeft, float viewportTop, float lineHeight) {
		if (caretLine < firstLine) return;

		ITextFont font = painter.GetCode();
		float cellWidth = font.GetCellWidth();
		(float X, float Y) target = (VisualColumnAt(caretLine, CaretOffset) * cellWidth, TopOf(caretLine, lineHeight));

		if (!_caretPlaced || !EditorCaret.Smooth) _caretTarget = target;
		else if (target != _caretTarget) {
			_caretFrom = CaretPosition();
			_caretTarget = target;
			_caretMoveSince = System.Diagnostics.Stopwatch.GetTimestamp();
		}

		_caretPlaced = true;

		(float X, float Y) at = CaretPosition();
		float phase = EditorCaret.Phase(_caretSince);
		float width = EditorCaret.WidthInPixels(cellWidth, Scale);
		float x = MathF.Round(textLeft + at.X);
		float top = MathF.Round(viewportTop + at.Y - ScrollY);
		float height = lineHeight;
		Color color = Theme.CursorForeground;

		_drawnCaretMoving = at != target;
		_drawnCaretStep = CaretStep(phase, lineHeight);
		_drawnCaret = PixelRect.Around(x - 2f, top - 1f, width + 4f, lineHeight + 2f);

		if (phase <= 0f) return;

		bool filled = EditorCaret.Style is "line" or "block";

		if (EditorCaret.Style is "line" or "line-thin" && width >= 2f && at.X >= 1f) x -= 1f;

		if (EditorCaret.Style is "underline" or "underline-thin") {
			height = MathF.Max(1f, MathF.Floor((EditorCaret.Style == "underline" ? 2f : 1f) * Scale));
			top += lineHeight - height;
		}

		if (EditorCaret.Blinking == "expand") {
			float scaled = height * phase;
			top += (height - scaled) / 2f;
			height = scaled;
		}
		else if (phase < 1f) color = color.WithAlpha(color.A * phase);

		if (EditorCaret.Style == "block-outline") {
			float line = MathF.Max(1f, MathF.Floor(Scale));
			painter.FillRectangle(x, top, width, line, color);
			painter.FillRectangle(x, top + height - line, width, line, color);
			painter.FillRectangle(x, top, line, height, color);
			painter.FillRectangle(x + width - line, top, line, height, color);
			return;
		}

		painter.FillRectangle(x, top, width, height, color);

		if (!filled || width <= 2f * Scale || _drawnCaretMoving || CaretOffset >= Snapshot.Length) return;

		Span<char> next = stackalloc char[2];
		next[0] = Snapshot[CaretOffset];
		int length = 1;

		if (char.IsHighSurrogate(next[0]) && CaretOffset + 1 < Snapshot.Length) next[length++] = Snapshot[CaretOffset + 1];
		if (char.IsWhiteSpace(next[0])) return;

		painter.PushClip(x, top, width, height);
		painter.DrawText(font, next[..length], textLeft + target.X, viewportTop + target.Y - ScrollY + font.GetBaseline(), Theme.EditorBackground);
		painter.PopClip();
	}

	private void DrawChangeMark(IPainter painter, int line, float divider, float lineTop, float lineHeight) {
		if (Diff is not { } diff || diff.GetPath() != Path) return;

		if (_bufferTextOwner != Buffer) {
			_bufferTextOwner = Buffer;
			_bufferText = Buffer.GetText;
		}

		diff.Sync(Buffer.Version, _bufferText!);

		if (diff.At(line) is not { } change) return;

		float scale = Scale;
		float width = ChangeMarkWidth * scale;
		float laneX = MathF.Round(divider - GutterRight + (((Folding is null ? GutterPaddingRight : FoldingPaddingRight) - width) / 2f));

		if (change.Kind == GitChangeKind.Deleted) {
			float size = MathF.Round(lineHeight / 4f);
			painter.FillTriangle(laneX, lineTop - size, laneX, lineTop + size, laneX + size + width, lineTop, change.Secondary ? Theme.GitDeletedSecondaryForeground : Theme.GitDeletedForeground);
			return;
		}

		float gap = scale;
		bool first = line == change.Line;
		bool last = line == change.Line + Math.Max(1, change.Count) - 1;
		float top = first ? lineTop + gap : lineTop;
		float bottom = last ? lineTop + lineHeight - gap : lineTop + lineHeight;
		Color color = change.Kind == GitChangeKind.Added
			? change.Secondary ? Theme.GitAddedSecondaryForeground : Theme.GitAddedForeground
			: change.Secondary ? Theme.GitModifiedSecondaryForeground : Theme.GitModifiedForeground;

		if (first || last) painter.FillRoundedRectangle(laneX, top, width, bottom - top, width / 2f, color);
		else painter.FillRectangle(laneX, top, width, bottom - top, color);

		if (first && !last) painter.FillRectangle(laneX, top + (width / 2f), width, bottom - top - (width / 2f), color);
		else if (last && !first) painter.FillRectangle(laneX, top, width, bottom - top - (width / 2f), color);
	}

	private void DrawLineNumber(IPainter painter, int line, int caretLine, float x, float lineTop, float gutterWidth) {
		ITextFont font = painter.GetCode();

		Span<char> digits = stackalloc char[12];
		if (!(line + 1).TryFormat(digits, out int written)) return;

		float textX = x + gutterWidth - GutterRight - (written * font.GetCellWidth());

		Color color = line == caretLine ? Theme.LineNumberActiveForeground : Theme.LineNumberForeground;
		painter.DrawText(painter.GetCode(), digits[..written], textX, lineTop + font.GetBaseline(), color);
	}

	public int LineColors(int line, ref uint[] colors) {
		TextSpan span = Snapshot.GetLineSpan(line);
		uint fallback = Pack(Theme.EditorForeground);

		EnsureCapacity(ref colors, span.Length + 1);

		for (int i = 0; i < span.Length; i++) colors[i] = fallback;

		if (!Highlighter.IsEnabled || span.Length == 0) return span.Length;

		if (Highlighter.ColorLine(Snapshot, line) is { Count: > 0 } coloured) {
			foreach (Highlighter.ColoredToken token in coloured) {
				if (token.Length <= 0 || token.Start + token.Length > span.Length) continue;

				uint colour = Pack(token.Color);

				for (int at = token.Start; at < token.Start + token.Length; at++) colors[at] = colour;
			}
		}
		else {
			foreach (Token token in Highlighter.TokenizeLine(Snapshot, line)) {
				if (token.Length <= 0 || token.End > span.Length) continue;

				uint colour = Pack(SyntaxColors.For(token.Kind));

				for (int at = token.Start; at < token.End; at++) colors[at] = colour;
			}
		}

		if (Semantics is { Count: > 0 } semantics) {
			for (int i = FirstSemantic(semantics, line); i < semantics.Count && semantics[i].Line == line; i++) {
				SemanticSpan semantic = semantics[i];
				int end = Math.Min(semantic.StartColumn + semantic.Length, span.Length);

				for (int at = Math.Max(0, semantic.StartColumn); at < end; at++) colors[at] = semantic.Color;
			}
		}

		return span.Length;
	}

	private void DrawLineText(IPainter painter, int line, float x, float lineTop) {
		TextSpan span = Snapshot.GetLineSpan(line);
		if (span.Length == 0) return;

		EnsureCapacity(ref _raw, span.Length);
		Snapshot.CopyTo(span.Start, span.Length, _raw);

		int length = ExpandTabs(span.Length);
		float baseline = lineTop + painter.GetCode().GetBaseline();

		float lineWidth = (length + ScrollBeyondLastColumn) * painter.GetCode().GetCellWidth();
		if (lineWidth > _contentWidth) _contentWidth = lineWidth;

		if (!Highlighter.IsEnabled) {
			painter.DrawText(painter.GetCode(), _expanded.AsSpan(0, length), x, baseline, Theme.EditorForeground);
			return;
		}

		if (Highlighter.ColorLine(Snapshot, line) is { Count: > 0 } coloured) {
			float grammarCellWidth = painter.GetCode().GetCellWidth();

			foreach (Highlighter.ColoredToken token in coloured) {
				if (token.Length <= 0 || token.Start + token.Length > span.Length) continue;

				int from = _columns[token.Start];
				int to = _columns[token.Start + token.Length];

				if (to > from) {
					painter.DrawText(painter.GetCode(), _expanded.AsSpan(from, to - from),
						x + (from * grammarCellWidth), baseline, token.Color);
				}
			}

			return;
		}

		List<Token> tokens = Highlighter.TokenizeLine(Snapshot, line);

		if (tokens.Count == 0 && Semantics is not { Count: > 0 }) {
			painter.DrawText(painter.GetCode(), _expanded.AsSpan(0, length), x, baseline, Theme.EditorForeground);
			return;
		}

		float cellWidth = painter.GetCode().GetCellWidth();

		EnsureCapacity(ref _charColors, span.Length + 1);

		uint fallback = Pack(Theme.EditorForeground);

		for (int i = 0; i < span.Length; i++) _charColors[i] = fallback;

		for (int i = 0; i < tokens.Count; i++) {
			Token token = tokens[i];

			if (token.Length <= 0 || token.End > span.Length) continue;

			uint colour = Pack(SyntaxColors.For(token.Kind));

			for (int at = token.Start; at < token.End; at++) _charColors[at] = colour;
		}

		if (Semantics is { Count: > 0 } semantics) {
			for (int i = FirstSemantic(semantics, line);
				i < semantics.Count && semantics[i].Line == line; i++) {
				SemanticSpan semantic = semantics[i];
				int end = Math.Min(semantic.StartColumn + semantic.Length, span.Length);

				for (int at = Math.Max(0, semantic.StartColumn); at < end; at++) _charColors[at] = semantic.Color;
			}
		}

		int runStart = 0;

		for (int i = 1; i <= span.Length; i++) {
			if (i < span.Length && _charColors[i] == _charColors[runStart]) continue;

			int from = _columns[runStart];
			int to = _columns[i];

			if (to > from) {
				painter.DrawText(painter.GetCode(),
					_expanded.AsSpan(from, to - from),
					x + (from * cellWidth),
					baseline,
					Unpack(_charColors[runStart]));
			}

			runStart = i;
		}
	}

	private static uint Pack(Color colour) =>
		((uint)(colour.A * 255f) << 24) | ((uint)(colour.R * 255f) << 16) |
		((uint)(colour.G * 255f) << 8) | (uint)(colour.B * 255f);

	private static Color Unpack(uint packed) =>
		Color.FromBytes((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed, (byte)(packed >> 24));

	private uint[] _charColors = new uint[256];

	private int ExpandTabs(int length) {
		EnsureCapacity(ref _expanded, length + (TabWidth * 8));
		EnsureCapacity(ref _columns, length + 1);

		int column = 0;
		for (int i = 0; i < length; i++) {
			_columns[i] = column;

			char character = _raw[i];
			if (character == '\t') {
				int stop = ((column / TabWidth) + 1) * TabWidth;
				EnsureCapacity(ref _expanded, stop + (length - i) + TabWidth);
				while (column < stop) _expanded[column++] = ' ';
			}
			else {
				EnsureCapacity(ref _expanded, column + 1 + (length - i));
				_expanded[column++] = character;
			}
		}

		_columns[length] = column;
		return column;
	}

	private static void EnsureCapacity(ref uint[] buffer, int required) {
		if (required <= buffer.Length) return;

		int capacity = buffer.Length;

		while (capacity < required) capacity *= 2;

		buffer = new uint[capacity];
	}

	private static void EnsureCapacity(ref int[] buffer, int required) {
		if (required <= buffer.Length) return;

		int capacity = buffer.Length;
		while (capacity < required) capacity *= 2;

		Array.Resize(ref buffer, capacity);
	}

	#endregion

	private static void EnsureCapacity(ref char[] buffer, int required) {
		if (required <= buffer.Length) return;

		int capacity = buffer.Length;
		while (capacity < required) capacity *= 2;

		Array.Resize(ref buffer, capacity);
	}

	private static int DigitCount(int value) {
		int digits = 1;
		while (value >= 10) {
			value /= 10;
			digits++;
		}

		return digits;
	}
}
