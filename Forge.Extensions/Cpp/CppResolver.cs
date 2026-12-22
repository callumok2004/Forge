using System.Runtime.InteropServices;

namespace Forge.Extensions.Cpp;

internal sealed class CppQuery
{
	public required CppFile File { get; init; }
	public required string Text { get; init; }
	public required CppToken[] Tokens { get; init; }
	public required CppClosure Closure { get; init; }

	public ReadOnlySpan<char> Word(int index) => (uint)index < (uint)Tokens.Length && Tokens[index].Kind == CppTokenKind.Identifier ? Tokens[index].Text(Text) : default;

	public bool Is(int index, char character) => (uint)index < (uint)Tokens.Length && Tokens[index].Is(character);

	public bool IsIdentifier(int index) => (uint)index < (uint)Tokens.Length && Tokens[index].Kind == CppTokenKind.Identifier;

	public bool IsKind(int index, CppTokenKind kind) => (uint)index < (uint)Tokens.Length && Tokens[index].Kind == kind;

	public bool IsAccess(int index) => IsKind(index, CppTokenKind.Arrow) || Is(index, '.');

	public int FirstOn(int line) {
		int low = 0;
		int high = Tokens.Length;

		while (low < high) {
			int middle = (low + high) >> 1;

			if (Tokens[middle].Line < line) low = middle + 1;
			else high = middle;
		}

		return low;
	}

	public int TokenAt(int line, int column) {
		int low = 0;
		int high = Tokens.Length - 1;

		while (low <= high) {
			int middle = (low + high) >> 1;
			CppToken token = Tokens[middle];

			if (token.Line < line || (token.Line == line && token.Column + token.Length < column)) low = middle + 1;
			else if (token.Line > line || token.Column > column) high = middle - 1;
			else {
				if (token.Kind != CppTokenKind.Identifier && IsIdentifier(middle + 1) && Tokens[middle + 1].Line == line && Tokens[middle + 1].Column == column) return middle + 1;

				return middle;
			}
		}

		return -1;
	}

	public int Close(int open) {
		int depth = 0;

		for (int i = open; i < Tokens.Length; i++) {
			if (Tokens[i].Kind != CppTokenKind.Punctuation) continue;

			if (Tokens[i].Character is '(' or '[' or '{') depth++;
			else if (Tokens[i].Character is ')' or ']' or '}' && --depth == 0) return i;
		}

		return Tokens.Length;
	}

	public int Open(int close) {
		int depth = 0;

		for (int i = close; i >= 0; i--) {
			if (Tokens[i].Kind != CppTokenKind.Punctuation) continue;

			if (Tokens[i].Character is ')' or ']' or '}') depth++;
			else if (Tokens[i].Character is '(' or '[' or '{' && --depth == 0) return i;
		}

		return -1;
	}

	public int OpenAngle(int close) {
		int depth = 0;

		for (int i = close; i >= 0 && close - i < 200; i--) {
			if (Tokens[i].Kind != CppTokenKind.Punctuation) continue;

			switch (Tokens[i].Character) {
				case '>':
					depth++;
					break;
				case '<' when --depth == 0:
					return i;
				case ';' or '{' or '}':
					return -1;
			}
		}

		return -1;
	}

	public int CloseAngle(int open) {
		int depth = 0;

		for (int i = open; i < Tokens.Length && i - open < 200; i++) {
			if (Tokens[i].Kind != CppTokenKind.Punctuation) continue;

			switch (Tokens[i].Character) {
				case '<':
					depth++;
					break;
				case '>' when --depth == 0:
					return i;
				case ';' or '{' or '}':
					return -1;
			}
		}

		return -1;
	}

	public string? TypeText(int start) {
		int index = start;

		while (CppResolver.IsQualifier(Word(index)) || IsKind(index, CppTokenKind.Scope)) index++;

		if (!IsIdentifier(index)) return null;

		string text = Word(index).ToString();
		index++;

		while (true) {
			if (Is(index, '<') && CloseAngle(index) is > 0 and int close) {
				if (!IsKind(close + 1, CppTokenKind.Scope)) {
					int argument = index + 1;

					if (CppNames.Last(text).Contains("map", StringComparison.OrdinalIgnoreCase)) {
						for (int i = index + 1, depth = 0; i < close; i++) {
							if (Is(i, '<')) depth++;
							else if (Is(i, '>')) depth--;
							else if (depth == 0 && Is(i, ',')) {
								argument = i + 1;
								break;
							}
						}
					}

					return text + "<" + TypeText(argument);
				}

				index = close + 1;
			}

			if (!IsKind(index, CppTokenKind.Scope) || !IsIdentifier(index + 1)) return text;

			text = string.Concat(text, "::", Word(index + 1));
			index += 2;
		}
	}
}

