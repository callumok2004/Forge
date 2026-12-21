namespace Forge.Language;

public readonly record struct NullReceiver(int Start, int Length, string Expression, bool HasSideEffects);

public static class NullReceivers
{
	private static readonly HashSet<string> Keywords = ["await", "return", "throw", "new", "in", "is", "as", "out", "ref", "var", "if", "while", "for", "foreach", "switch", "using", "lock", "case", "when", "typeof", "nameof", "sizeof", "default", "checked", "unchecked", "null", "true", "false", "int", "string", "bool", "float", "double", "long", "byte", "char", "object", "decimal", "short", "uint", "ulong", "ushort", "sbyte", "nint", "nuint", "global"];

	public static List<NullReceiver> Find(ReadOnlySpan<char> text) {
		List<NullReceiver> found = [];
		Scan(text, 0, StatementEnd(text), found);
		found.Sort(static (left, right) => left.Start != right.Start ? left.Start.CompareTo(right.Start) : left.Length.CompareTo(right.Length));
		return found;
	}

	private static int StatementEnd(ReadOnlySpan<char> text) {
		int depth = 0;

		for (int i = 0; i < text.Length; i++) {
			if (SkipLiteral(text, ref i)) continue;

			switch (text[i]) {
				case '(' or '[':
					depth++;
					break;

				case ')' or ']':
					depth--;
					break;

				case ';' when depth <= 0:
					return i;

				case '{' or '}' when depth <= 0:
					return i;
			}
		}

		return text.Length;
	}

	private static bool SkipLiteral(ReadOnlySpan<char> text, ref int index) {
		if (text[index..].StartsWith("//")) {
			int line = text[index..].IndexOf('\n');
			index = line < 0 ? text.Length : index + line;
			return true;
		}

		if (text[index..].StartsWith("/*")) {
			int close = text[(index + 2)..].IndexOf("*/");
			index = close < 0 ? text.Length : index + close + 3;
			return true;
		}

		if (text[index] is not ('"' or '\'')) return false;

		char quote = text[index];
		int run = 0;

		while (index + run < text.Length && text[index + run] == '"') run++;

		if (run >= 3) {
			int close = text[(index + run)..].IndexOf(new string('"', run));
			index = close < 0 ? text.Length : index + (run * 2) + close - 1;
			return true;
		}

		bool verbatim = index > 0 && (text[index - 1] == '@' || (index > 1 && text[index - 1] == '$' && text[index - 2] == '@'));
		index++;

		while (index < text.Length && text[index] != quote) {
			if (text[index] == '\\' && !verbatim) index++;

			index++;
		}

		return true;
	}

	private static void Scan(ReadOnlySpan<char> text, int start, int end, List<NullReceiver> found) {
		string previous = string.Empty;

		for (int i = start; i < end; i++) {
			if (SkipLiteral(text, ref i)) {
				previous = string.Empty;
				continue;
			}

			if (!IsIdentifierStart(text[i])) {
				if (!char.IsWhiteSpace(text[i])) previous = string.Empty;

				continue;
			}

			int after = Identifier(text, i, end);
			string word = new(text[i..after]);

			if (Keywords.Contains(word)) {
				previous = word;
				i = after - 1;
				continue;
			}

			i = Chain(text, i, after, end, previous == "new", previous == "in", found) - 1;
			previous = word;
		}
	}

