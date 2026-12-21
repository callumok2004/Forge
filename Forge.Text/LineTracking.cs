namespace Forge.Text;

public static class LineTracking
{
	public static int Map(TextSnapshot before, TextSnapshot after, in TextChange change, int line) {
		if (line < 0 || line >= before.LineCount) return line;

		TextSpan span = before.GetLineSpan(line);

		if (span.End < change.Offset) return line;

		int anchor = span.Start;

		while (anchor < span.End && before[anchor] is ' ' or '\t') anchor++;

		if (anchor == span.End) anchor = span.Start;

		return after.GetLineAt(Math.Clamp(MapOffset(anchor, change), 0, after.Length));
	}

	private static int MapOffset(int offset, in TextChange change) {
		if (offset < change.Offset || (offset == change.Offset && change.RemovedLength > 0)) return offset;
		if (offset >= change.Offset + change.RemovedLength) return offset + change.Delta;

		return Math.Min(offset, change.Offset + change.InsertedLength);
	}
}
