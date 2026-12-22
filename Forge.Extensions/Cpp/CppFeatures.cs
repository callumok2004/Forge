using System.Collections.Concurrent;
using System.Text;

using Forge.Common.Commands;

namespace Forge.Extensions.Cpp;

internal sealed class CppFeatures(CppIndex index, Func<string, string?> openText) : ILanguageFeatures
{
	private const int MaximumReferences = 5000;
	private const int MaximumWorkspaceSymbols = 256;

	private static readonly LanguageTriggers Triggers = new(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

	private readonly CppResolver _resolver = new(index);
	private volatile CppQuery? _last;

	public bool Handles(string path) => CppIndex.Handles(path);

	public LanguageTriggers GetTriggers() => Triggers;

	public Task<CompletionList> CompletionsAsync(string path, int line, int column, char trigger, CompletionTrigger kind) => Task.FromResult(new CompletionList([], false));

	public Task<CompletionDetail?> ResolveCompletionAsync(int index) => Task.FromResult<CompletionDetail?>(null);

	public Task<SignatureHelp?> SignatureHelpAsync(string path, int line, int column, char trigger) => Task.FromResult<SignatureHelp?>(null);

	private CppQuery Open(string path) {
		path = CppIndex.Normalize(path);

		string text = openText(path) ?? index.Read(path);

		if (_last is { } last && ReferenceEquals(last.Text, text) && string.Equals(last.File.Path, path, StringComparison.OrdinalIgnoreCase) && ReferenceEquals(index.Current(path, text), last.File) && ReferenceEquals(index.Closure(last.File), last.Closure)) return last;

		return _last = _resolver.Open(path, text);
	}

	public async Task<DefinitionResult?> DefinitionAsync(string path, int line, int column) {
		await index.Ready.ConfigureAwait(false);

		CppQuery query = Open(path);

		if (IncludeAt(query, line, column) is { } include) return new DefinitionResult(line, include.Start, include.End, [new HostLocation(include.Target.Path, 1, 1, 1, 1, string.Empty)]);

		int token = query.TokenAt(line, column);

		if (!query.IsIdentifier(token)) return null;

		CppToken at = query.Tokens[token];
		List<HostLocation> locations = [];

		if (CppResolver.SymbolAt(query, token) is { } self) {
			List<CppHit> counterparts = _resolver.Counterparts(query, self);
			AddLocations(counterparts.Count > 0 ? counterparts : [self], locations);
		}
		else {
			CppResolution resolution = _resolver.Resolve(query, token);

			if (resolution.Local is { } local) {
				CppToken declaration = query.Tokens[local.Token];
				locations.Add(new HostLocation(path, declaration.Line, declaration.Column, declaration.Line, declaration.Column + declaration.Length, LineText(query.Text, declaration)));
			}
			else AddLocations(resolution.Hits, locations);
		}

		return locations.Count == 0 ? null : new DefinitionResult(at.Line, at.Column, at.Column + at.Length, locations);
	}

	private (CppFile Target, int Start, int End)? IncludeAt(CppQuery query, int line, int column) {
		int first = query.TokenAt(line, column);

		if (first < 0) first = 0;

		while (first > 0 && query.Tokens[first - 1].Line == line) first--;

		if (first >= query.Tokens.Length || query.Tokens[first].Line != line || !query.Is(first, '#') || query.Word(first + 1) is not ("include" or "import")) return null;

		ReadOnlySpan<char> text = LineText(query.Text, query.Tokens[first]);
		int open = text.IndexOfAny('"', '<');

		if (open < 0) return null;

		int length = text[(open + 1)..].IndexOfAny('"', '>');

		if (length <= 0 || index.Include(query.File, text.Slice(open + 1, length).ToString()) is not { } target) return null;

		return (target, open + 2, open + 2 + length);
	}

	private void AddLocations(IReadOnlyList<CppHit> hits, List<HostLocation> into) {
		foreach (IGrouping<CppFile, CppHit> group in hits.GroupBy(static hit => hit.File)) {
			string text = hits.Count > 1 ? Text(group.Key.Path) : string.Empty;

			foreach (CppHit hit in group) into.Add(new HostLocation(group.Key.Path, hit.Symbol.Line, hit.Symbol.Column, hit.Symbol.Line, hit.Symbol.Column + hit.Symbol.Name.Length, LineAt(text, hit.Symbol.Line).ToString()));
		}
	}

	private string Text(string path) => openText(path) ?? index.Read(path);

	private static ReadOnlySpan<char> LineAt(ReadOnlySpan<char> text, int line) {
		while (--line > 0) {
			int end = text.IndexOf('\n');

			if (end < 0) return default;

			text = text[(end + 1)..];
		}

		int length = text.IndexOf('\n');
		return (length < 0 ? text : text[..length]).TrimEnd();
	}

	private static string LineText(string text, in CppToken token) {
		int start = token.Start - token.Column + 1;
		int end = text.IndexOf('\n', start);
		return text.AsSpan(start, (end < 0 ? text.Length : end) - start).TrimEnd().ToString();
	}

	public async Task<IReadOnlyList<HostLocation>> ImplementationsAsync(string path, int line, int column) {
		await index.Ready.ConfigureAwait(false);

		CppQuery query = Open(path);
		int token = query.TokenAt(line, column);

		if (!query.IsIdentifier(token)) return [];

		IReadOnlyList<CppHit> targets = CppResolver.SymbolAt(query, token) is { } self ? [self] : _resolver.Resolve(query, token).Hits;
		List<HostLocation> locations = [];

		if (targets.Count == 0) return locations;

		string name = targets[0].Symbol.Name;
		List<CppHit> found = [];

		if (targets[0].Symbol.HasMembers) {
			foreach (CppFile file in index.Files()) {
				for (int i = 0; i < file.Symbols.Length; i++) {
					ref readonly CppSymbol symbol = ref file.Symbols[i];

					if (symbol.HasMembers && symbol.IsDefinition && symbol.Type is not null && symbol.Name != name && _resolver.Derives(query, symbol.Name, name)) found.Add(new CppHit(file, i));
				}
			}
		}
		else if (targets[0].Symbol.Kind == CppKind.Function) {
			string owner = targets[0].Symbol.Container.ToString();

			foreach (CppHit hit in index.Lookup(name))
				if (hit.Symbol.Kind == CppKind.Function && hit.Symbol.IsDefinition && (owner.Length == 0 ? hit.Symbol.Scope.Length == 0 : _resolver.Derives(query, hit.Symbol.Container, owner))) found.Add(hit);
		}

		AddLocations(found, locations);
		return locations;
	}

	public async Task<IReadOnlyList<HostLocation>> ReferencesAsync(string path, int line, int column) {
		await index.Ready.ConfigureAwait(false);

		CppQuery query = Open(path);
		int token = query.TokenAt(line, column);

		if (!query.IsIdentifier(token)) return [];

		if (CppResolver.FindLocal(query, token) is { } local && !query.IsAccess(token - 1) && !query.IsKind(token - 1, CppTokenKind.Scope)) return [.. LocalTokens(query, token, local.Token).Select(found => new HostLocation(path, query.Tokens[found].Line, query.Tokens[found].Column, query.Tokens[found].Line, query.Tokens[found].Column + query.Tokens[found].Length, LineText(query.Text, query.Tokens[found])))];

		string name = query.Word(token).ToString();
		CppResolution target = CppResolver.SymbolAt(query, token) is { } self ? new CppResolution([self], null, true) : _resolver.Resolve(query, token);
		HashSet<(string Name, string Container)> wanted = [.. target.Hits.Select(static hit => (hit.Symbol.Name, hit.Symbol.Container.ToString()))];
		ConcurrentBag<HostLocation> found = [];
		int count = 0;

		Parallel.ForEach(index.Files(), new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, (file, state) => {
			if (file.IsSystem && !ReferenceEquals(file, query.File)) return;

			if (!index.Mentions(file.Path, name)) return;

			CppQuery candidate = ReferenceEquals(file, query.File) ? query : _resolver.Open(file.Path, Text(file.Path));

			for (int i = 0; i < candidate.Tokens.Length; i++) {
				if (!candidate.Word(i).SequenceEqual(name) || !Refers(candidate, i, wanted)) continue;

				CppToken at = candidate.Tokens[i];
				found.Add(new HostLocation(file.Path, at.Line, at.Column, at.Line, at.Column + at.Length, LineText(candidate.Text, at)));

				if (Interlocked.Increment(ref count) >= MaximumReferences) {
					state.Stop();
					return;
				}
			}
		});

		return [.. found.OrderByDescending(location => string.Equals(location.Path, path, StringComparison.OrdinalIgnoreCase)).ThenBy(static location => location.Path, StringComparer.OrdinalIgnoreCase).ThenBy(static location => location.Line).ThenBy(static location => location.Column)];
	}

	private bool Refers(CppQuery query, int token, HashSet<(string Name, string Container)> wanted) {
		if (wanted.Count == 0) return true;

		if (CppResolver.SymbolAt(query, token) is { } self) return wanted.Contains((self.Symbol.Name, self.Symbol.Container.ToString()));

		CppResolution resolution = _resolver.Resolve(query, token);

		if (!resolution.Certain) return true;

		if (resolution.Local is not null) return false;

		foreach (CppHit hit in resolution.Hits)
			if (wanted.Contains((hit.Symbol.Name, hit.Symbol.Container.ToString()))) return true;

		return resolution.Hits.Count == 0;
	}

	private static List<int> LocalTokens(CppQuery query, int token, int declaration) {
		List<int> found = [];

		if (CppResolver.Function(query, query.Tokens[token].Line) is not { } function) return found;

		ReadOnlySpan<char> name = query.Word(token);

		for (int i = declaration; i < query.Tokens.Length && query.Tokens[i].Line <= function.Symbol.EndLine; i++) {
			if (!query.Word(i).SequenceEqual(name) || query.IsAccess(i - 1) || query.IsKind(i - 1, CppTokenKind.Scope)) continue;

			if (i == declaration || CppResolver.FindLocal(query, i) is { } local && local.Token == declaration) found.Add(i);
		}

		return found;
	}

	public Task<IReadOnlyList<DocumentHighlight>> DocumentHighlightsAsync(string path, int line, int column) {
		if (openText(CppIndex.Normalize(path)) is null) return Task.FromResult<IReadOnlyList<DocumentHighlight>>([]);

		CppQuery query = Open(path);
		int token = query.TokenAt(line, column);

		if (!query.IsIdentifier(token)) return Task.FromResult<IReadOnlyList<DocumentHighlight>>([]);

		List<int> found = [];

		if (!query.IsAccess(token - 1) && !query.IsKind(token - 1, CppTokenKind.Scope) && CppResolver.FindLocal(query, token) is { } local) found = LocalTokens(query, token, local.Token);
		else {
			ReadOnlySpan<char> name = query.Word(token);

			for (int i = 0; i < query.Tokens.Length; i++)
				if (query.Word(i).SequenceEqual(name)) found.Add(i);
		}

		return Task.FromResult<IReadOnlyList<DocumentHighlight>>([.. found.Select(i => new DocumentHighlight(query.Tokens[i].Line, query.Tokens[i].Column, query.Tokens[i].Line, query.Tokens[i].Column + query.Tokens[i].Length, DocumentHighlightKind.Text))]);
	}

	public async Task<string?> HoverAsync(string path, int line, int column) {
		await index.Ready.ConfigureAwait(false);

		CppQuery query = Open(path);
		int token = query.TokenAt(line, column);

		if (!query.IsIdentifier(token)) return null;

		CppResolution resolution = CppResolver.SymbolAt(query, token) is { } self ? new CppResolution([self], null, true) : _resolver.Resolve(query, token);

		if (resolution.Local is { } local) {
			CppToken at = query.Tokens[local.Token];
			string? type = local.Type is "auto" ? _resolver.TypeOf(query, local.Token)?.Replace("<", "<…>", StringComparison.Ordinal) : null;
			return Code(type is null ? Statement(query.Text, at) : type + " " + query.Word(local.Token).ToString());
		}

		if (resolution.Hits.Count == 0) return null;

		CppHit hit = resolution.Hits[0];

		if (hit.Symbol.Kind == CppKind.Function) {
			foreach (CppHit other in _resolver.Counterparts(query, hit))
				if (!other.Symbol.IsDefinition) hit = other;
		}

		string text = Text(hit.File.Path);
		string code = Declaration(text, hit.Symbol);
		string container = hit.Symbol.Scope;
		string documentation = Comment(text, hit.Symbol.StartLine);
		StringBuilder hover = new(Code(container.Length > 0 && hit.Symbol.Kind != CppKind.Namespace ? "// In " + container + "\n" + code : code));

		if (documentation.Length > 0) hover.Append("\n\n").Append(documentation);

		if (!resolution.Certain && resolution.Hits.Count > 1) hover.Append("\n\n+").Append(resolution.Hits.Count - 1).Append(" more");

		return hover.ToString();
	}

	private static string Code(string code) => "```cpp\n" + code + "\n```";

	private static string Statement(string text, in CppToken at) {
		int start = at.Start;
		int depth = 0;

		while (start > 0 && text[start - 1] is not (';' or '{' or '}')) {
			char previous = text[start - 1];

			if (previous == ')') depth++;
			else if (previous == '(' && --depth < 0) break;
			else if (previous == ',' && depth == 0) break;

			start--;
		}

		int end = at.Start + at.Length;

		while (end < text.Length && text[end] is '[' or ']' || end < text.Length && char.IsLetterOrDigit(text[end])) end++;

		ReadOnlySpan<char> statement = text.AsSpan(start, end - start).Trim();
		int newLine = statement.LastIndexOf('\n');
		return (newLine < 0 ? statement : statement[(newLine + 1)..].Trim()).ToString();
	}

	private static string Declaration(string text, in CppSymbol symbol) {
		ReadOnlySpan<char> rest = text;

		for (int line = 1; line < symbol.StartLine; line++) {
			int next = rest.IndexOf('\n');

			if (next < 0) return symbol.Name;

			rest = rest[(next + 1)..];
		}

		if (symbol.Kind == CppKind.Macro) {
			int lines = Math.Min(symbol.EndLine - symbol.StartLine + 1, 12);
			int end = 0;

			for (int i = 0; i < lines && end < rest.Length; i++) {
				int next = rest[end..].IndexOf('\n');
				end = next < 0 ? rest.Length : end + next + 1;
			}

			return rest[..end].TrimEnd().ToString();
		}

		StringBuilder code = new();
		bool space = false;
		int depth = 0;

		for (int i = 0; i < rest.Length && code.Length < 600; i++) {
			char character = rest[i];

			if (character == '/' && i + 1 < rest.Length && rest[i + 1] == '/') {
				int next = rest[i..].IndexOf('\n');

				if (next < 0) break;

				i += next;
				space = true;
				continue;
			}

			if (character == '/' && i + 1 < rest.Length && rest[i + 1] == '*') {
				int close = rest[i..].IndexOf("*/");

				if (close < 0) break;

				i += close + 1;
				space = true;
				continue;
			}

			if (character is '(') depth++;
			else if (character is ')') depth--;

			if (character is '{' or ';' || (character == ',' && depth == 0 && symbol.Kind is CppKind.Enumerator or CppKind.Field or CppKind.Variable) || (character == '}' && symbol.Kind == CppKind.Enumerator) || (character == ':' && symbol.Kind == CppKind.Function && depth == 0 && i > 0 && rest[i - 1] != ':' && i + 1 < rest.Length && rest[i + 1] != ':')) break;

			if (char.IsWhiteSpace(character)) {
				space = code.Length > 0;
				continue;
			}

			if (space) code.Append(' ');

			space = false;
			code.Append(character);
		}

		return code.ToString().TrimEnd();
	}

	private static string Comment(ReadOnlySpan<char> text, int line) {
		List<string> lines = [];
		int start = 0;

		for (int current = 1; current < line; current++) {
			int next = text[start..].IndexOf('\n');

			if (next < 0) return string.Empty;

			start += next + 1;
		}

		bool block = false;

		while (start > 0 && lines.Count < 24) {
			int previous = text[..(start - 1)].LastIndexOf('\n') + 1;
			ReadOnlySpan<char> content = text[previous..(start - 1)].Trim();
			start = previous;

			if (!block && content.EndsWith("*/")) block = true;
			else if (!block && !content.StartsWith("//")) break;

			bool first = block && content.StartsWith("/*");
			ReadOnlySpan<char> clean = content.Trim("/*!<- \t").Trim();

			if (!clean.IsEmpty && !clean.StartsWith("template")) lines.Add(clean.StartsWith("Purpose:") ? clean["Purpose:".Length..].Trim().ToString() : clean.ToString());

			if (first) break;
		}

		lines.Reverse();
		return string.Join("  \n", lines.Where(static entry => entry.Length > 0).Select(static entry => entry.Replace("<", "\\<", StringComparison.Ordinal).Replace("*", "\\*", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal)));
	}

	public Task<IReadOnlyList<DocumentSymbol>> DocumentSymbolsAsync(string path) {
		path = CppIndex.Normalize(path);

		CppFile file = index.Current(path, Text(path));
		CppSymbol[] symbols = [.. file.Symbols.Where(static symbol => symbol.Name is not ("BaseClass" or "ThisClass") && (symbol.IsDefinition || symbol.Kind is CppKind.Function or CppKind.Field)).OrderBy(static symbol => symbol.StartLine).ThenByDescending(static symbol => symbol.EndLine).ThenBy(static symbol => symbol.Column)];
		List<DocumentSymbol> found = new(symbols.Length);
		Stack<int> ends = [];

		foreach (CppSymbol symbol in symbols) {
			while (ends.TryPeek(out int end) && symbol.StartLine > end) ends.Pop();

			string name = symbol.Kind == CppKind.Function ? symbol.Name + "()" : symbol.Name;
			found.Add(new DocumentSymbol(ends.Count == 0 && symbol.Scope.Length > 0 && symbol.Kind != CppKind.Namespace ? symbol.Scope + "::" + name : name, SymbolKindOf(symbol), ends.Count, symbol.Line, symbol.Column, symbol.StartLine, 1, symbol.EndLine, symbol.EndColumn));

			if (symbol.EndLine > symbol.StartLine && symbol.Kind != CppKind.Macro) ends.Push(symbol.EndLine);
		}

		return Task.FromResult<IReadOnlyList<DocumentSymbol>>(found);
	}

	private static SymbolKind SymbolKindOf(in CppSymbol symbol) => symbol.Kind switch {
		CppKind.Namespace => SymbolKind.Namespace,
		CppKind.Class => SymbolKind.Class,
		CppKind.Struct or CppKind.Union => SymbolKind.Struct,
		CppKind.Enum => SymbolKind.Enum,
		CppKind.Enumerator => SymbolKind.EnumMember,
		CppKind.Typedef => SymbolKind.TypeParameter,
		CppKind.Function => symbol.Scope.Length > 0 ? SymbolKind.Method : SymbolKind.Function,
		CppKind.Field => SymbolKind.Field,
		CppKind.Macro => SymbolKind.Constant,
		_ => SymbolKind.Variable,
	};

	public async Task<IReadOnlyList<WorkspaceSymbol>> WorkspaceSymbolsAsync(string query) {
		await index.Ready.ConfigureAwait(false);

		if (query.Length == 0) return [];

		List<(int Score, CppHit Hit)> found = [];

		foreach (CppFile file in index.Files()) {
			if (file.IsSystem) continue;

			for (int i = 0; i < file.Symbols.Length; i++) {
				ref readonly CppSymbol symbol = ref file.Symbols[i];

				if (!symbol.IsDefinition || symbol.Name.Length < query.Length) continue;

				int at = symbol.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase);

				if (at >= 0) found.Add(((at == 0 ? 0 : 1000) + symbol.Name.Length - query.Length, new CppHit(file, i)));
			}
		}

		return [.. found.OrderBy(static entry => entry.Score).Take(MaximumWorkspaceSymbols).Select(static entry => new WorkspaceSymbol(entry.Hit.Symbol.Name, entry.Hit.Symbol.Scope, SymbolKindOf(entry.Hit.Symbol), entry.Hit.File.Path, entry.Hit.Symbol.Line, entry.Hit.Symbol.Column))];
	}
}
