using Forge.Text;

namespace Forge.Syntax;

public sealed class Highlighter(LanguageDefinition language)
{
	private const int CatchUpBudget = 20_000;

	private readonly List<Token> _tokens = [];
	private readonly List<Token> _discard = [];

	private LineState[] _startStates = new LineState[1024];
	private char[] _scratch = new char[512];

	private int _validUpTo;

	public LanguageDefinition Language { get; private set; } = language;

	public bool IsEnabled => Language != Languages.PlainText;

	public void SetLanguage(LanguageDefinition language) {
		Language = language;
		_validUpTo = 0;
		_grammarValidUpTo = 0;
		_grammarChecked = false;
		_grammar = null;

		InvalidateFrom(0);
	}

	public void InvalidateFrom(int line) {
		line = Math.Max(0, line);

		_validUpTo = Math.Min(_validUpTo, line);
		_grammarValidUpTo = Math.Min(_grammarValidUpTo, line);
		_grammarKnownUpTo = _grammarValidUpTo;
		_dirtyEnd = -1;
		MarkChanged(line, int.MaxValue);

		for (int i = 0; i < _colorCache.Length; i++) {
			if (_colorCache[i] is { } entry && entry.Line >= line) entry.Line = -1;
		}
	}

	public void Edit(int first, int removed, int inserted) {
		int delta = inserted - removed;

		if (_changedFrom <= _changedTo && _changedTo != int.MaxValue && _changedTo > first + removed) _changedTo += delta;

		MarkChanged(first, HasGrammar ? first + inserted : int.MaxValue);
		_validUpTo = Math.Min(_validUpTo, first);

		for (int i = 0; i < _colorCache.Length; i++) {
			if (_colorCache[i] is not { Line: >= 0 } entry) continue;

			if (entry.Split || (entry.Line >= first && entry.Line <= first + removed)) {
				if (entry.Split) MarkChanged(entry.Line > first + removed ? entry.Line + delta : entry.Line, 0);

				entry.Line = -1;
			}
		}

		if (delta != 0) ShiftColors(first + removed, delta);

		if (first > _grammarKnownUpTo) return;

		if (_grammarValidUpTo < _grammarKnownUpTo) _dirtyEnd = Math.Max(_dirtyEnd, _grammarValidUpTo);
		if (_dirtyEnd > first + removed) _dirtyEnd += delta;

		_dirtyEnd = Math.Max(_dirtyEnd, first + inserted);
		_grammarValidUpTo = Math.Min(_grammarValidUpTo, first);

		int source = first + removed + 1;

		if (source > _grammarKnownUpTo) {
			_grammarKnownUpTo = _grammarValidUpTo;
			_dirtyEnd = -1;
			return;
		}

		if (delta == 0) return;

		EnsureGrammarCapacity(_grammarKnownUpTo + delta + 1);
		Array.Copy(_grammarStates, source, _grammarStates, source + delta, _grammarKnownUpTo - source + 1);
		_grammarKnownUpTo += delta;
	}

	private void ShiftColors(int after, int delta) {
		int source = after + 1;
		int end = _colorCache.Length;

		while (end > source && _colorCache[end - 1] is null) end--;

		for (int i = source + delta; i < Math.Min(source, _colorCache.Length); i++) Drop(ref _colorCache[i]);

		if (end <= source) return;

		EnsureColorCapacity(end + delta);
		Array.Copy(_colorCache, source, _colorCache, source + delta, end - source);

		if (delta < 0) Array.Clear(_colorCache, end + delta, -delta);
		else Array.Clear(_colorCache, source, delta);

		for (int i = source + delta; i < end + delta; i++) {
			if (_colorCache[i] is { Line: >= 0 } entry) entry.Line = i;
		}
	}

	private void Drop(ref CachedLine? entry) {
		if (entry is null) return;

		entry = null;
		_colorCount--;
	}

	private void EnsureColorCapacity(int required) {
		if (required > _colorCache.Length) Array.Resize(ref _colorCache, Math.Max(required, _colorCache.Length * 2));
	}

	private void TrimColors() {
		long oldest = _colorClock - (ColorCacheLines / 2);

		for (int i = 0; i < _colorCache.Length; i++) {
			if (_colorCache[i] is { } entry && entry.Used < oldest) Drop(ref _colorCache[i]);
		}
	}

	private int _changedFrom = int.MaxValue;
	private int _changedTo = -1;

	private void MarkChanged(int from, int to) {
		_changedFrom = Math.Min(_changedFrom, from);
		_changedTo = Math.Max(_changedTo, Math.Max(from, to));
	}

