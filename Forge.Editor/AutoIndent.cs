using Forge.Syntax;
using Forge.Text;

namespace Forge.Editor;

internal readonly record struct EnterEdit(IndentAction Action, string Append, string Indentation);

internal sealed class AutoIndent(TextSnapshot snapshot, Highlighter highlighter, LanguageConfiguration configuration, IndentOptions options)
{
	private readonly record struct Inherited(string Indentation, bool Indent);

	private readonly List<(int Start, int End, StandardToken Kind)> _tokens = [];

	private int _replacedLine = -1;
	private string _replacement = string.Empty;

	private string Line(int line) => line == _replacedLine ? _replacement : snapshot.GetText(snapshot.GetLineSpan(line));

	private string Leading(int line) => IndentOptions.LeadingWhitespace(Line(line)).ToString();

	private string Processed(int line) => line == _replacedLine ? _replacement : Processed(line, 0, snapshot.GetLineSpan(line).Length);

	public string Processed(int line, int start, int end) {
		string text = snapshot.GetText(snapshot.GetLineSpan(line));
		highlighter.StandardTokens(snapshot, line, _tokens);

		if (!_tokens.Exists(static token => token.Kind != StandardToken.Other)) return text[start..end];

		System.Text.StringBuilder result = new(end - start);
		int at = start;

		foreach ((int from, int to, StandardToken kind) in _tokens) {
			int first = Math.Max(from, start);
			int last = Math.Min(to, end);

			if (first >= last) continue;

			result.Append(text, at, first - at);
			at = last;

			string part = text[first..last];

			if (kind != StandardToken.Other) {
				foreach ((string open, string close) in configuration.Brackets) part = part.Replace(open, string.Empty, StringComparison.Ordinal).Replace(close, string.Empty, StringComparison.Ordinal);
			}

			result.Append(part);
		}

		return result.Append(text, at, end - at).ToString();
	}

	private static bool EndsWithOpen(ReadOnlySpan<char> text, ReadOnlySpan<char> open) {
		text = text.TrimEnd();

		return text.EndsWith(open, StringComparison.Ordinal) && (!IsWord(open[0]) || text.Length == open.Length || !IsWord(text[^(open.Length + 1)]));
	}

	private static bool StartsWithClose(ReadOnlySpan<char> text, ReadOnlySpan<char> close) {
		text = text.TrimStart();

		return text.StartsWith(close, StringComparison.Ordinal) && (!IsWord(close[^1]) || text.Length == close.Length || !IsWord(text[close.Length]));
	}

	private static bool IsWord(char character) => char.IsAsciiLetterOrDigit(character) || character == '_';

	private bool OnEnter(string previous, string before, string after, out IndentAction action, out string append, out int remove) {
		append = string.Empty;
		remove = 0;

		foreach (EnterRule rule in configuration.EnterRules) {
			if (!rule.Before.IsMatch(before) || rule.After?.IsMatch(after) == false || rule.PreviousLine?.IsMatch(previous) == false) continue;

			(action, append, remove) = (rule.Action, rule.Append, rule.Remove);
			return true;
		}

		foreach ((string open, string close) in configuration.Brackets) {
			action = IndentAction.IndentOutdent;
			if (EndsWithOpen(before, open) && StartsWithClose(after, close)) return true;
		}

		foreach ((string open, _) in configuration.Brackets) {
			action = IndentAction.Indent;
			if (EndsWithOpen(before, open)) return true;
		}

		action = IndentAction.None;
		return false;
	}

	public bool TryEnter(int line, int column, int endLine, int endColumn, out EnterEdit edit) {
		edit = default;
		string previous = line > 0 ? Processed(line - 1) : string.Empty;
		string before = Processed(line, 0, column);
		string after = Processed(endLine, endColumn, snapshot.GetLineSpan(endLine).Length);

		if (!OnEnter(previous, before, after, out IndentAction action, out string append, out int remove)) return false;

		if (append.Length == 0) append = action is IndentAction.Indent or IndentAction.IndentOutdent ? "\t" : string.Empty;
		else if (action == IndentAction.Indent) append = "\t" + append;

		string indentation = Leading(line);
		if (indentation.Length > column) indentation = indentation[..column];
		if (remove > 0) indentation = indentation[..Math.Max(0, indentation.Length - remove)];

		edit = new EnterEdit(action, append, indentation);
		return true;
	}

	private int PrecedingLine(int line, IndentRules rules) {
		for (int prior = line - 1; prior >= 0; prior--)
			if (!string.IsNullOrWhiteSpace(Line(prior)) && !rules.ShouldIgnore(Processed(prior))) return prior;

		return -1;
	}