	private static int Chain(ReadOnlySpan<char> text, int start, int after, int end, bool created, bool enumerated, List<NullReceiver> found) {
		bool effects = false;

		while (true) {
			int next = SkipSpace(text, after, end);

			if (next >= end) break;

			char character = text[next];

			if (character == '!' && next + 1 < end && text[next + 1] is '.' or '[') {
				after = next + 1;
				continue;
			}

			bool conditional = character == '?' && next + 1 < end && (text[next + 1] == '[' || (text[next + 1] == '.' && !(next + 2 < end && char.IsAsciiDigit(text[next + 2]))));

			if (conditional) {
				next++;
				character = text[next];
			}

			if (character == '.' && !(next + 1 < end && text[next + 1] == '.')) {
				int name = SkipSpace(text, next + 1, end);

				if (name >= end || !IsIdentifierStart(text[name])) break;
				if (!conditional && !created) Add(text, start, after, effects, found);

				after = Identifier(text, name, end);
				continue;
			}

			if (character is '(' or '[') {
				int close = Close(text, next, end);

				if (character == '[' && !conditional && !created) Add(text, start, after, effects, found);

				Scan(text, next + 1, close, found);
				effects |= character == '(' || HasEffects(text[(next + 1)..close]);
				after = Math.Min(close + 1, end);
				created = false;
				continue;
			}

			if (character == '<' && GenericEnd(text, next, end) is var generic and > 0) {
				after = generic;
				continue;
			}

			break;
		}

		if (enumerated) Add(text, start, after, effects, found);

		return after;
	}

	private static void Add(ReadOnlySpan<char> text, int start, int end, bool effects, List<NullReceiver> found) {
		ReadOnlySpan<char> expression = text[start..end].TrimEnd().TrimEnd('!');

		if (expression is "this" or "base") return;

		found.Add(new NullReceiver(start, expression.Length, new string(expression), effects));
	}

	private static bool HasEffects(ReadOnlySpan<char> text) => text.Contains('(') || text.Contains("++", StringComparison.Ordinal) || text.Contains("--", StringComparison.Ordinal) || text.Contains('=');

	private static int GenericEnd(ReadOnlySpan<char> text, int open, int end) {
		int depth = 0;

		for (int i = open; i < end; i++) {
			if (text[i] == '<') depth++;
			else if (text[i] == '>' && --depth == 0) {
				int next = SkipSpace(text, i + 1, end);
				return next < end && text[next] is '(' or '.' ? i + 1 : -1;
			}
			else if (!char.IsLetterOrDigit(text[i]) && text[i] is not ('_' or ',' or ' ' or '.' or '?' or '[' or ']' or ':')) return -1;
		}

		return -1;
	}

	private static int Close(ReadOnlySpan<char> text, int open, int end) {
		int depth = 0;

		for (int i = open; i < end; i++) {
			if (SkipLiteral(text, ref i)) continue;
			if (text[i] is '(' or '[' or '{') depth++;
			else if (text[i] is ')' or ']' or '}' && --depth == 0) return i;
		}

		return end;
	}

	private static bool IsIdentifierStart(char character) => char.IsLetter(character) || character is '_' or '@';

	private static int Identifier(ReadOnlySpan<char> text, int start, int end) {
		int index = start + 1;

		while (index < end && (char.IsLetterOrDigit(text[index]) || text[index] == '_')) index++;

		return index;
	}

	private static int SkipSpace(ReadOnlySpan<char> text, int index, int end) {
		while (index < end && char.IsWhiteSpace(text[index])) index++;

		return index;
	}

	public static async Task<IReadOnlyList<NullReceiver>> ResolveAsync(string statement, Func<string, Task<string?>> evaluate) {
		List<NullReceiver> receivers = Find(statement);
		List<NullReceiver> nulls = [];
		List<NullReceiver> unknown = [];
		HashSet<string> seen = [];

		foreach (NullReceiver receiver in receivers) {
			if (!seen.Add(receiver.Expression)) continue;

			if (receiver.HasSideEffects) unknown.Add(receiver);
			else if (await evaluate(receiver.Expression).ConfigureAwait(false) == "null") nulls.Add(receiver);
		}

		return nulls.Count > 0 ? nulls : unknown.Count == 1 ? unknown : [];
	}

	public static string Describe(IReadOnlyList<NullReceiver> receivers) => receivers switch {
		[{ HasSideEffects: true } only] => $"{Collapse(only.Expression)} returned null.",
		[var only] => $"{Collapse(only.Expression)} was null.",
		_ => $"{string.Join(" or ", receivers.Select(static receiver => Collapse(receiver.Expression)))} was null.",
	};

	private static string Collapse(string expression) => string.Join(' ', expression.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