internal readonly record struct CppLocal(int Token, string? Type, int Initializer, bool Range);

internal readonly record struct CppResolution(IReadOnlyList<CppHit> Hits, CppLocal? Local, bool Certain)
{
	public static CppResolution None { get; } = new([], null, false);
}

internal sealed class CppResolver(CppIndex index)
{
	private const int MaximumTypeDepth = 12;

	public CppQuery Open(string path, string text) {
		CppFile file = index.Current(path, text);
		List<CppToken> tokens = [];
		CppLexer.Tokenize(text, tokens);
		return new CppQuery { File = file, Text = text, Tokens = [.. tokens], Closure = index.Closure(file) };
	}

	public static bool IsQualifier(ReadOnlySpan<char> word) => word is "const" or "volatile" or "static" or "constexpr" or "register" or "struct" or "class" or "enum" or "union" or "typename" or "extern" or "mutable" or "thread_local" or "inline";

	private static bool IsStatementKeyword(ReadOnlySpan<char> word) => word is "return" or "delete" or "new" or "goto" or "case" or "throw" or "else" or "do" or "using" or "typedef" or "if" or "while" or "for" or "switch" or "break" or "continue" or "sizeof" or "operator" or "default" or "public" or "private" or "protected" or "co_return" or "co_await" or "co_yield" or "template" or "friend" or "namespace" or "try" or "catch" or "and" or "or" or "not";

	private static bool IsKeyword(ReadOnlySpan<char> word) => IsStatementKeyword(word) || IsQualifier(word) || word is "int" or "float" or "double" or "char" or "bool" or "void" or "long" or "short" or "unsigned" or "signed" or "auto" or "true" or "false" or "nullptr" or "virtual" or "override" or "final" or "explicit" or "static_cast" or "dynamic_cast" or "reinterpret_cast" or "const_cast" or "wchar_t" or "decltype" or "noexcept" or "static_assert";

	private static ReadOnlySpan<char> Bare(ReadOnlySpan<char> type) {
		int argument = type.IndexOf('<');
		return argument < 0 ? type : type[..argument];
	}

	private static string? Argument(string? type) {
		int argument = type?.IndexOf('<') ?? -1;
		return argument < 0 || argument + 1 >= type!.Length ? null : type[(argument + 1)..];
	}

	public static CppHit? Function(CppQuery query, int line) {
		CppHit? best = null;
		int size = int.MaxValue;

		for (int i = 0; i < query.File.Symbols.Length; i++) {
			ref readonly CppSymbol symbol = ref query.File.Symbols[i];

			if (symbol.Kind != CppKind.Function || !symbol.IsDefinition || line < symbol.StartLine || line > symbol.EndLine || symbol.EndLine - symbol.StartLine >= size) continue;

			best = new CppHit(query.File, i);
			size = symbol.EndLine - symbol.StartLine;
		}

		return best;
	}

	private string EnclosingScope(CppQuery query, int token) {
		CppToken at = query.Tokens[token];

		if (Function(query, at.Line) is { } function && (at.Line, at.Column) is var position && position.CompareTo((function.Symbol.Line, function.Symbol.Column)) > 0) return function.Symbol.Scope;

		string scope = string.Empty;
		int size = int.MaxValue;

		foreach (ref readonly CppSymbol symbol in query.File.Symbols.AsSpan()) {
			if (!(symbol.HasMembers || symbol.Kind == CppKind.Namespace) || !symbol.IsDefinition || at.Line <= symbol.Line && !(at.Line == symbol.Line && at.Column > symbol.Column) || at.Line > symbol.EndLine || symbol.EndLine - symbol.StartLine >= size) continue;

			scope = symbol.Scope.Length == 0 ? symbol.Name : symbol.Scope + "::" + symbol.Name;
			size = symbol.EndLine - symbol.StartLine;
		}

		return scope;
	}

	private int Score(CppQuery query, CppFile file) {
		int score = CppIndex.Proximity(file.Path, query.File.Path) * 4;

		if (ReferenceEquals(file, query.File)) score += 1000;
		else if (query.Closure.Contains(file)) score += 300;

		if (file.IsSystem) score -= 50;

		return score;
	}

	private int ClassScore(CppQuery query, in CppHit hit) => Score(query, hit.File) + (hit.Symbol.IsDefinition ? 2000 : 0) + (hit.Symbol.HasMembers || hit.Symbol.Kind == CppKind.Enum ? 20 : 0);

