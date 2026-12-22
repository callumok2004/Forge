using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Runtime.InteropServices;

namespace Forge.Extensions.Cpp;

internal ref struct CppParser
{
	private const int MaximumDepth = 100;

	private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> Specifiers = ((string[])["static", "inline", "const", "volatile", "virtual", "explicit", "constexpr", "consteval", "constinit", "mutable", "register", "thread_local", "typename", "struct", "class", "union", "enum", "extern", "friend", "__forceinline", "__inline", "__inline__", "FORCEINLINE", "__cdecl", "__stdcall", "__fastcall", "__thiscall", "__vectorcall", "WINAPI", "WINAPIV", "APIENTRY", "CALLBACK", "STDMETHODCALLTYPE", "STDAPICALLTYPE", "__restrict", "restrict", "OVERRIDE", "override", "final"]).ToFrozenSet(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

	private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> Attributes = ((string[])["__declspec", "_declspec", "__attribute__", "alignas", "throw", "noexcept", "decltype", "__pragma", "_Pragma", "requires", "static_assert", "DECL_ALIGN"]).ToFrozenSet(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();

	private readonly ReadOnlySpan<char> _text;
	private readonly ReadOnlySpan<CppToken> _tokens;
	private readonly CppNames _names;
	private readonly List<CppSymbol> _symbols;

	private int _at;
	private int _depth;

	private CppParser(ReadOnlySpan<char> text, ReadOnlySpan<CppToken> tokens, CppNames names, List<CppSymbol> symbols) {
		_text = text;
		_tokens = tokens;
		_names = names;
		_symbols = symbols;
	}

	private sealed class Buffers
	{
		public readonly List<CppToken> Tokens = [];
		public readonly List<CppSymbol> Symbols = [];
		public readonly List<string> Includes = [];
	}

	private static readonly ConcurrentBag<Buffers> Pool = [];

	public static void ReleaseBuffers() => Pool.Clear();

	public static CppFile Parse(string path, ReadOnlySpan<char> text, CppNames names, bool system = false) {
		if (!Pool.TryTake(out Buffers? buffers)) buffers = new Buffers();

		List<CppToken> tokens = buffers.Tokens;
		List<CppSymbol> symbols = buffers.Symbols;
		List<string> includes = buffers.Includes;
		CppLexer.Preprocess(text, tokens, symbols, includes, names);

		CppParser parser = new(text, CollectionsMarshal.AsSpan(tokens), names, symbols);

		while (parser._at < parser._tokens.Length) {
			parser.ParseScope(string.Empty, null);
			parser._at++;
		}

		CppFile file = new(path, [.. symbols], [.. includes]) { IsSystem = system };
		tokens.Clear();
		symbols.Clear();
		includes.Clear();
		Pool.Add(buffers);
		return file;
	}

	private readonly ReadOnlySpan<char> Word(int index) => (uint)index < (uint)_tokens.Length && _tokens[index].Kind == CppTokenKind.Identifier ? _tokens[index].Text(_text) : default;

	private readonly bool Is(int index, char character) => (uint)index < (uint)_tokens.Length && _tokens[index].Is(character);

	private readonly bool IsIdentifier(int index) => (uint)index < (uint)_tokens.Length && _tokens[index].Kind == CppTokenKind.Identifier;

	private readonly bool IsScope(int index) => (uint)index < (uint)_tokens.Length && _tokens[index].Kind == CppTokenKind.Scope;

	private readonly int Close(int open) {
		int depth = 0;
		int index = open;

		for (; index < _tokens.Length; index++) {
			if (_tokens[index].Kind != CppTokenKind.Punctuation) continue;

			char character = _tokens[index].Character;

			if (character is '(' or '[' or '{') depth++;
			else if (character is ')' or ']' or '}' && --depth == 0) return index;
		}

		return _tokens.Length - 1;
	}

	private void SkipBalanced() => _at = Close(_at) + 1;

	private readonly int CloseAngle(int open) {
		int depth = 0;

		for (int index = open; index < _tokens.Length; index++) {
			if (_tokens[index].Kind != CppTokenKind.Punctuation) continue;

			switch (_tokens[index].Character) {
				case '<':
					depth++;
					break;
				case '>' when --depth == 0:
					return index;
				case '(' or '[':
					index = Close(index);
					break;
				case ';' or '{' or '}' or ')':
					return -1;
			}
		}

		return -1;
	}

	private bool SkipAngles() {
		int close = CloseAngle(_at);
		_at = close < 0 ? _at + 1 : close + 1;
		return close >= 0;
	}

	private void Add(int token, ReadOnlySpan<char> scope, string? type, CppKind kind, bool definition, int start, int end, byte minimum = 0, byte maximum = 0, string? name = null) {
		CppToken at = _tokens[token];
		CppToken last = _tokens[Math.Clamp(end, 0, _tokens.Length - 1)];
		_symbols.Add(new CppSymbol { Name = name ?? _names.Get(at.Text(_text)), Scope = _names.Get(scope), Type = type, Line = at.Line, Column = at.Column, StartLine = _tokens[start].Line, EndLine = Math.Max(at.Line, last.Line), EndColumn = last.Column + last.Length, Kind = kind, IsDefinition = definition, MinimumArguments = minimum, MaximumArguments = maximum });
	}

	private void ParseScope(string scope, string? className) {
		if (++_depth > MaximumDepth) {
			while (_at < _tokens.Length && !Is(_at, '}')) {
				if (Is(_at, '{')) SkipBalanced();
				else _at++;
			}

			_depth--;
			return;
		}

		while (_at < _tokens.Length && !Is(_at, '}')) {
			int before = _at;
			ParseMember(scope, className);

			if (_at == before) _at++;
		}

		_depth--;
	}

	private void ParseMember(string scope, string? className) {
		CppToken token = _tokens[_at];

		if (token.Kind != CppTokenKind.Identifier) {
			if (token.Is('~') || token.Kind == CppTokenKind.Scope) ParseDeclaration(scope, className);
			else if (token.Kind == CppTokenKind.Punctuation && token.Character is '(' or '{' or '[') SkipBalanced();
			else _at++;

			return;
		}

		switch (token.Text(_text)) {
			case "namespace":
				ParseNamespace(scope);
				return;
			case "inline" when Word(_at + 1) is "namespace":
				_at++;
				ParseNamespace(scope);
				return;
			case "extern" when _at + 1 < _tokens.Length && _tokens[_at + 1].Kind == CppTokenKind.String:
				_at += 2;

				if (!Is(_at, '{')) return;

				_at++;
				ParseScope(scope, className);
				_at++;
				return;
			case "template":
				_at++;

				if (Is(_at, '<')) SkipAngles();

				return;
			case "using":
				ParseUsing(scope);
				return;
			case "typedef":
				ParseTypedef(scope, className);
				return;
			case "public" or "private" or "protected" or "signals" or "slots" or "Q_SIGNALS" when Is(_at + 1, ':'):
				_at += 2;
				return;
			case "static_assert":
				SkipTo(';');
				return;
			case "class" or "struct" or "union" or "enum" or "abstract_class" or "__interface":
				ParseClass(scope, className, typedef: false);
				return;
		}

		if (Word(_at + 1) is "template" or "class" or "struct" or "enum" or "union" or "namespace" or "typedef" or "using" && token.Text(_text) is not ("friend" or "extern" or "static" or "const" or "inline" or "virtual")) {
			_at++;
			return;
		}

		ParseDeclaration(scope, className);
	}

	private void SkipTo(char character) {
		while (_at < _tokens.Length && !Is(_at, '}')) {
			if (Is(_at, character)) {
				_at++;
				return;
			}

			if (_tokens[_at].Kind == CppTokenKind.Punctuation && _tokens[_at].Character is '(' or '{' or '[') SkipBalanced();
			else _at++;
		}
	}

	private void ParseNamespace(string scope) {
		int start = _at++;
		string inner = scope;
		int last = -1;

		while (_at < _tokens.Length && (IsIdentifier(_at) || IsScope(_at))) {
			if (IsIdentifier(_at)) {
				if (Is(_at + 1, '(')) {
					_at++;
					SkipBalanced();
					continue;
				}

				last = _at;
				inner = _names.Join(inner, Word(_at));
			}

			_at++;
		}

		if (!Is(_at, '{')) {
			SkipTo(';');
			return;
		}

		int index = _symbols.Count;

		if (last >= 0) Add(last, inner.AsSpan(0, Math.Max(0, inner.Length - Word(last).Length - 2)), null, CppKind.Namespace, true, start, _at);

		_at++;
		ParseScope(inner, null);

		if (last >= 0) End(index, _at);

		_at++;
	}

	private readonly void End(int symbol, int token) {
		CppToken last = _tokens[Math.Min(token, _tokens.Length - 1)];
		ref CppSymbol target = ref CollectionsMarshal.AsSpan(_symbols)[symbol];
		target.EndLine = last.Line;
		target.EndColumn = last.Column + last.Length;
	}

	private void ParseUsing(string scope) {
		int start = _at++;

		if (IsIdentifier(_at) && Is(_at + 1, '=')) {
			int name = _at;
			_at += 2;
			int type = _at;

			while (Word(type) is "const" or "typename" or "struct" or "class" or "enum" or "union" or "volatile") type++;

			string? target = TypeText(type);
			SkipTo(';');
			Add(name, scope, target, CppKind.Typedef, true, start, _at - 1);
			return;
		}

		SkipTo(';');
	}

	private void ParseTypedef(string scope, string? className) {
		int start = _at++;

		while (Word(_at) is "const" or "volatile") _at++;

		if (Word(_at) is "class" or "struct" or "union" or "enum") {
			ParseClass(scope, className, typedef: true);
			return;
		}

		int name = -1;
		int type = -1;

		while (_at < _tokens.Length) {
			if (IsIdentifier(_at)) {
				if (Attributes.Contains(Word(_at)) && Is(_at + 1, '(')) {
					_at++;
					SkipBalanced();
					continue;
				}

				if (Specifiers.Contains(Word(_at))) {
					_at++;
					continue;
				}

				if (type < 0) type = _at;
				else name = _at;

				while (IsScope(_at + 1) && IsIdentifier(_at + 2)) _at += 2;

				_at++;

				if (Is(_at, '<')) SkipAngles();

				continue;
			}

			if (Is(_at, '(')) {
				int close = Close(_at);

				if (Is(close + 1, '(')) {
					for (int i = _at + 1; i < close; i++)
						if (IsIdentifier(i) && !Specifiers.Contains(Word(i))) name = i;
				}

				_at = close + 1;
				continue;
			}

			if (Is(_at, ',') || Is(_at, ';')) {
				if (name >= 0) Add(name, scope, type >= 0 ? TypeText(type) : null, CppKind.Typedef, true, start, _at);

				name = -1;

				if (Is(_at++, ';')) return;

				continue;
			}

			if (Is(_at, '}')) return;

			if (Is(_at, '[') || Is(_at, '{')) SkipBalanced();
			else _at++;
		}
	}

	private readonly string? TypeText(int start) {
		Span<char> buffer = stackalloc char[256];
		int length = 0;
		AppendType(start, buffer, ref length);
		return length == 0 ? null : _names.Get(buffer[..length]);
	}

	private readonly void AppendType(int start, Span<char> buffer, ref int length) {
		int index = start;

		while (Specifiers.Contains(Word(index))) index++;

		if (IsScope(index)) index++;

		while (IsIdentifier(index)) {
			ReadOnlySpan<char> word = Word(index);

			if (length + word.Length + 3 > buffer.Length) return;

			word.CopyTo(buffer[length..]);
			length += word.Length;
			index++;

			int open = -1;

			if (Is(index, '<')) {
				open = index;
				int close = CloseAngle(index);

				if (close < 0) return;

				index = close + 1;
			}

			if (IsScope(index) && IsIdentifier(index + 1)) {
				"::".CopyTo(buffer[length..]);
				length += 2;
				index++;
				continue;
			}

			if (open < 0) return;

			int argument = open + 1;

			if (word.Contains("map", StringComparison.OrdinalIgnoreCase)) {
				for (int i = open + 1, depth = 0; i < index - 1; i++) {
					if (Is(i, '<')) depth++;
					else if (Is(i, '>')) depth--;
					else if (depth == 0 && Is(i, ',')) {
						argument = i + 1;
						break;
					}
				}
			}

			buffer[length++] = '<';
			AppendType(argument, buffer, ref length);
			return;
		}
	}

	private void ParseClass(string scope, string? className, bool typedef) {
		int start = _at;
		ReadOnlySpan<char> keyword = Word(_at);
		CppKind kind = keyword switch { "struct" => CppKind.Struct, "union" => CppKind.Union, "enum" => CppKind.Enum, _ => CppKind.Class };
		bool scoped = false;
		_at++;

		if (kind == CppKind.Enum && Word(_at) is "class" or "struct") {
			scoped = true;
			_at++;
		}

		int first = -1;
		int name = -1;
		int count = 0;
		string qualifier = scope;

		while (_at < _tokens.Length) {
			if (IsIdentifier(_at)) {
				if (Is(_at + 1, '(')) {
					if (name >= 0 && !Attributes.Contains(Word(_at)) && !IsUpper(Word(_at))) break;

					_at++;
					SkipBalanced();
					continue;
				}

				if (name >= 0 && Word(_at) is "final" or "sealed" or "abstract" && (Is(_at + 1, '{') || Is(_at + 1, ':'))) {
					_at++;
					continue;
				}

				if (first < 0) first = _at;

				if (name >= 0 && IsScope(_at - 1)) qualifier = _names.Join(qualifier, Word(name));
				else count++;

				name = _at++;
			}
			else if (IsScope(_at)) _at++;
			else if (Is(_at, '[')) SkipBalanced();
			else if (Is(_at, '<') && name >= 0) SkipAngles();
			else break;
		}

		bool body = Is(_at, '{') || (Is(_at, ':') && !IsBitField());

		if (!body) {
			if (Is(_at, ';') && name >= 0 && (count == 1 || IsUpper(Word(first))) && !typedef) {
				Add(name, qualifier, null, kind, false, start, _at);
				_at++;
				return;
			}

			_at = start + 1;

			if (typedef) {
				_at = start - 1;
				ParseElaboratedTypedef(scope, start);
				return;
			}

			ParseDeclaration(scope, className);
			return;
		}

		string? bases = null;

		if (Is(_at, ':')) {
			_at++;

			if (kind == CppKind.Enum) {
				while (_at < _tokens.Length && !Is(_at, '{') && !Is(_at, ';')) _at++;
			}
			else bases = ParseBases();
		}

		if (!Is(_at, '{')) {
			SkipTo(';');
			return;
		}

		int bodyEnd = Close(_at);
		int symbol = -1;
		string? title = name >= 0 ? _names.Get(Word(name)) : null;
		int titleToken = name;

		if (title is null && IsIdentifier(bodyEnd + 1) && !IsUpper(Word(bodyEnd + 1))) {
			title = _names.Get(Word(bodyEnd + 1));
			titleToken = typedef ? bodyEnd + 1 : -1;
		}
		else if (title is null && typedef && IsIdentifier(bodyEnd + 1)) {
			title = _names.Get(Word(bodyEnd + 1));
			titleToken = bodyEnd + 1;
		}

		if (titleToken >= 0) {
			symbol = _symbols.Count;
			Add(titleToken, qualifier, bases, kind, true, start, bodyEnd);
		}

		string inner = title is null ? scope : _names.Join(qualifier, title);
		_at++;

		if (kind == CppKind.Enum) ParseEnumerators(scoped ? inner : scope, title);
		else ParseScope(inner, title);

		if (symbol >= 0) End(symbol, _at);

		_at++;
		ParseDeclarators(title, scope, className, typedef ? CppKind.Typedef : className is null ? CppKind.Variable : CppKind.Field, start, external: false, skip: titleToken);
	}

	private void ParseElaboratedTypedef(string scope, int start) {
		_at = start + 1;
		string? type = TypeText(_at);

		while (IsIdentifier(_at) || IsScope(_at)) {
			_at++;

			if (!IsScope(_at) && !IsScope(_at - 1)) break;
		}

		ParseDeclarators(type, scope, null, CppKind.Typedef, start, external: false);
	}

	private readonly bool IsBitField() => _at + 1 < _tokens.Length && _tokens[_at + 1].Kind == CppTokenKind.Number;

	private static bool IsUpper(ReadOnlySpan<char> word) => word.Length > 1 && word.IndexOfAnyInRange('a', 'z') < 0;

	private string? ParseBases() {
		Span<char> buffer = stackalloc char[512];
		int length = 0;
		bool expected = true;

		while (_at < _tokens.Length && !Is(_at, '{') && !Is(_at, ';')) {
			if (Word(_at) is "public" or "private" or "protected" or "virtual") {
				_at++;
				continue;
			}

			if (IsIdentifier(_at) && expected && length < 400) {
				if (length > 0) buffer[length++] = ',';

				Span<char> rest = buffer[length..];
				int added = 0;
				AppendType(_at, rest, ref added);
				length += added;
				expected = false;
			}

			if (Is(_at, ',')) expected = true;

			if (Is(_at, '<')) SkipAngles();
			else if (Is(_at, '(')) SkipBalanced();
			else _at++;
		}

		return length == 0 ? null : _names.Get(buffer[..length]);
	}

	private void ParseEnumerators(string scope, string? type) {
		while (_at < _tokens.Length && !Is(_at, '}')) {
			if (!IsIdentifier(_at)) {
				_at++;
				continue;
			}

			int name = _at++;

			if (Is(_at, '(')) {
				SkipBalanced();
				continue;
			}

			while (_at < _tokens.Length && !Is(_at, ',') && !Is(_at, '}')) {
				if (Is(_at, '(') || Is(_at, '{')) SkipBalanced();
				else _at++;
			}

			Add(name, scope, type, CppKind.Enumerator, true, name, _at - 1);
		}
	}

	private void ParseDeclarators(string? type, string scope, string? className, CppKind kind, int start, bool external, int skip = -1) {
		bool named = false;

		while (_at < _tokens.Length) {
			if (Is(_at, ';')) {
				_at++;
				return;
			}

			if (Is(_at, '}')) return;

			if (Is(_at, ',')) {
				named = false;
				_at++;
			}
			else if (Is(_at, '=')) SkipInitializer();
			else if (Is(_at, '(')) {
				int close = Close(_at);

				if (!named && Is(close + 1, '(')) {
					for (int i = close - 1; i > _at; i--) {
						if (!IsIdentifier(i)) continue;

						Add(i, scope, type, kind, !external, start, close);
						named = true;
						break;
					}
				}

				_at = close + 1;
			}
			else if (Is(_at, '[') || Is(_at, '{')) SkipBalanced();
			else if (IsIdentifier(_at) && !named && !Specifiers.Contains(Word(_at)) && !IsIdentifier(_at + 1)) {
				named = true;

				if (_at != skip) Add(_at, scope, type, kind, !external, start, _at);

				_at++;
			}
			else {
				if (named && IsIdentifier(_at) && _tokens[_at].Line > _tokens[_at - 1].Line && !Is(_at - 1, ':')) return;

				_at++;
			}
		}
	}

	private void SkipInitializer() {
		while (_at < _tokens.Length && !Is(_at, ',') && !Is(_at, ';') && !Is(_at, '}')) {
			if (_tokens[_at].Kind == CppTokenKind.Punctuation && _tokens[_at].Character is '(' or '{' or '[') SkipBalanced();
			else if (Is(_at, '<') && IsIdentifier(_at - 1) && CloseAngle(_at) is > 0 and int close) _at = close + 1;
			else _at++;
		}
	}

	private void ParseDeclaration(string scope, string? className) {
		int start = _at;
		int typeStart = -1;
		int nameStart = -1;
		int nameEnd = -1;
		bool connected = false;
		bool external = false;
		bool friend = false;
		bool destructor = false;

		while (_at < _tokens.Length) {
			CppToken token = _tokens[_at];

			if (token.Kind == CppTokenKind.Identifier) {
				ReadOnlySpan<char> word = token.Text(_text);

				if (word is "operator") {
					if (!connected) {
						typeStart = nameStart;
						nameStart = _at;
					}

					ParseOperator(scope, start, typeStart, nameStart, friend);
					return;
				}

				if (Attributes.Contains(word) && Is(_at + 1, '(')) {
					_at++;
					SkipBalanced();
					continue;
				}

				if (word is "template") {
					_at++;

					if (Is(_at, '<')) SkipAngles();

					continue;
				}

				if (!connected && Specifiers.Contains(word)) {
					external |= word is "extern";
					friend |= word is "friend";
					_at++;
					continue;
				}

				if (!connected) {
					typeStart = nameStart;
					nameStart = _at;
				}

				connected = false;
				nameEnd = _at++;
				continue;
			}

			if (token.Kind == CppTokenKind.Scope) {
				connected = nameStart >= 0;
				_at++;
				continue;
			}

			if (token.Kind != CppTokenKind.Punctuation) {
				_at++;
				continue;
			}

			switch (token.Character) {
				case '~' when IsIdentifier(_at + 1):
					if (!connected) {
						typeStart = nameStart;
						nameStart = _at + 1;
					}

					connected = false;
					destructor = true;
					nameEnd = _at + 1;
					_at += 2;
					continue;
				case '<' when nameEnd >= 0 && nameEnd == _at - 1:
					SkipAngles();
					continue;
				case '(':
					if (nameStart < 0) {
						SkipBalanced();
						continue;
					}

					if (IsFunctionPointer(_at)) {
						string? result = TypeText(nameStart);
						ParseDeclarators(result, scope, className, className is null ? CppKind.Variable : CppKind.Field, start, external);
						return;
					}

					bool qualified = nameEnd > nameStart && IsScope(nameEnd - (destructor ? 2 : 1));

					if (typeStart < 0 && !qualified && !destructor && !(className is not null && Word(nameEnd).SequenceEqual(className))) {
						ParseMacroCall(scope, className, nameEnd);
						return;
					}

					int close = Close(_at);

					if (typeStart >= 0 && !destructor && IsInitializer(_at + 1, close)) {
						AddVariable(scope, className, typeStart, nameStart, nameEnd, start, external);
						_at = close + 1;
						ParseDeclarators(TypeText(typeStart), scope, className, className is null ? CppKind.Variable : CppKind.Field, start, external);
						return;
					}

					ParseFunction(scope, start, typeStart, nameStart, nameEnd, friend, destructor ? _names.Get(string.Concat("~", Word(nameEnd))) : null);
					return;
				case ';' or '=' or ',' or ':' or '{':
					if (typeStart >= 0 && nameEnd >= 0 && !friend) {
						AddVariable(scope, className, typeStart, nameStart, nameEnd, start, external);
						ParseDeclarators(TypeText(typeStart), scope, className, className is null ? CppKind.Variable : CppKind.Field, start, external);
						return;
					}

					if (token.Character == '{') SkipBalanced();
					else if (token.Character == '=') SkipTo(';');
					else _at++;

					return;
				case '[':
					SkipBalanced();
					continue;
				case '}':
					return;
				default:
					_at++;
					continue;
			}
		}
	}

	private readonly bool IsFunctionPointer(int open) {
		int index = open + 1;

		while (IsIdentifier(index) && (Specifiers.Contains(Word(index)) || IsScope(index + 1))) index += IsScope(index + 1) ? 2 : 1;

		return (Is(index, '*') || Is(index, '^')) && Is(Close(open) + 1, '(');
	}

	private readonly bool IsInitializer(int first, int close) {
		if (first >= close) return false;

		if (_tokens[first].Kind is CppTokenKind.String or CppTokenKind.Number || Is(first, '&') || Is(first, '-') || Is(first, '!')) return true;

		for (int i = first; i < close; i++) {
			if (Is(i, '=')) return false;

			if (_tokens[i].Kind == CppTokenKind.Arrow || (Is(i, '.') && !Is(i + 1, '.') && !Is(i - 1, '.'))) return true;
		}

		return Word(first) is "true" or "false" or "NULL" or "nullptr" or "this";
	}

	private readonly string Qualify(string scope, int nameStart, int nameEnd) {
		for (int i = nameStart; i < nameEnd; i++) {
			if (!IsIdentifier(i)) {
				if (Is(i, '<') && CloseAngle(i) is > 0 and int close) i = close;

				continue;
			}

			scope = _names.Join(scope, Word(i));
		}

		return scope;
	}

	private void AddVariable(string scope, string? className, int typeStart, int nameStart, int nameEnd, int start, bool external) => Add(nameEnd, Qualify(scope, nameStart, nameEnd), TypeText(typeStart), className is null && nameStart == nameEnd ? CppKind.Variable : CppKind.Field, !external && (className is null || nameStart != nameEnd), start, _at);

	private void ParseOperator(string scope, int start, int typeStart, int nameStart, bool friend) {
		int name = _at++;

		if (Is(_at, '(') && Is(_at + 1, ')')) _at += 2;

		while (_at < _tokens.Length && !Is(_at, '(') && !Is(_at, ';') && !Is(_at, '{') && !Is(_at, '}')) _at++;

		if (!Is(_at, '(')) return;

		int from = _tokens[name].Start;
		CppToken last = _tokens[_at - 1];
		Span<char> title = stackalloc char[64];
		int length = 0;

		foreach (char character in _text[from..(last.Start + last.Length)])
			if (!char.IsWhiteSpace(character) && length < title.Length) title[length++] = character;

		ParseFunction(scope, start, typeStart, nameStart, name, friend, _names.Get(title[..length]));
	}

	private void ParseFunction(string scope, int start, int typeStart, int nameStart, int nameEnd, bool friend, string? title) {
		int open = _at;
		int close = Close(open);
		(byte minimum, byte maximum) = Arguments(open, close);
		_at = close + 1;
		bool definition = false;

		while (_at < _tokens.Length) {
			if (Is(_at, ';')) {
				_at++;
				break;
			}

			if (Is(_at, '}')) break;

			if (Is(_at, '=')) {
				SkipTo(';');
				break;
			}

			if (Is(_at, ':')) {
				SkipMemberInitializers();
				continue;
			}

			if (Is(_at, '{')) {
				definition = true;
				SkipBalanced();
				break;
			}

			if (Is(_at, '(') || Is(_at, '[')) SkipBalanced();
			else if (Is(_at, ',')) {
				_at++;
				break;
			}
			else _at++;
		}

		if (!friend || definition) Add(nameEnd, Qualify(scope, nameStart, title is not null && title.StartsWith('~') ? nameEnd - 1 : nameEnd), typeStart >= 0 ? TypeText(typeStart) : null, CppKind.Function, definition, start, definition ? _at - 1 : close, minimum, maximum, title);
	}

	private void SkipMemberInitializers() {
		_at++;

		while (_at < _tokens.Length && !Is(_at, ';') && !Is(_at, '}')) {
			if (Is(_at, '{') && !IsIdentifier(_at - 1) && !Is(_at - 1, '>')) return;

			if (Is(_at, '(') || Is(_at, '{')) SkipBalanced();
			else if (Is(_at, '<')) SkipAngles();
			else _at++;
		}
	}

	private readonly (byte Minimum, byte Maximum) Arguments(int open, int close) {
		if (close <= open + 1 || (close == open + 2 && Word(open + 1) is "void" or "VOID")) return (0, 0);

		int count = 1;
		int optional = 0;
		bool variadic = false;

		for (int i = open + 1; i < close; i++) {
			if (_tokens[i].Kind != CppTokenKind.Punctuation) continue;

			switch (_tokens[i].Character) {
				case '(' or '[' or '{':
					i = Close(i);
					break;
				case '<' when IsIdentifier(i - 1) && CloseAngle(i) is > 0 and int end && end < close:
					i = end;
					break;
				case ',':
					count++;
					break;
				case '=':
					optional++;
					break;
				case '.' when Is(i + 1, '.'):
					variadic = true;
					break;
			}
		}

		if (variadic) return ((byte)Math.Clamp(count - 1 - optional, 0, 250), CppSymbol.Variadic);

		return ((byte)Math.Clamp(count - optional, 0, 250), (byte)Math.Min(count, 250));
	}

	private void ParseMacroCall(string scope, string? className, int macro) {
		int open = _at;
		int close = Close(open);
		int first = IsIdentifier(open + 1) ? open + 1 : -1;
		_at = close + 1;

		if (className is not null && first >= 0) {
			if (Word(macro).StartsWith("DECLARE_CLASS")) {
				Add(first, scope, TypeText(first), CppKind.Typedef, true, macro, close, name: "ThisClass");

				for (int i = first; i < close; i++) {
					if (!Is(i, ',') || !IsIdentifier(i + 1)) continue;

					Add(i + 1, scope, TypeText(i + 1), CppKind.Typedef, true, macro, close, name: "BaseClass");
					break;
				}
			}
			else {
				for (int i = open + 1; i < close; i++) {
					if (!Word(i).StartsWith("m_")) continue;

					Add(i, scope, i == first ? null : TypeText(first), CppKind.Field, true, macro, close);
					break;
				}
			}
		}

		if (Is(_at, '{')) {
			int end = Close(_at);

			if (className is null && first >= 0) Add(first, scope, null, CppKind.Function, true, macro, end, 0, CppSymbol.Variadic);

			_at = end + 1;
		}
		else if (Is(_at, ';')) _at++;
	}
}
