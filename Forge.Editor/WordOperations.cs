namespace Forge.Editor;

internal static class WordOperations
{
	private const string Separators = "`~!@#$%^&*()-=+[{]}\\|;:'\",.<>/?";

	private enum Class : byte
	{
		Whitespace,
		Regular,
		Separator,
	}

	private readonly record struct Word(int Start, int End, Class Kind, Class Next)
	{
		public bool IsLoneSeparator => Kind == Class.Separator && End - Start == 1 && Next == Class.Regular;
	}

	private static Class ClassOf(char character) => character is ' ' or '\t' ? Class.Whitespace : Separators.Contains(character) ? Class.Separator : Class.Regular;

	public static bool IsWordCharacter(char character) => ClassOf(character) == Class.Regular;

	private static bool Previous(ReadOnlySpan<char> line, int column, out Word word) {
		int end = column;
		while (end > 0 && ClassOf(line[end - 1]) == Class.Whitespace) end--;

		word = default;
		if (end == 0) return false;

		Class kind = ClassOf(line[end - 1]);
		int start = end;
		while (start > 0 && ClassOf(line[start - 1]) == kind) start--;
		while (end < line.Length && ClassOf(line[end]) == kind) end++;

		word = new Word(start, end, kind, start > 0 ? ClassOf(line[start - 1]) : Class.Whitespace);
		return true;
	}

	private static bool Next(ReadOnlySpan<char> line, int column, out Word word) {
		int start = column;
		while (start < line.Length && ClassOf(line[start]) == Class.Whitespace) start++;

		word = default;
		if (start == line.Length) return false;

		Class kind = ClassOf(line[start]);
		int end = start;
		while (end < line.Length && ClassOf(line[end]) == kind) end++;
		while (start > 0 && ClassOf(line[start - 1]) == kind) start--;

		word = new Word(start, end, kind, end < line.Length ? ClassOf(line[end]) : Class.Whitespace);
		return true;
	}

	public static int Left(ReadOnlySpan<char> line, int column) {
		if (!Previous(line, column, out Word word)) return 0;

		if (word.IsLoneSeparator) return Previous(line, word.Start, out Word before) ? before.Start : 0;

		return word.Start;
	}

	public static int Right(ReadOnlySpan<char> line, int column) {
		if (!Next(line, column, out Word word)) return line.Length;

		if (word.IsLoneSeparator) return Next(line, word.End, out Word after) ? after.End : line.Length;

		return word.End;
	}

	public static int DeleteLeft(ReadOnlySpan<char> line, int column) {
		int text = column;
		while (text > 0 && ClassOf(line[text - 1]) == Class.Whitespace) text--;

		if (column - text > 1) return text;

		return Previous(line, column, out Word word) ? word.Start : 0;
	}

	public static int DeleteRight(ReadOnlySpan<char> line, int column) {
		int text = column;
		while (text < line.Length && ClassOf(line[text]) == Class.Whitespace) text++;

		if (text > column) return text;

		return Next(line, column, out Word word) ? word.End : line.Length;
	}

	public static int FirstWord(ReadOnlySpan<char> line) => Next(line, 0, out Word word) ? word.Start : line.Length;
}