	public CppHit? ResolveType(CppQuery query, ReadOnlySpan<char> type, string scope, out string? argument, int depth = 0, bool follow = true) {
		argument = Argument(type.ToString());
		ReadOnlySpan<char> bare = Bare(type);
		ReadOnlySpan<char> name = CppNames.Last(bare);

		if (depth > MaximumTypeDepth || name.IsEmpty) return null;

		if (scope.Length > 0 && FindNested(query, name, scope, depth) is { } nested) return follow && nested.Symbol.Kind == CppKind.Typedef ? Follow(query, nested, scope, ref argument, depth) : nested;

		ReadOnlySpan<char> container = bare.Length > name.Length + 2 ? CppNames.Last(bare[..^(name.Length + 2)]) : default;
		CppHit? best = null;
		CppHit? alias = null;
		int bestScore = int.MinValue;
		int aliasScore = int.MinValue;

		foreach (CppHit hit in index.Lookup(name)) {
			ref readonly CppSymbol symbol = ref hit.Symbol;

			if (symbol.Kind == CppKind.Macro) {
				if (symbol.Type is null || name.SequenceEqual(symbol.Type)) continue;

				int near = Score(query, hit.File);

				if (near <= aliasScore) continue;

				alias = hit;
				aliasScore = near;
				continue;
			}

			if (!symbol.IsType && symbol.Kind != CppKind.Typedef) continue;

			int score = ClassScore(query, hit);

			if (!container.IsEmpty && symbol.Container.SequenceEqual(container)) score += 4000;
			else if (symbol.Scope.Length > 0 && !scope.StartsWith(symbol.Scope, StringComparison.Ordinal)) score -= IsMember(hit) ? 600 : 10;

			if (symbol.Kind == CppKind.Typedef) score -= 200;

			if (score <= bestScore) continue;

			best = hit;
			bestScore = score;
		}

		if (alias is { } macro && query.Closure.Contains(macro.File)) {
			CppHit? target = ResolveType(query, macro.Symbol.Type, string.Empty, out string? targetArgument, depth + 1);

			if (target is { } aliased && (best is not { } direct || !direct.Symbol.IsDefinition || Score(query, aliased.File) > Score(query, direct.File))) {
				argument ??= targetArgument;
				return aliased;
			}
		}

		if (follow && best is { Symbol.Kind: CppKind.Typedef } typedef) return Follow(query, typedef, scope, ref argument, depth);

		return best;
	}

	private CppHit? Follow(CppQuery query, in CppHit typedef, string scope, ref string? argument, int depth) {
		if (typedef.Symbol.Type is not { } target || depth > MaximumTypeDepth) return typedef;

		CppHit? followed = ResolveType(query, target, CppNames.Last(target).SequenceEqual(typedef.Symbol.Name) ? string.Empty : scope, out string? inner, depth + 1);

		if (followed is not { Symbol.IsType: true }) return typedef;

		argument = inner ?? argument;
		return followed;
	}

	private CppHit? FindNested(CppQuery query, ReadOnlySpan<char> name, string scope, int depth) {
		List<CppHit> hits = index.Lookup(name);
		bool any = false;

		foreach (CppHit hit in hits) any |= hit.Symbol.Scope.Length > 0 && (hit.Symbol.IsType || hit.Symbol.Kind == CppKind.Typedef);

		if (!any) return null;

		HashSet<string> visited = [];
		return Search(scope, name, depth);

		CppHit? Search(string current, ReadOnlySpan<char> name, int depth) {
			ReadOnlySpan<char> container = CppNames.Last(current);

			if (depth > MaximumTypeDepth || container.IsEmpty || !visited.Add(container.ToString())) return null;

			CppHit? best = null;
			int bestScore = int.MinValue;

			foreach (CppHit hit in hits) {
				if (!hit.Symbol.Container.SequenceEqual(container) || hit.Symbol.Scope.Length == 0 || !(hit.Symbol.IsType || hit.Symbol.Kind == CppKind.Typedef)) continue;

				int score = ClassScore(query, hit);

				if (score <= bestScore) continue;

				best = hit;
				bestScore = score;
			}

			if (best is not null) return best;

			if (FindClass(query, container)?.Symbol.Type is not { } bases) return null;

			foreach (Range part in bases.AsSpan().Split(','))
				if (Search(Bare(bases.AsSpan(part)).ToString(), name, depth + 1) is { } found) return found;

			return null;
		}
	}