	public bool TakeChanged(TextSnapshot snapshot, int upTo, out int from, out int to) {
		if (GrammarFor() is { } tokenizer) EnsureGrammarStates(snapshot, tokenizer, Math.Min(upTo, snapshot.LineCount - 1));

		from = _changedFrom;
		to = Math.Min(_changedTo, snapshot.LineCount - 1);
		_changedFrom = int.MaxValue;
		_changedTo = -1;
		return from <= to;
	}

	#region TextMate

	private TextMate.GrammarTokenizer? _grammar;
	private bool _grammarChecked;
	private TextMate.GrammarState[] _grammarStates = new TextMate.GrammarState[1024];
	private int _grammarValidUpTo;
	private int _grammarKnownUpTo;
	private int _dirtyEnd = -1;

	private readonly List<TextMate.ScopedToken> _scoped = [];

	public readonly record struct ColoredToken(int Start, int Length, Theming.Color Color);

	private const int ColorCacheLines = 16_384;

	private CachedLine?[] _colorCache = [];
	private int _colorCount;
	private long _colorClock;

	private sealed class CachedLine
	{
		public int Line = -1;
		public long Used;
		public bool Split;
		public TextMate.GrammarState? Start;

		public readonly List<ColoredToken> Tokens = [];
	}

	private CachedLine ColorEntry(int line) {
		EnsureColorCapacity(line + 1);

		if (_colorCache[line] is not { } entry) {
			if (_colorCount >= ColorCacheLines) TrimColors();

			_colorCache[line] = entry = new CachedLine();
			_colorCount++;
		}

		entry.Used = ++_colorClock;
		return entry;
	}

	private TextMate.GrammarTokenizer? GrammarFor() {
		if (_grammarChecked) return _grammar;

		_grammarChecked = true;

		_grammar = TextMate.Grammars.For(Language) is { } grammar
			? new TextMate.GrammarTokenizer(grammar)
			: null;

		return _grammar;
	}

	public bool HasGrammar => GrammarFor() is not null;

	public List<ColoredToken>? ColorLine(TextSnapshot snapshot, int line) {
		if (GrammarFor() is not { } tokenizer) return null;

		CachedLine entry = ColorEntry(line);

		EnsureGrammarStates(snapshot, tokenizer, line);

		TextMate.GrammarState start = StartOf(line);

		if (entry.Line == line && ReferenceEquals(entry.Start, start)) return entry.Tokens;

		TextSpan span = snapshot.GetLineSpan(line);
		_scoped.Clear();
		TextMate.GrammarState end = tokenizer.Tokenize(GrammarLine(snapshot, span), start, _scoped);

		if (line == _grammarValidUpTo) Record(line, end);

		entry.Tokens.Clear();

		foreach (TextMate.ScopedToken token in _scoped) {
			int length = Math.Min(token.Length, span.Length - token.Start);

			if (length <= 0) continue;

			entry.Tokens.Add(new ColoredToken(token.Start, length, TextMate.Grammars.ColorFor(token.Scopes)));
		}

		entry.Split = Language.GrammarId == "csharp" && ColorSplitDeclaration(snapshot, line, span, entry.Tokens);
		entry.Start = start;
		entry.Line = line;
		return entry.Tokens;
	}

