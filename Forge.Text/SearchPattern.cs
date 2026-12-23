using System.Text;

namespace Forge.Text;

public static class SearchPattern
{
	public static string ForAnyLineEnding(string pattern) {
		if (pattern.AsSpan().IndexOfAny('$', '.', '\\') < 0) return pattern;

		bool dotMatchesAll = pattern.Contains("(?s", StringComparison.Ordinal);
		StringBuilder builder = new(pattern.Length + 16);
		bool inClass = false;

		for (int i = 0; i < pattern.Length; i++) {
			char c = pattern[i];

			if (c == '\\' && i + 1 < pattern.Length) {
				char next = pattern[++i];

				if (next == 'n' && !inClass) builder.Append(@"(?:\r?\n)");
				else builder.Append(c).Append(next);

				continue;
			}

			if (inClass) {
				inClass = c != ']';
				builder.Append(c);
			}
			else if (c == '$') builder.Append(@"(?=\r?$)");
			else if (c == '.' && !dotMatchesAll) builder.Append(@"[^\r\n]");
			else {
				builder.Append(c);

				if (c != '[') continue;

				inClass = true;

				if (i + 1 < pattern.Length && pattern[i + 1] == '^') builder.Append(pattern[++i]);
				if (i + 1 < pattern.Length && pattern[i + 1] == ']') builder.Append(pattern[++i]);
			}
		}

		return builder.ToString();
	}

	public static string Unescape(ReadOnlySpan<char> replacement) {
		StringBuilder builder = new(replacement.Length);

		for (int i = 0; i < replacement.Length; i++) {
			if (replacement[i] == '\\' && i + 1 < replacement.Length && replacement[i + 1] is 'n' or 't' or 'r' or '\\') builder.Append(replacement[++i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', _ => '\\' });
			else builder.Append(replacement[i]);
		}

		return builder.ToString();
	}
}