	private CppHit? FindClass(CppQuery query, ReadOnlySpan<char> name) {
		CppHit? best = null;
		int bestScore = int.MinValue;

		foreach (CppHit hit in index.Lookup(name)) {
			if (!hit.Symbol.HasMembers || !hit.Symbol.IsDefinition) continue;

			int score = ClassScore(query, hit);

			if (score <= bestScore) continue;

			best = hit;
			bestScore = score;
		}

		return best;
	}

	private static bool Within(in CppHit owner, in CppHit member) => ReferenceEquals(owner.File, member.File) && member.Symbol.Line >= owner.Symbol.StartLine && member.Symbol.Line <= owner.Symbol.EndLine;

	public List<CppHit> Members(CppQuery query, in CppHit owner, ReadOnlySpan<char> name, HashSet<string>? visited = null) {
		visited ??= [];
		List<CppHit> found = [];

		if (!visited.Add(owner.Symbol.Name) || visited.Count > 64) return found;

		if (owner.Symbol.Kind == CppKind.Enum) {
			foreach (CppHit hit in index.Lookup(name))
				if (hit.Symbol.Kind == CppKind.Enumerator && Within(owner, hit)) found.Add(hit);

			return found;
		}

		List<CppHit>? outside = null;

		foreach (CppHit hit in index.Lookup(name)) {
			if (hit.Symbol.Scope.Length == 0 || !hit.Symbol.Container.SequenceEqual(owner.Symbol.Name) || hit.Symbol.Kind == CppKind.Macro) {
				if (hit.Symbol.Kind == CppKind.Enumerator && Within(owner, hit)) found.Add(hit);

				continue;
			}

			if (Within(owner, hit)) found.Add(hit);
			else if (hit.Symbol.IsDefinition && hit.Symbol.Kind is CppKind.Function or CppKind.Field && !IsInside(query, hit)) (outside ??= []).Add(hit);
		}

		if (outside is not null) found.AddRange(outside);

		if (found.Count > 0 || owner.Symbol.Type is not { } bases) return found;

		foreach (Range part in bases.AsSpan().Split(',')) {
			string scope = owner.Symbol.Scope;

			if (ResolveType(query, bases.AsSpan(part), scope, out _) is { Symbol.HasMembers: true } parent) {
				found = Members(query, parent, name, visited);

				if (found.Count > 0) return found;
			}
		}

		return found;
	}

	private static bool IsInside(CppQuery query, in CppHit member) {
		foreach (ref readonly CppSymbol symbol in member.File.Symbols.AsSpan())
			if (symbol.HasMembers && symbol.IsDefinition && symbol.Name == CppNames.Last(member.Symbol.Scope) && member.Symbol.Line >= symbol.StartLine && member.Symbol.Line <= symbol.EndLine) return true;

		return false;
	}

	public static CppLocal? FindLocal(CppQuery query, int token) {
		ReadOnlySpan<char> name = query.Word(token);

		if (name.IsEmpty || Function(query, query.Tokens[token].Line) is not { } function) return null;

		int at = Math.Min(query.FirstOn(function.Symbol.StartLine), token);

		CppLocal? found = null;
		Stack<CppLocal?> scopes = [];
		Stack<bool> braces = [];
		bool start = false;
		bool signature = false;

		for (; at <= token; at++) {
			CppToken current = query.Tokens[at];

			if (current.Is('#') && (at == 0 || query.Tokens[at - 1].Line < current.Line)) {
				while (at < token && query.Tokens[at + 1].Line == current.Line) at++;

				continue;
			}

			if (start && current.Kind is CppTokenKind.Identifier or CppTokenKind.Scope) {
				bool parameter = braces.Count > 0 && !braces.Peek();
				Declare(query, ref at, name, token, parameter, ref found);
				start = false;
				current = query.Tokens[Math.Min(at, token)];
			}

			if (at > token) break;

			if (current.Kind != CppTokenKind.Punctuation) {
				start = false;
				continue;
			}

			switch (current.Character) {
				case '{':
					scopes.Push(found);
					braces.Push(true);
					start = true;
					break;
				case '}':
					if (scopes.Count > 0) {
						CppLocal? outer = scopes.Pop();
						braces.Pop();

						if (braces.Count > 0 || at < token) found = outer;
					}

					start = true;
					break;
				case '(':
					ReadOnlySpan<char> before = query.Word(at - 1);
					bool declares = !signature && at > 0 && query.Tokens[at - 1].Line * 100000L + query.Tokens[at - 1].Column >= function.Symbol.Line * 100000L + function.Symbol.Column || before is "for" or "if" or "while" or "switch" or "catch" || query.Is(at - 1, ']') || before.Contains("FOR_EACH", StringComparison.Ordinal);
					signature |= declares;

					if (before.Contains("FOR_EACH", StringComparison.Ordinal) && query.Close(at) - 1 is var counter && counter <= token && query.Word(counter).SequenceEqual(name)) found = new CppLocal(counter, "int", -1, false);

					scopes.Push(found);
					braces.Push(!declares);
					start = declares;
					break;
				case ')':
					if (scopes.Count > 0 && query.Open(at) is var open) {
						scopes.Pop();
						braces.Pop();
						start = open > 0 && query.Word(open - 1) is "for" or "if" or "while" or "switch";
					}

					break;
				case ',':
					start = braces.Count > 0 && !braces.Peek();
					break;
				case ';' or ':':
					start = true;
					break;
				default:
					start = false;
					break;
			}
		}

		return found ?? (query.Word(token - 1) is "goto" || query.Is(token + 1, ':') ? FindLabel(query, name, function) : null);
	}

