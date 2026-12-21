using Forge.Text;

namespace Forge.Editor;

public enum FoldKind : byte
{
	None,
	Comment,
	Imports,
	Region,
}

public readonly record struct FoldRange(int Start, int End, FoldKind Kind = FoldKind.None);

public static class FoldRanges
{
	private const int MarkerIndent = -2;

	private enum Marker : byte
	{
		None,
		Start,
		End,
	}

	private record struct Previous(int Indent, int EndAbove, int Line);

	public static bool IsOffSide(ReadOnlySpan<char> path) => Path.GetExtension(path) is ".py" or ".pyi" or ".pyw" or ".yml" or ".yaml" or ".fs" or ".fsi" or ".fsx" or ".md" or ".markdown" or ".sql" or ".coffee" or ".pug" or ".clj" or ".cljs";

	public static List<FoldRange> FromIndentation(TextSnapshot snapshot, int tabSize, bool offSide) {
		List<FoldRange> ranges = [];
		List<Previous> stack = [new Previous(-1, snapshot.LineCount, snapshot.LineCount)];
		string text = snapshot.GetText();

		for (int line = snapshot.LineCount - 1; line >= 0; line--) {
			TextSpan span = snapshot.GetLineSpan(line);
			ReadOnlySpan<char> content = text.AsSpan(span.Start, span.Length);
			int indent = IndentOf(content, tabSize);

			if (indent < 0) {
				if (offSide) stack[^1] = stack[^1] with { EndAbove = line };

				continue;
			}

			Marker marker = MarkerOf(content);

			if (marker == Marker.End) {
				stack.Add(new Previous(MarkerIndent, line, line));
				continue;
			}

			if (marker == Marker.Start) {
				int at = stack.Count - 1;

				while (at > 0 && stack[at].Indent != MarkerIndent) at--;

				if (at > 0) {
					stack.RemoveRange(at + 1, stack.Count - at - 1);
					ranges.Add(new FoldRange(line, stack[at].Line, FoldKind.Region));
					stack[at] = new Previous(indent, line, line);
					continue;
				}
			}

			if (stack[^1].Indent > indent) {
				do stack.RemoveAt(stack.Count - 1);
				while (stack[^1].Indent > indent);

				int end = stack[^1].EndAbove - 1;

				if (end > line) ranges.Add(new FoldRange(line, end));
			}

			if (stack[^1].Indent == indent) stack[^1] = stack[^1] with { EndAbove = line };
			else stack.Add(new Previous(indent, line, line));
		}

		ranges.Reverse();
		return ranges;
	}

	public static List<FoldRange> Sanitize(List<FoldRange> ranges) {
		List<FoldRange> sorted = [.. ranges.OrderBy(static range => range.Start)];
		List<FoldRange> result = [];
		Stack<FoldRange> enclosing = [];

		foreach (FoldRange range in sorted) {
			if (range.End <= range.Start) continue;

			while (enclosing.TryPeek(out FoldRange closed) && range.Start > closed.End) enclosing.Pop();

			if (enclosing.TryPeek(out FoldRange top)) {
				if (range.Start == top.Start) continue;
				if (range.End <= top.End) enclosing.Push(range);
			}
			else enclosing.Push(range);

			result.Add(range);
		}

		return result;
	}

	private static int IndentOf(ReadOnlySpan<char> line, int tabSize) {
		int indent = 0;

		foreach (char c in line) {
			if (c == ' ') indent++;
			else if (c == '\t') indent = indent - (indent % tabSize) + tabSize;
			else return indent;
		}

		return -1;
	}

	private static Marker MarkerOf(ReadOnlySpan<char> line) {
		ReadOnlySpan<char> text = line.TrimStart(" \t");
		int prefix = text.StartsWith("//") || text.StartsWith("--") || text.StartsWith("/*") ? 2 : text.StartsWith("<!--") ? 4 : text.StartsWith("#") ? 1 : 0;

		if (prefix == 0) return Marker.None;

		text = text[prefix..].TrimStart(" \t");

		if (text.StartsWith("#")) text = text[1..];

		if (StartsWithWord(text, "region")) return Marker.Start;

		return StartsWithWord(text, "endregion") ? Marker.End : Marker.None;
	}

	private static bool StartsWithWord(ReadOnlySpan<char> text, ReadOnlySpan<char> word) => text.StartsWith(word) && (text.Length == word.Length || !(char.IsLetterOrDigit(text[word.Length]) || text[word.Length] == '_'));
}