	private static readonly System.Text.RegularExpressions.Regex SplitName = new(@"^\s*(@?[_\p{L}][_\p{L}\p{Nd}]*)\s*(<[^>]*>)?\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
	private static readonly System.Text.RegularExpressions.Regex DeclarationEnd = new(@"\b(class|struct|interface|record|enum)\s*$", System.Text.RegularExpressions.RegexOptions.Compiled);
	private static readonly System.Text.RegularExpressions.Regex BaseList = new(@"^\s*:", System.Text.RegularExpressions.RegexOptions.Compiled);
	private static readonly System.Text.RegularExpressions.Regex TypeName = new(@"@?[_\p{L}][_\p{L}\p{Nd}]*", System.Text.RegularExpressions.RegexOptions.Compiled);

	private static readonly string[] ClassNameScopes = ["source.cs", "entity.name.type.class.cs"];
	private static readonly string[] BaseTypeScopes = ["source.cs", "entity.other.inherited-class.cs"];

	private static bool ColorSplitDeclaration(TextSnapshot snapshot, int line, TextSpan span, List<ColoredToken> tokens) {
		string text = snapshot.GetText(span);
		bool name = SplitName.IsMatch(text);
		bool bases = !name && BaseList.IsMatch(text);

		if (!name && !bases) return false;

		int previous = line - 1;

		for (; previous >= 0 && line - previous <= 32; previous--) {
			string candidate = snapshot.GetText(snapshot.GetLineSpan(previous)).Trim();

			if (candidate.Length == 0 || candidate[0] == '#') continue;

			if (bases && SplitName.IsMatch(candidate)) continue;

			break;
		}

		if (previous < 0 || !DeclarationEnd.IsMatch(snapshot.GetText(snapshot.GetLineSpan(previous)))) return true;

		if (name) {
			System.Text.RegularExpressions.Match match = SplitName.Match(text);
			Recolor(tokens, match.Groups[1].Index, match.Groups[1].Length, TextMate.Grammars.ColorFor(ClassNameScopes));
			return true;
		}

		Theming.Color color = TextMate.Grammars.ColorFor(BaseTypeScopes);

		foreach (System.Text.RegularExpressions.Match match in TypeName.Matches(text, text.IndexOf(':') + 1)) {
			if (match.Value is "where" or "new" or "class" or "struct" or "unmanaged" or "notnull") break;

			Recolor(tokens, match.Index, match.Length, color);
		}

		return true;
	}

	private static void Recolor(List<ColoredToken> tokens, int start, int length, Theming.Color color) {
		int end = start + length;
		List<ColoredToken> result = [with(tokens.Count + 2)];

		foreach (ColoredToken token in tokens) {
			int tokenEnd = token.Start + token.Length;

			if (tokenEnd <= start || token.Start >= end) {
				result.Add(token);
				continue;
			}

			if (token.Start < start) result.Add(new ColoredToken(token.Start, start - token.Start, token.Color));

			if (tokenEnd > end) result.Add(new ColoredToken(end, tokenEnd - end, token.Color));
		}

		result.Add(new ColoredToken(start, length, color));
		result.Sort(static (a, b) => a.Start.CompareTo(b.Start));
		tokens.Clear();
		tokens.AddRange(result);
	}

	private static readonly System.Text.RegularExpressions.Regex StandardTokenScope = new(@"\b(comment|string|regex|meta\.embedded)\b", System.Text.RegularExpressions.RegexOptions.Compiled);

	public bool IsCommentAt(TextSnapshot snapshot, int line, int column) => KindAt(snapshot, line, column) == StandardToken.Comment;

	public StandardToken KindAt(TextSnapshot snapshot, int line, int column) {
		List<(int Start, int End, StandardToken Kind)> tokens = [];
		StandardTokens(snapshot, line, tokens);
		return KindAt(tokens, column);
	}

	public StandardToken KindIfInserting(TextSnapshot snapshot, int line, int column, char character) {
		TextSpan span = snapshot.GetLineSpan(line);
		List<(int Start, int End, StandardToken Kind)> tokens = [];
		StandardTokens(snapshot, line, snapshot.GetText(span).Insert(column, character.ToString()), tokens);
		return KindAt(tokens, column);
	}

	public void StandardTokens(TextSnapshot snapshot, int line, List<(int Start, int End, StandardToken Kind)> into) => StandardTokens(snapshot, line, snapshot.GetText(snapshot.GetLineSpan(line)), into);

	private void StandardTokens(TextSnapshot snapshot, int line, string text, List<(int Start, int End, StandardToken Kind)> into) {
		into.Clear();

		if (GrammarFor() is not { } tokenizer) {
			if (!IsEnabled) return;

			EnsureStates(snapshot, line);
			List<Token> plain = [];
			CodeTokenizer.Tokenize(text, line < _validUpTo ? _startStates[line] : LineState.Normal, Language, plain);

			foreach (Token token in plain) {
				StandardToken kind = token.Kind switch {
					TokenKind.Comment or TokenKind.DocComment => StandardToken.Comment,
					TokenKind.String or TokenKind.StringEscape => StandardToken.String,
					_ => StandardToken.Other,
				};

				into.Add((token.Start, token.End, kind));
			}

			return;
		}

		EnsureGrammarStates(snapshot, tokenizer, line);
		List<TextMate.ScopedToken> scoped = [];
		tokenizer.Tokenize(text + '\n', StartOf(line), scoped);

		foreach (TextMate.ScopedToken token in scoped) {
			int end = Math.Min(token.Start + token.Length, text.Length);
			if (end > token.Start) into.Add((token.Start, end, KindOf(token.Scopes)));
		}
	}

	private static StandardToken KindAt(List<(int Start, int End, StandardToken Kind)> tokens, int column) {
		foreach ((int start, int end, StandardToken kind) in tokens)
			if (column >= start && column < end) return kind;

		return StandardToken.Other;
	}

	private static StandardToken KindOf(IReadOnlyList<string> scopes) {
		for (int i = scopes.Count - 1; i >= 0; i--) {
			System.Text.RegularExpressions.Match match = StandardTokenScope.Match(scopes[i]);

			if (!match.Success) continue;

			return match.ValueSpan switch {
				"comment" => StandardToken.Comment,
				"string" => StandardToken.String,
				"regex" => StandardToken.Regex,
				_ => StandardToken.Other,
			};
		}

		return StandardToken.Other;
	}

	private string GrammarLine(TextSnapshot snapshot, TextSpan span) {
		EnsureScratch(span.Length + 1);
		snapshot.CopyTo(span.Start, span.Length, _scratch);
		_scratch[span.Length] = '\n';
		return new string(_scratch, 0, span.Length + 1);
	}

	private TextMate.GrammarState StartOf(int line) => line <= _grammarValidUpTo && line < _grammarStates.Length ? _grammarStates[line] ?? TextMate.GrammarState.Root : TextMate.GrammarState.Root;

	private void EnsureGrammarCapacity(int required) {
		if (required <= _grammarStates.Length) return;

		int capacity = _grammarStates.Length;

		while (capacity < required) capacity *= 2;

		Array.Resize(ref _grammarStates, capacity);
	}

	private void EnsureGrammarStates(TextSnapshot snapshot, TextMate.GrammarTokenizer tokenizer, int targetLine) {
		if (targetLine <= _grammarValidUpTo) return;

		EnsureGrammarCapacity(snapshot.LineCount + 1);

		int limit = Math.Min(Math.Min(targetLine, snapshot.LineCount), _grammarValidUpTo + CatchUpBudget);

		while (_grammarValidUpTo < limit) {
			int line = _grammarValidUpTo;
			_scoped.Clear();
			Record(line, tokenizer.Tokenize(GrammarLine(snapshot, snapshot.GetLineSpan(line)), StartOf(line), _scoped));
		}
	}

	private void Record(int line, TextMate.GrammarState end) {
		int next = line + 1;
		EnsureGrammarCapacity(next + 1);

		if (next <= _grammarKnownUpTo && line >= _dirtyEnd && TextMate.GrammarState.Same(_grammarStates[next], end)) _grammarValidUpTo = _grammarKnownUpTo;
		else {
			_grammarStates[next] = end;
			_grammarValidUpTo = next;
			MarkChanged(next, next);
		}

		if (_grammarValidUpTo < _grammarKnownUpTo) return;

		_grammarKnownUpTo = _grammarValidUpTo;
		_dirtyEnd = -1;
	}

	#endregion

	public List<Token> TokenizeLine(TextSnapshot snapshot, int line) {
		_tokens.Clear();

		if (!IsEnabled) return _tokens;

		EnsureStates(snapshot, line);

		TextSpan span = snapshot.GetLineSpan(line);
		EnsureScratch(span.Length);
		snapshot.CopyTo(span.Start, span.Length, _scratch);

		LineState start = line < _validUpTo ? _startStates[line] : LineState.Normal;
		CodeTokenizer.Tokenize(_scratch.AsSpan(0, span.Length), start, Language, _tokens);
		return _tokens;
	}

	private void EnsureStates(TextSnapshot snapshot, int targetLine) {
		if (targetLine < _validUpTo) return;

		EnsureStateCapacity(snapshot.LineCount);

		int limit = Math.Min(targetLine + 1, _validUpTo + CatchUpBudget);

		List<Token> discard = _discard;

		for (int line = _validUpTo; line < limit && line < snapshot.LineCount; line++) {
			TextSpan span = snapshot.GetLineSpan(line);
			EnsureScratch(span.Length);
			snapshot.CopyTo(span.Start, span.Length, _scratch);

			LineState start = _startStates[line];
			discard.Clear();
			LineState end = CodeTokenizer.Tokenize(_scratch.AsSpan(0, span.Length), start, Language, discard);

			if (line + 1 < _startStates.Length) _startStates[line + 1] = end;
		}

		_validUpTo = Math.Max(_validUpTo, limit);
	}

	private void EnsureStateCapacity(int lineCount) {
		if (lineCount + 1 <= _startStates.Length) return;

		int capacity = _startStates.Length;
		while (capacity < lineCount + 1) capacity *= 2;

		Array.Resize(ref _startStates, capacity);
	}

	private void EnsureScratch(int required) {
		if (required <= _scratch.Length) return;

		int capacity = _scratch.Length;
		while (capacity < required) capacity *= 2;

		_scratch = new char[capacity];
	}
}