	private static CppLocal? FindLabel(CppQuery query, ReadOnlySpan<char> name, in CppHit function) {
		for (int i = query.FirstOn(function.Symbol.StartLine); i < query.Tokens.Length && query.Tokens[i].Line <= function.Symbol.EndLine; i++)
			if (query.Is(i + 1, ':') && query.Word(i).SequenceEqual(name) && (query.Is(i - 1, ';') || query.Is(i - 1, '}') || query.Is(i - 1, '{') || query.Is(i - 1, ')'))) return new CppLocal(i, null, -1, false);

		return null;
	}

	private static void Declare(CppQuery query, ref int at, ReadOnlySpan<char> name, int limit, bool parameter, ref CppLocal? found) {
		int index = at;

		while (IsQualifier(query.Word(index))) index++;

		if (query.IsKind(index, CppTokenKind.Scope)) index++;

		int type = index;
		bool builtin = false;

		if (!query.IsIdentifier(index) || IsStatementKeyword(query.Word(index))) return;

		while (query.Word(index) is "unsigned" or "signed" or "long" or "short" or "int" or "char" or "double" or "float" or "__int64") {
			builtin = true;
			index++;
		}

		if (!builtin) {
			index++;

			while (true) {
				if (query.Is(index, '<') && query.CloseAngle(index) is > 0 and int close) index = close + 1;

				if (!query.IsKind(index, CppTokenKind.Scope) || !query.IsIdentifier(index + 1)) break;

				index += 2;
			}
		}

		string? text = null;

		while (true) {
			while (query.Is(index, '*') || query.Is(index, '&') || query.Word(index) is "const" or "volatile" or "__restrict" or "restrict") index++;

			if (query.IsIdentifier(index) && query.IsIdentifier(index + 1) && !query.Word(index).ContainsAnyInRange('a', 'z')) index++;

			if (query.Is(index, '(') && query.Is(index + 1, '*') && query.IsIdentifier(index + 2)) index += 2;

			if (!query.IsIdentifier(index) || IsKeyword(query.Word(index))) return;

			int next = index + 1;

			while (query.Is(next, '[')) next = query.Close(next) + 1;

			if (query.IsIdentifier(next) && !query.Word(next).ContainsAnyInRange('a', 'z')) next++;

			if (next < query.Tokens.Length && !(query.Tokens[next] is { Kind: CppTokenKind.Punctuation, Character: ';' or '=' or ',' or '(' or '{' or ':' or ')' })) return;

			if (index <= limit && query.Word(index).SequenceEqual(name)) {
				text ??= query.TypeText(type);
				int initializer = query.Is(next, '=') || query.Is(next, ':') || query.Is(next, '{') ? next + 1 : -1;

				found = new CppLocal(index, text, initializer, query.Is(next, ':'));
			}

			at = Math.Min(index + 1, limit);

			if (parameter) return;

			index = next;

			while (index < query.Tokens.Length && !query.Is(index, ',') && !query.Is(index, ';') && !query.Is(index, ')') && !query.Is(index, '}')) {
				if (query.Is(index, '{') || query.Is(index, '(') || query.Is(index, '[')) {
					int close = query.Close(index);

					if (close >= limit) return;

					index = close + 1;
				}
				else if (query.Is(index, ':')) return;
				else index++;
			}

			if (!query.Is(index, ',') || index >= limit) return;

			at = index;
			index++;
		}
	}