	private Inherited? Inherit(int line, bool honorIntentional) {
		if (configuration.IndentRules is not { } rules) return null;

		if (line <= 0) return new Inherited(string.Empty, false);

		int nonEmpty = line - 1;
		while (nonEmpty >= 0 && Line(nonEmpty).Length == 0) nonEmpty--;

		if (nonEmpty < 0) return new Inherited(string.Empty, false);

		int preceding = PrecedingLine(line, rules);
		if (preceding < 0) return null;

		string text = Processed(preceding);

		if (rules.ShouldIncrease(text) || rules.ShouldIndentNextLine(text)) return new Inherited(Leading(preceding), true);

		if (rules.ShouldDecrease(text) || preceding == 0) return new Inherited(Leading(preceding), false);

		string earlier = Line(preceding - 1);

		if (!rules.ShouldIncrease(earlier) && !rules.ShouldDecrease(earlier) && rules.ShouldIndentNextLine(earlier)) return new Inherited(Leading(FirstOfRun(preceding - 1, rules)), false);

		if (honorIntentional) return new Inherited(Leading(preceding), false);

		for (int i = preceding; i >= 0; i--) {
			string candidate = Processed(i);

			if (rules.ShouldIncrease(candidate)) return new Inherited(Leading(i), true);
			if (rules.ShouldIndentNextLine(candidate)) return new Inherited(Leading(FirstOfRun(i, rules)), false);
			if (rules.ShouldDecrease(candidate)) return new Inherited(Leading(i), false);
		}

		return new Inherited(Leading(0), false);
	}

	private int FirstOfRun(int line, IndentRules rules) {
		int stop = line - 1;
		while (stop >= 0 && rules.ShouldIndentNextLine(Processed(stop))) stop--;

		return stop + 1;
	}

	public string? ForEnter(int line, int column, int endLine, int endColumn) {
		if (configuration.IndentRules is not { } rules) return null;

		string before = Processed(line, 0, column);
		string after = Processed(endLine, endColumn, snapshot.GetLineSpan(endLine).Length);

		(_replacedLine, _replacement) = (line, before);
		Inherited? inherited = Inherit(line + 1, honorIntentional: true);
		_replacedLine = -1;

		if (inherited is not { } found) return IndentOptions.LeadingWhitespace(before).ToString();

		string indentation = found.Indent ? options.Shift(found.Indentation) : found.Indentation;
		return rules.ShouldDecrease(after) ? options.Unshift(indentation) : indentation;
	}

	public string? ForType(int line, int column, int endLine, int endColumn, char character, bool opensPair) {
		if (configuration.IndentRules is not { } rules) return null;

		string before = Processed(line, 0, column);
		string after = Processed(endLine, endColumn, snapshot.GetLineSpan(endLine).Length);
		string around = before + after;
		string typed = before + character + after;

		if (!rules.ShouldDecrease(around) && rules.ShouldDecrease(typed)) {
			if (Inherit(line, honorIntentional: false) is not { } inherited) return null;

			return inherited.Indent ? inherited.Indentation : options.Unshift(inherited.Indentation);
		}

		if (line == 0 || line != endLine || column != endColumn || !opensPair || !string.IsNullOrWhiteSpace(around)) return null;

		if (!rules.ShouldIndentNextLine(Line(line - 1)) || !rules.ShouldIncrease(typed) || Inherit(line, honorIntentional: false) is not { } outer) return null;

		return options.Shift(outer.Indentation) == Leading(line) ? outer.Indentation : null;
	}

	public string? ForBlankLine(int line) {
		if (Inherit(line, honorIntentional: false) is { } inherited) return inherited.Indent ? options.Shift(inherited.Indentation) : inherited.Indentation;

		int previous = line - 1;
		while (previous >= 0 && string.IsNullOrWhiteSpace(Line(previous))) previous--;

		if (previous < 0) return null;

		int length = snapshot.GetLineSpan(previous).Length;

		return TryEnter(previous, length, previous, length, out EnterEdit edit) ? edit.Indentation + edit.Append : Leading(previous);
	}

	public int MatchingOpenLine(int line, int column, char open, char close) {
		const int Budget = 500;

		long started = Environment.TickCount64;
		int depth = 1;

		for (int at = line; at >= 0; at--) {
			string text = Line(at);
			int length = at == line ? column : text.Length;

			if (text.AsSpan(0, length).IndexOfAny(open, close) < 0) continue;

			if (Environment.TickCount64 - started > Budget) return -1;

			highlighter.StandardTokens(snapshot, at, _tokens);

			for (int i = length - 1; i >= 0; i--) {
				if (text[i] != open && text[i] != close || KindAt(i) != StandardToken.Other) continue;

				depth += text[i] == close ? 1 : -1;
				if (depth == 0) return at;
			}
		}

		return -1;
	}

	private StandardToken KindAt(int column) {
		foreach ((int start, int end, StandardToken kind) in _tokens)
			if (column >= start && column < end) return kind;

		return StandardToken.Other;
	}
}
