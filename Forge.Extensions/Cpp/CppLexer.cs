namespace Forge.Extensions.Cpp;

internal ref struct CppLexer
{
	private struct Branch
	{
		public int Start;
		public int End;
		public int Balance;
		public bool Disabled;
	}

	private struct Conditional
	{
		public int FirstBranch;
		public int Balance;
	}

	private readonly ReadOnlySpan<char> _text;
	private readonly List<CppToken> _tokens;
	private readonly List<CppSymbol>? _macros;
	private readonly List<string>? _includes;
	private readonly CppNames? _names;
	private readonly List<Branch> _branches = [];
	private readonly Stack<Conditional> _conditionals = [];

	private int _at;
	private int _line = 1;
	private int _lineStart;
	private int _balance;

	private CppLexer(ReadOnlySpan<char> text, List<CppToken> tokens, List<CppSymbol>? macros, List<string>? includes, CppNames? names) {
		_text = text;
		_tokens = tokens;
		_macros = macros;
		_includes = includes;
		_names = names;
	}

	public static void Tokenize(ReadOnlySpan<char> text, List<CppToken> into) => new CppLexer(text, into, null, null, null).Run();

	public static void Preprocess(ReadOnlySpan<char> text, List<CppToken> into, List<CppSymbol> macros, List<string> includes, CppNames names) => new CppLexer(text, into, macros, includes, names).Run();

	public static bool IsStart(char character) => char.IsAsciiLetter(character) || character is '_' or '$' || character > 127 && char.IsLetter(character);

	public static bool IsPart(char character) => IsStart(character) || char.IsAsciiDigit(character);

	private readonly char Peek(int offset = 1) => _at + offset < _text.Length ? _text[_at + offset] : '\0';

	private void NewLine() {
		_line++;
		_lineStart = _at + 1;
	}

	private void Run() {
		bool lineStart = true;

		while (_at < _text.Length) {
			char character = _text[_at];

			switch (character) {
				case '\n':
					NewLine();
					_at++;
					lineStart = true;
					continue;
				case ' ' or '\t' or '\r' or '\f' or '\v' or '\uFEFF':
					_at++;
					continue;
				case '\\' when Peek() is '\n' or '\r':
					_at++;
					continue;
				case '/' when Peek() == '/':
					SkipLineComment();
					continue;
				case '/' when Peek() == '*':
					SkipBlockComment();
					continue;
				case '#' when lineStart && _macros is not null:
					Directive();
					lineStart = true;
					continue;
			}

			lineStart = false;
			Token(character);
		}

		while (_conditionals.Count > 0) EndConditional();
	}

	private void Token(char character) {
		int start = _at;
		int line = _line;
		int column = _at - _lineStart + 1;

		if (IsStart(character)) {
			ReadIdentifier();

			if (Peek(0) == '"' && _text[start.._at] is "R" or "LR" or "uR" or "UR" or "u8R") {
				SkipRawString();
				_tokens.Add(new CppToken(start, _at - start, line, column, CppTokenKind.String, '"'));
				return;
			}

			_tokens.Add(new CppToken(start, _at - start, line, column, CppTokenKind.Identifier, '\0'));
			return;
		}

		if (char.IsAsciiDigit(character) || (character == '.' && char.IsAsciiDigit(Peek()))) {
			while (_at < _text.Length && (IsPart(_text[_at]) || _text[_at] == '.' || (_text[_at] == '\'' && IsPart(Peek())) || (_text[_at] is '+' or '-' && _text[_at - 1] is 'e' or 'E' && !_text[start..].StartsWith("0x", StringComparison.OrdinalIgnoreCase)))) _at++;

			_tokens.Add(new CppToken(start, _at - start, line, column, CppTokenKind.Number, '0'));
			return;
		}

		if (character is '"' or '\'') {
			SkipQuoted(character);
			_tokens.Add(new CppToken(start, _at - start, line, column, CppTokenKind.String, character));
			return;
		}

		if (character == ':' && Peek() == ':') {
			_at += 2;
			_tokens.Add(new CppToken(start, 2, line, column, CppTokenKind.Scope, ':'));
			return;
		}

		if (character == '-' && Peek() == '>') {
			_at += 2;
			_tokens.Add(new CppToken(start, 2, line, column, CppTokenKind.Arrow, '>'));
			return;
		}

		if (character is '{' or '(') _balance++;
		else if (character is '}' or ')') _balance--;

		_at++;
		_tokens.Add(new CppToken(start, 1, line, column, CppTokenKind.Punctuation, character));
	}

	private void ReadIdentifier() {
		while (_at < _text.Length && IsPart(_text[_at])) _at++;
	}

	private void SkipLineComment() {
		while (_at < _text.Length) {
			int end = _text[_at..].IndexOf('\n');

			if (end < 0) {
				_at = _text.Length;
				return;
			}

			_at += end;

			if (!EndsWithContinuation()) return;

			NewLine();
			_at++;
		}
	}

	private readonly bool EndsWithContinuation() {
		int before = _at - 1;

		if (before >= 0 && _text[before] == '\r') before--;

		return before >= 0 && _text[before] == '\\';
	}

	private void SkipBlockComment() {
		_at += 2;

		while (_at < _text.Length) {
			if (_text[_at] == '*' && Peek() == '/') {
				_at += 2;
				return;
			}

			if (_text[_at] == '\n') NewLine();

			_at++;
		}
	}

	private void SkipQuoted(char quote) {
		_at++;

		while (_at < _text.Length) {
			char character = _text[_at];

			if (character == '\n') return;

			if (character == '\\') {
				_at++;

				if (Peek(0) == '\r') _at++;

				if (Peek(0) == '\n') NewLine();

				if (_at < _text.Length) _at++;

				continue;
			}

			_at++;

			if (character == quote) return;
		}
	}

	private void SkipRawString() {
		int open = _text[_at..].IndexOf('(');

		if (open is < 1 or > 18) {
			SkipQuoted('"');
			return;
		}

		ReadOnlySpan<char> delimiter = _text.Slice(_at + 1, open - 1);
		_at += open + 1;

		while (_at < _text.Length) {
			if (_text[_at] == ')' && _text[(_at + 1)..].StartsWith(delimiter) && Peek(1 + delimiter.Length) == '"') {
				_at += delimiter.Length + 2;
				return;
			}

			if (_text[_at] == '\n') NewLine();

			_at++;
		}
	}

	private void SkipBlanks() {
		while (_at < _text.Length) {
			if (_text[_at] is ' ' or '\t') _at++;
			else if (_text[_at] == '\\' && Peek() is '\r' or '\n') {
				_at += Peek() == '\r' ? 2 : 1;

				if (Peek(0) == '\n') {
					NewLine();
					_at++;
				}
			}
			else if (_text[_at] == '/' && Peek() == '*') SkipBlockComment();
			else return;
		}
	}

	private ReadOnlySpan<char> Word() {
		SkipBlanks();
		int start = _at;
		ReadIdentifier();
		return _text[start.._at];
	}

	private void SkipDirective() {
		while (_at < _text.Length) {
			char character = _text[_at];

			if (character == '\n') {
				if (!EndsWithContinuation()) return;

				NewLine();
			}
			else if (character == '/' && Peek() == '/') {
				SkipLineComment();
				return;
			}
			else if (character == '/' && Peek() == '*') {
				SkipBlockComment();
				continue;
			}

			_at++;
		}
	}

	private void Directive() {
		_at++;

		switch (Word()) {
			case "include" or "import":
				Include();
				break;
			case "define":
				Define();
				break;
			case "if":
				SkipBlanks();
				BeginConditional(Peek(0) == '0' && !IsPart(Peek()));
				break;
			case "ifdef" or "ifndef":
				BeginConditional(false);
				break;
			case "elif" or "else":
				NextBranch();
				break;
			case "endif":
				if (_conditionals.Count > 0) EndConditional();
				break;
		}

		SkipDirective();
	}

	private void Include() {
		SkipBlanks();
		char close = Peek(0) switch { '"' => '"', '<' => '>', _ => '\0' };

		if (close == '\0') return;

		int start = _at + 1;
		int length = _text[start..].IndexOfAny(close, '\n');

		if (length <= 0 || _text[start + length] != close) return;

		_includes!.Add(_names!.Get(_text.Slice(start, length)));
		_at = start + length + 1;
	}

	private void Define() {
		int startLine = _line;
		SkipBlanks();
		int line = _line;
		int column = _at - _lineStart + 1;
		ReadOnlySpan<char> name = Word();

		if (name.IsEmpty) return;

		CppSymbol macro = new() { Name = _names!.Get(name), Scope = string.Empty, Line = line, Column = column, StartLine = startLine, Kind = CppKind.Macro, IsDefinition = true, MaximumArguments = CppSymbol.Variadic };

		if (Peek(0) != '(') {
			ReadOnlySpan<char> alias = Word();
			SkipBlanks();

			if (!alias.IsEmpty && (_at >= _text.Length || Peek(0) is '\r' or '\n' || (Peek(0) == '/' && Peek() == '/'))) macro.Type = _names.Get(alias);
		}

		SkipDirective();
		macro.EndLine = _line;
		macro.EndColumn = _at - _lineStart + 1;
		_macros!.Add(macro);
	}

	private void BeginConditional(bool disabled) {
		_conditionals.Push(new Conditional { FirstBranch = _branches.Count, Balance = _balance });
		_branches.Add(new Branch { Start = _tokens.Count, Disabled = disabled });
	}

	private void CloseBranch() {
		Conditional conditional = _conditionals.Peek();
		Branch branch = _branches[^1];
		branch.End = _tokens.Count;
		branch.Balance = _balance - conditional.Balance;
		_branches[^1] = branch;
		_balance = conditional.Balance;
	}

	private void NextBranch() {
		if (_conditionals.Count == 0) return;

		CloseBranch();
		_branches.Add(new Branch { Start = _tokens.Count });
	}

	private void EndConditional() {
		CloseBranch();

		Conditional conditional = _conditionals.Pop();
		int count = _branches.Count - conditional.FirstBranch;
		int chosen = -1;
		bool balanced = true;

		for (int i = 0; i < count; i++) {
			Branch branch = _branches[conditional.FirstBranch + i];
			balanced &= branch.Balance == 0 || branch.Disabled;

			if (chosen < 0 && !branch.Disabled) chosen = i;
		}

		for (int i = count - 1; i >= 0; i--) {
			Branch branch = _branches[conditional.FirstBranch + i];

			if (branch.Disabled || (!balanced && i != chosen)) _tokens.RemoveRange(branch.Start, branch.End - branch.Start);
		}

		if (!balanced && chosen >= 0) _balance = conditional.Balance + _branches[conditional.FirstBranch + chosen].Balance;

		_branches.RemoveRange(conditional.FirstBranch, count);
	}
}