	public string? TypeOf(CppQuery query, int end, int depth = 0) {
		if (end < 0 || depth > MaximumTypeDepth) return null;

		if (query.Is(end, ']')) {
			int open = query.Open(end);

			if (open <= 0) return null;

			string? container = TypeOf(query, open - 1, depth + 1);

			if (container is null) return null;

			if (Argument(container) is { Length: > 0 } element) return element;

			return ResolveType(query, container, string.Empty, out string? argument) is not null && argument is not null ? argument : container;
		}

		if (query.Is(end, ')')) {
			int open = query.Open(end);

			if (open < 0) return null;

			if (query.IsIdentifier(open - 1) && !IsStatementKeyword(query.Word(open - 1))) return CallType(query, open - 1, depth);

			if (query.Is(open - 1, '>') && query.OpenAngle(open - 1) is > 0 and int angle && query.IsIdentifier(angle - 1)) {
				if (query.Word(angle - 1).EndsWith("_cast") || query.Word(angle - 1).EndsWith("Cast")) return query.TypeText(angle + 1);

				return CallType(query, angle - 1, depth) is { } called && !IsTemplateParameter(called) ? called : query.TypeText(angle + 1);
			}

			int inner = open + 1;

			if (query.Is(inner, '(')) {
				int closed = query.Close(inner);
				int last = closed - 1;

				while (query.Is(last, '*') || query.Is(last, '&') || query.Word(last) is "const") last--;

				if (closed < end - 1 && (query.IsIdentifier(last) || query.Is(last, '>')) && !query.IsAccess(closed + 1) && (query.IsIdentifier(closed + 1) || query.Is(closed + 1, '(') || query.Is(closed + 1, '&') || query.Is(closed + 1, '*'))) return query.TypeText(inner + 1);
			}

			return TypeOf(query, end - 1, depth + 1);
		}

		if (!query.IsIdentifier(end)) return null;

		if (query.Word(end) is "this") return CppNames.Last(EnclosingScope(query, end)).ToString();

		CppResolution resolution = Resolve(query, end, depth + 1);

		if (resolution.Local is { } local) return LocalType(query, local, depth);

		return MemberType(query, resolution, end, depth);
	}

	private static bool IsTemplateParameter(ReadOnlySpan<char> type) => type.Length is 1 && char.IsAsciiLetterUpper(type[0]) || type is "_Ty" or "_Ty1" or "value_type" or "reference" or "const_reference" or "pointer" or "ElemType_t";

	private string? MemberType(CppQuery query, in CppResolution resolution, int token, int depth) {
		string? type = null;

		foreach (CppHit hit in resolution.Hits) {
			if (hit.Symbol.IsType || hit.Symbol.Kind == CppKind.Typedef) return hit.Symbol.Name;

			type ??= hit.Symbol.Type;
		}

		if (type is null || !IsTemplateParameter(Bare(type)) || !query.IsAccess(token - 1)) return type;

		string? owner = TypeOf(query, token - 2, depth + 1);

		if (Argument(owner) is { } argument) return argument;

		return owner is not null && ResolveType(query, owner, string.Empty, out string? resolved) is not null ? resolved ?? type : type;
	}

	private string? CallType(CppQuery query, int name, int depth) {
		CppResolution resolution = Resolve(query, name, depth + 1);

		if (resolution.Local is { } local) return LocalType(query, local, depth);

		return MemberType(query, resolution, name, depth);
	}

	private string? LocalType(CppQuery query, in CppLocal local, int depth) {
		if (local.Type is not "auto") return local.Type;

		int start = local.Initializer;

		if (start < 0 || depth > MaximumTypeDepth) return null;

		while (query.Is(start, '*') || query.Is(start, '&')) start++;

		if (query.Word(start) is "new") return query.TypeText(start + 1);

		int end = start;

		while (end < query.Tokens.Length && !query.Is(end, ';') && !query.Is(end, ',') && !query.Is(end, ')') && !query.Is(end, '}')) {
			if (query.Is(end, '(') || query.Is(end, '[') || query.Is(end, '{')) end = query.Close(end) + 1;
			else end++;
		}

		string? type = TypeOf(query, end - 1, depth + 1);
		return local.Range ? Argument(type) ?? type : type;
	}

	private static int CallArguments(CppQuery query, int token) {
		int open = token + 1;

		if (query.Is(open, '<') && query.CloseAngle(open) is > 0 and int angle) open = angle + 1;

		if (!query.Is(open, '(')) return -1;

		int close = query.Close(open);

		if (close >= query.Tokens.Length) return -1;

		if (close == open + 1) return 0;

		int count = 1;

		for (int i = open + 1; i < close; i++) {
			if (query.Is(i, '(') || query.Is(i, '[') || query.Is(i, '{')) i = query.Close(i);
			else if (query.Is(i, ',')) count++;
		}

		return count;
	}

