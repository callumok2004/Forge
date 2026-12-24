namespace Forge.Extensions.Dotnet.Server.Features;

internal sealed class TextShift
{
	private readonly string _from;
	private readonly string _to;
	private readonly int _prefix;
	private readonly int _removedEnd;
	private readonly int _delta;
	private int[]? _fromLines;
	private int[]? _toLines;

	public TextShift(string from, string to) {
		_from = from;
		_to = to;

		int shortest = Math.Min(from.Length, to.Length);
		_prefix = from.AsSpan(0, shortest).CommonPrefixLength(to.AsSpan(0, shortest));

		int suffix = 0;

		while (suffix < shortest - _prefix && from[^(suffix + 1)] == to[^(suffix + 1)]) suffix++;

		_removedEnd = from.Length - suffix;
		_delta = to.Length - from.Length;
	}

	public static List<ServerDiagnostic> Apply(List<ServerDiagnostic> items, string? from, string? to) {
		if (items.Count == 0 || from is null || to is null || ReferenceEquals(from, to) || from == to) return items;

		TextShift shift = new(from, to);

		return [.. items.Select(shift.Apply)];
	}

	public ServerDiagnostic Apply(ServerDiagnostic item) {
		int start = Offset(item.Line, item.Column);
		int end = Math.Max(start, Offset(item.EndLine, item.EndColumn));

		if (end < _prefix) return item;

		start = start >= _removedEnd ? start + _delta : Math.Min(start, _prefix);
		end = Math.Max(start, end > _removedEnd ? end + _delta : Math.Min(end, _prefix));

		(int line, int column) = Position(start);
		(int endLine, int endColumn) = Position(end);

		return item with { Line = line, Column = column, EndLine = endLine, EndColumn = endColumn };
	}

	private int Offset(int line, int column) {
		_fromLines ??= LineStarts(_from);

		return line > _fromLines.Length ? _from.Length : Math.Min(_fromLines[Math.Max(0, line - 1)] + Math.Max(0, column - 1), _from.Length);
	}

	private (int Line, int Column) Position(int offset) {
		_toLines ??= LineStarts(_to);

		int index = _toLines.BinarySearch(offset);
		int line = index >= 0 ? index : ~index - 1;

		return (line + 1, offset - _toLines[line] + 1);
	}

	private static int[] LineStarts(ReadOnlySpan<char> text) {
		int[] starts = new int[text.Count('\n') + 1];
		int line = 1;

		for (int i = 0; i < text.Length; i++)
			if (text[i] == '\n') starts[line++] = i + 1;

		return starts;
	}
}
