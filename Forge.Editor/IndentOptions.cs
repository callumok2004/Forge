using System.Buffers;

using Forge.Core;
using Forge.Syntax;
using Forge.Text;

namespace Forge.Editor;

public readonly record struct IndentOptions(int TabSize, bool InsertSpaces)
{
	private const int GuessedLines = 10_000;
	private const int LongestIndent = 256;

	private static ReadOnlySpan<int> GuessOrder => [2, 4, 6, 8, 3, 5, 7];

	public int VisibleColumn(ReadOnlySpan<char> text) {
		int column = 0;
		foreach (char character in text) column = character == '\t' ? ((column / TabSize) + 1) * TabSize : column + 1;

		return column;
	}

	public int ColumnAt(ReadOnlySpan<char> text, int visible) {
		int column = 0;

		for (int i = 0; i < text.Length; i++) {
			int next = text[i] == '\t' ? ((column / TabSize) + 1) * TabSize : column + 1;

			if (next >= visible) return next - visible < visible - column ? i + 1 : i;

			column = next;
		}

		return text.Length;
	}

	public string Shift(ReadOnlySpan<char> indent) => Levels((VisibleColumn(indent) / TabSize) + 1);

	public string Unshift(ReadOnlySpan<char> indent) => Levels(Math.Max(0, VisibleColumn(indent) - 1) / TabSize);

	private string Levels(int count) => InsertSpaces ? new string(' ', count * TabSize) : new string('\t', count);

	public string Normalize(string text) {
		int length = LeadingWhitespace(text).Length;
		int width = VisibleColumn(text.AsSpan(0, length));
		string indent = InsertSpaces ? new string(' ', width) : new string('\t', width / TabSize) + new string(' ', width % TabSize);
		return string.Concat(indent, text.AsSpan(length));
	}

	public static ReadOnlySpan<char> LeadingWhitespace(ReadOnlySpan<char> text) {
		int length = text.IndexOfAnyExcept(' ', '\t');
		return length < 0 ? text : text[..length];
	}

	public static IndentOptions For(TextSnapshot snapshot, LanguageDefinition language) {
		Settings settings = Settings.Current;
		string? id = language.GrammarId;
		bool spaces = settings.GetBoolean("editor.insertSpaces", id) ?? id is not ("go" or "makefile");
		int size = id == "yaml" ? 2 : Math.Max(1, settings.TabSize);

		return settings.GetBoolean("editor.detectIndentation", id) == false ? new IndentOptions(size, spaces) : Guess(snapshot, new IndentOptions(size, spaces));
	}

	public static IndentOptions Guess(TextSnapshot snapshot, in IndentOptions fallback) {
		int lines = Math.Min(snapshot.LineCount, GuessedLines);
		int tabbed = 0;
		int spaced = 0;
		Span<int> widths = stackalloc int[9];
		Span<char> previous = stackalloc char[LongestIndent];
		Span<char> current = stackalloc char[LongestIndent];
		int previousLength = 0;
		TextSpan previousLine = default;

		for (int line = 0; line < lines; line++) {
			TextSpan span = snapshot.GetLineSpan(line);
			int read = Math.Min(span.Length, LongestIndent);
			snapshot.CopyTo(span.Start, read, current);
			int indent = current[..read].IndexOfAnyExcept(' ', '\t');

			if (indent < 0) continue;

			ReadOnlySpan<char> whitespace = current[..indent];

			if (whitespace.Contains('\t')) tabbed++;
			else if (indent > 1) spaced++;

			int difference = Difference(previous[..previousLength], whitespace, out int alignment);
			bool aligned = difference > 0 && alignment > 0 && alignment <= previousLine.Length && alignment == indent && snapshot[previousLine.Start + alignment - 1] == ' ' && snapshot[previousLine.End - 1] == ',';

			if (aligned && !(fallback.InsertSpaces && fallback.TabSize == difference)) continue;

			if (difference is >= 0 and <= 8) widths[difference]++;

			whitespace.CopyTo(previous);
			previousLength = indent;
			previousLine = span;
		}

		bool spaces = tabbed == spaced ? fallback.InsertSpaces : tabbed < spaced;

		if (!spaces) return new IndentOptions(fallback.TabSize, false);

		int size = fallback.TabSize;
		int best = 0;

		foreach (int candidate in GuessOrder) {
			if (widths[candidate] <= best) continue;

			best = widths[candidate];
			size = candidate;
		}

		if (size == 4 && widths[2] > 0 && widths[2] >= widths[4] * 2 / 3f) size = 2;

		return new IndentOptions(size, true);
	}

	private static int Difference(ReadOnlySpan<char> left, ReadOnlySpan<char> right, out int alignment) {
		alignment = 0;
		int common = left.CommonPrefixLength(right);
		int leftSpaces = left[common..].Count(' ');
		int leftTabs = left.Length - common - leftSpaces;
		int rightSpaces = right[common..].Count(' ');
		int rightTabs = right.Length - common - rightSpaces;

		if ((leftSpaces > 0 && leftTabs > 0) || (rightSpaces > 0 && rightTabs > 0)) return 0;

		int tabs = Math.Abs(leftTabs - rightTabs);
		int spaces = Math.Abs(leftSpaces - rightSpaces);

		if (tabs == 0) {
			alignment = rightSpaces;
			return spaces;
		}

		return spaces % tabs == 0 ? spaces / tabs : 0;
	}
}