	public CppResolution Resolve(CppQuery query, int token, int depth = 0) {
		ReadOnlySpan<char> name = query.Word(token);

		if (name.IsEmpty || depth > MaximumTypeDepth || IsKeyword(name)) return CppResolution.None;

		string scope = EnclosingScope(query, token);
		bool destructor = query.Is(token - 1, '~') && (query.IsKind(token - 2, CppTokenKind.Scope) || CppNames.Last(scope).SequenceEqual(name));
		int previous = destructor ? token - 2 : token - 1;

		if (destructor) name = "~" + name.ToString();

		int arguments = CallArguments(query, token);

		if (query.IsKind(previous, CppTokenKind.Scope)) {
			int qualifier = previous - 1;

			if (query.Is(qualifier, '>') && query.OpenAngle(qualifier) is > 0 and int angle) qualifier = angle - 1;

			if (!query.IsIdentifier(qualifier)) return new CppResolution(Choose(query, index.Lookup(name), arguments, scope, name), null, true);

			ReadOnlySpan<char> container = query.Word(qualifier);
			string owner = container.ToString();

			if (query.IsKind(qualifier - 1, CppTokenKind.Scope) && query.IsIdentifier(qualifier - 2)) owner = query.Word(qualifier - 2).ToString() + "::" + owner;

			if (ResolveType(query, owner, scope, out _) is { } type) {
				List<CppHit> members = Members(query, type, name);

				if (members.Count > 0) return new CppResolution(Choose(query, members, arguments, scope, name), null, true);
			}

			List<CppHit> scoped = [];

			foreach (CppHit hit in index.Lookup(name))
				if (hit.Symbol.Scope.Length > 0 && hit.Symbol.Container.SequenceEqual(container)) scoped.Add(hit);

			return scoped.Count > 0 ? new CppResolution(Choose(query, scoped, arguments, scope, name), null, true) : new CppResolution(Choose(query, index.Lookup(name), arguments, scope, name), null, false);
		}

		if (query.IsAccess(previous)) {
			if (TypeOf(query, previous - 1, depth + 1) is { } type) {
				if (ResolveType(query, type, scope, out string? argument) is { } owner) {
					List<CppHit> members = Members(query, owner, name);

					if (members.Count > 0) return new CppResolution(Choose(query, members, arguments, scope, name), null, true);
				}

				if (argument is not null && ResolveType(query, argument, scope, out _) is { } pointed) {
					List<CppHit> members = Members(query, pointed, name);

					if (members.Count > 0) return new CppResolution(Choose(query, members, arguments, scope, name), null, true);
				}
			}

			List<CppHit> possible = [];

			foreach (CppHit hit in index.Lookup(name))
				if (hit.Symbol.Scope.Length > 0 && hit.Symbol.Kind is CppKind.Function or CppKind.Field) possible.Add(hit);

			return new CppResolution(Choose(query, possible, arguments, scope, name), null, false);
		}

		if (depth < MaximumTypeDepth && FindLocal(query, token) is { } local) return new CppResolution([], local, true);

		if (scope.Length > 0 && !query.IsKind(token + 1, CppTokenKind.Scope)) {
			ReadOnlySpan<char> container = CppNames.Last(scope);

			if (!name.SequenceEqual(container) && ResolveType(query, container, string.Empty, out _) is { Symbol.HasMembers: true } owner) {
				List<CppHit> members = Members(query, owner, name);

				if (members.Count > 0) return new CppResolution(Choose(query, members, arguments, scope, name), null, true);
			}
		}

		if (query.IsKind(token + 1, CppTokenKind.Scope) || arguments < 0) {
			if (scope.Length > 0 && FindNested(query, name, scope, 0) is { } nested) return new CppResolution([nested], null, true);
		}

		if (arguments < 0 && ResolveType(query, name, scope, out _, follow: false) is { } named) return new CppResolution([named], null, true);

		return new CppResolution(Choose(query, index.Lookup(name), arguments, scope, name), null, true);
	}

	private bool IsMember(in CppHit hit) {
		if (hit.Symbol.Scope.Length == 0 || hit.Symbol.Kind is CppKind.Enumerator) return false;

		if (hit.Symbol.Kind == CppKind.Field) return true;

		foreach (CppHit owner in index.Lookup(hit.Symbol.Container))
			if (owner.Symbol.HasMembers) return true;

		return false;
	}

	private List<CppHit> Choose(CppQuery query, List<CppHit> hits, int arguments, string scope, ReadOnlySpan<char> name) {
		if (hits.Count <= 1) return hits;

		bool members = true;

		foreach (CppHit hit in hits)
			if (!IsMember(hit)) members = false;

		List<(CppHit Hit, int Score)> scored = new(hits.Count);
		bool defined = false;
		bool functions = false;
		ulong accepted = 0;

		foreach (CppHit hit in hits) {
			ref readonly CppSymbol symbol = ref hit.Symbol;

			if (!members && IsMember(hit)) continue;

			int score = Score(query, hit.File);

			if (symbol.Scope.Length > 0 && scope.StartsWith(symbol.Scope, StringComparison.Ordinal)) score += 40;

			if (symbol.IsType && symbol.IsDefinition) score += 100;

			if (symbol.Kind == CppKind.Macro && symbol.Type is not null && name.SequenceEqual(symbol.Type)) score -= 500;

			scored.Add((hit, score));
			defined |= symbol.IsDefinition;
			functions |= symbol.Kind == CppKind.Function;

			if (symbol.Kind == CppKind.Function && arguments >= 0 && symbol.Accepts(arguments)) accepted |= 1ul << Math.Min((int)symbol.MaximumArguments, 63);
		}

		int declared = int.MinValue;
		CppFile? header = null;

		foreach ((CppHit hit, int score) in scored) {
			if (hit.Symbol.Kind != CppKind.Function || hit.Symbol.IsDefinition || score <= declared) continue;

			declared = score;
			header = hit.File;
		}

		List<CppHit> best = [];
		int bestScore = int.MinValue;
		bool function = arguments >= 0;

		foreach ((CppHit hit, int initial) in scored) {
			ref readonly CppSymbol symbol = ref hit.Symbol;

			if (defined && !symbol.IsDefinition) continue;

			if (accepted != 0 && symbol.Kind == CppKind.Function && (accepted & (1ul << Math.Min((int)symbol.MaximumArguments, 63))) == 0) continue;

			int score = initial;

			if (symbol.Kind == CppKind.Function && header is not null && !ReferenceEquals(hit.File, query.File) && index.Closure(hit.File).Contains(header)) score += 300;

			if (function && symbol.Kind is CppKind.Function or CppKind.Macro) score += 20;

			if (functions && symbol.Kind == CppKind.Macro) score -= 350;

			if (score < bestScore) continue;

			if (score > bestScore) best.Clear();

			best.Add(hit);
			bestScore = score;
		}

		return best;
	}

	public List<CppHit> Counterparts(CppQuery query, in CppHit self) {
		CppSymbol symbol = self.Symbol;
		List<CppHit> matching = [];
		List<CppHit> exact = [];

		if (symbol.Kind is CppKind.Macro or CppKind.Enumerator or CppKind.Typedef) return matching;

		foreach (CppHit hit in index.Lookup(symbol.Name)) {
			ref readonly CppSymbol other = ref hit.Symbol;

			if (hit == self || other.IsDefinition == symbol.IsDefinition && symbol.Kind != CppKind.Field || !other.Container.SequenceEqual(symbol.Container)) continue;

			if (other.Kind != symbol.Kind && !(other.IsType && symbol.IsType)) continue;

			matching.Add(hit);

			if (other.MaximumArguments == symbol.MaximumArguments) exact.Add(hit);
		}

		List<CppHit> candidates = exact.Count > 0 ? exact : matching;
		List<CppHit> best = [];
		int bestScore = int.MinValue;

		foreach (CppHit hit in candidates) {
			int score = Score(query, hit.File) + (ReferenceEquals(hit.File, query.File) || !index.Closure(hit.File).Contains(query.File) ? 0 : 300);

			if (score < bestScore) continue;

			if (score > bestScore) best.Clear();

			best.Add(hit);
			bestScore = score;
		}

		return best;
	}

	public static CppHit? SymbolAt(CppQuery query, int token) {
		CppToken at = query.Tokens[token];

		for (int i = 0; i < query.File.Symbols.Length; i++) {
			ref readonly CppSymbol symbol = ref query.File.Symbols[i];

			if (symbol.Line == at.Line && symbol.Column == at.Column && symbol.Name is not ("BaseClass" or "ThisClass")) return new CppHit(query.File, i);
		}

		return null;
	}

	public bool Derives(CppQuery query, ReadOnlySpan<char> name, ReadOnlySpan<char> ancestor, int depth = 0) {
		if (name.SequenceEqual(ancestor)) return true;

		if (depth > 24 || FindClass(query, name)?.Symbol.Type is not { } bases) return false;

		foreach (Range part in bases.AsSpan().Split(','))
			if (Derives(query, CppNames.Last(Bare(bases.AsSpan(part))), ancestor, depth + 1)) return true;

		return false;
	}
}
