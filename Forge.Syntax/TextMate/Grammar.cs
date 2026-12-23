using System.Text.Json;
using System.Text.RegularExpressions;

namespace Forge.Syntax.TextMate;

public sealed class GrammarRule
{
	public string? Name { get; init; }

	public string? ContentName { get; init; }

	public string? Match { get; init; }

	public string? Begin { get; init; }

	public string? End { get; init; }

	public string? While { get; init; }

	public string? Include { get; init; }

	public Dictionary<int, string>? Captures { get; init; }

	public Dictionary<int, string>? BeginCaptures { get; init; }

	public Dictionary<int, string>? EndCaptures { get; init; }

	public List<GrammarRule> Patterns { get; init; } = [];

	public Dictionary<int, GrammarRule>? CaptureRules { get; init; }

	public Dictionary<int, GrammarRule>? BeginCaptureRules { get; init; }

	public Dictionary<int, GrammarRule>? EndCaptureRules { get; init; }

	public Dictionary<int, string>? WhileCaptures { get; init; }

	public Dictionary<int, GrammarRule>? WhileCaptureRules { get; init; }

	public bool EndPatternLast { get; init; }

	public bool EndRefersToBegin { get; private set; }

	public Grammar? Owner { get; internal set; }

	public GrammarScope? Scope { get; init; }

	private TieredRegex? _match;
	private TieredRegex? _begin;
	private TieredRegex? _end;
	private TieredRegex? _while;
	private bool _compiled;

	public TieredRegex? MatchRegex => Compiled()._match;

	public TieredRegex? BeginRegex => Compiled()._begin;

	public TieredRegex? EndRegex => Compiled()._end;

	public TieredRegex? WhileRegex => Compiled()._while;

	private GrammarRule Compiled() {
		if (_compiled) return this;

		_match = Match is { } match ? TieredRegex.For(match) : null;
		_begin = Begin is { } begin ? TieredRegex.For(begin) : null;
		_end = End is { } end && !(EndRefersToBegin = HasBackReference(end)) ? TieredRegex.For(end) : null;
		_while = While is { } loop && !HasBackReference(loop) ? TieredRegex.For(loop) : null;
		_compiled = true;

		return this;
	}

	public static bool HasBackReference(ReadOnlySpan<char> pattern) {
		for (int i = 0; i + 1 < pattern.Length; i++) {
			if (pattern[i] != '\\') continue;
			if (char.IsAsciiDigit(pattern[++i])) return true;
		}

		return false;
	}
}

public sealed record GrammarScope(Dictionary<string, GrammarRule> Rules, GrammarScope? Outer)
{
	public GrammarRule? Find(ReadOnlySpan<char> name) {
		for (GrammarScope? scope = this; scope is not null; scope = scope.Outer)
			if (scope.Rules.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out GrammarRule? found)) return found;

		return null;
	}
}

public sealed class Grammar
{
	private readonly Dictionary<string, GrammarRule> _repository;

	private Grammar(string scopeName, List<GrammarRule> patterns, Dictionary<string, GrammarRule> repository, List<(ScopeSelector, GrammarRule)> injections) {
		ScopeName = scopeName;
		Patterns = patterns;
		_repository = repository;
		Injections = injections;
	}

	public IReadOnlyList<(ScopeSelector Selector, GrammarRule Rule)> Injections { get; }

	public string ScopeName { get; }

	public List<GrammarRule> Patterns { get; }

	public IReadOnlyList<GrammarRule> Resolve(GrammarRule rule) {
		if (rule.Include is not { Length: > 0 } include) return rule.Patterns;

		Grammar owner = rule.Owner ?? this;

		if (include == "$self") return owner.Patterns;

		if (include == "$base") return Patterns;

		if (include[0] == '#') return rule.Scope?.Find(include.AsSpan(1)) is { } local ? [local] : owner.Repository(include.AsSpan(1));

		int hash = include.IndexOf('#');
		string scope = hash < 0 ? include : include[..hash];
		Grammar? external = scope == owner.ScopeName ? owner : Grammars.ForScope(scope);

		if (external is null) return [];

		return hash < 0 ? external.Patterns : external.Repository(include.AsSpan(hash + 1));
	}

	private IReadOnlyList<GrammarRule> Repository(ReadOnlySpan<char> name) =>
		_repository.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out GrammarRule? found) ? [found] : [];

	public static Grammar? Load(string path) {
		try {
			using FileStream stream = File.OpenRead(path);
			using JsonDocument document = JsonDocument.Parse(stream);

			JsonElement root = document.RootElement;

			if (root.ValueKind != JsonValueKind.Object) return null;

			Dictionary<string, GrammarRule> repository = [with(StringComparer.Ordinal)];
			List<GrammarRule> all = [];

			if (root.TryGetProperty("repository", out JsonElement entries) &&
				entries.ValueKind == JsonValueKind.Object) {
				foreach (JsonProperty entry in entries.EnumerateObject()) {
					if (ReadRule(entry.Value, all) is { } rule) repository[entry.Name] = rule;
				}
			}

			List<(ScopeSelector, GrammarRule)> injections = [];

			if (root.TryGetProperty("injections", out JsonElement injected) && injected.ValueKind == JsonValueKind.Object) {
				foreach (JsonProperty entry in injected.EnumerateObject()) {
					if (ReadRule(entry.Value, all) is { } rule) injections.Add((ScopeSelector.Parse(entry.Name), rule));
				}
			}

			Grammar grammar = new(Text(root, "scopeName") ?? string.Empty, ReadPatterns(root, "patterns", all), repository, injections);

			foreach (GrammarRule rule in all) rule.Owner = grammar;

			return grammar;
		}
		catch (Exception exception) when (exception is IOException or JsonException
			or UnauthorizedAccessException) {
			return null;
		}
	}

	private static string? Text(in JsonElement element, string name) =>
		element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;

	private static List<GrammarRule> ReadPatterns(in JsonElement element, string name, List<GrammarRule> all, GrammarScope? scope = null) {
		List<GrammarRule> rules = [];

		if (!element.TryGetProperty(name, out JsonElement array) ||
			array.ValueKind != JsonValueKind.Array) return rules;

		foreach (JsonElement entry in array.EnumerateArray()) {
			if (ReadRule(entry, all, scope) is { } rule) rules.Add(rule);
		}

		return rules;
	}

	private static GrammarRule? ReadRule(in JsonElement entry, List<GrammarRule> all, GrammarScope? scope = null) {
		if (entry.ValueKind != JsonValueKind.Object) return null;

		if (entry.TryGetProperty("repository", out JsonElement local) && local.ValueKind == JsonValueKind.Object) {
			scope = new GrammarScope([with(StringComparer.Ordinal)], scope);

			foreach (JsonProperty named in local.EnumerateObject())
				if (ReadRule(named.Value, all, scope) is { } found) scope.Rules[named.Name] = found;
		}

		(Dictionary<int, string>? captures, Dictionary<int, GrammarRule>? captureRules) =
			ReadCaptures(entry, "captures", all, scope);

		(Dictionary<int, string>? beginCaptures, Dictionary<int, GrammarRule>? beginCaptureRules) =
			ReadCaptures(entry, "beginCaptures", all, scope);

		(Dictionary<int, string>? endCaptures, Dictionary<int, GrammarRule>? endCaptureRules) =
			ReadCaptures(entry, "endCaptures", all, scope);

		(Dictionary<int, string>? whileCaptures, Dictionary<int, GrammarRule>? whileCaptureRules) =
			ReadCaptures(entry, "whileCaptures", all, scope);

		GrammarRule rule = new() {
			Scope = scope,
			Name = Text(entry, "name"),
			ContentName = Text(entry, "contentName"),
			Match = Text(entry, "match"),
			Begin = Text(entry, "begin"),
			End = Text(entry, "end"),
			While = Text(entry, "while"),
			Include = Text(entry, "include"),
			Captures = captures,
			CaptureRules = captureRules,
			BeginCaptures = beginCaptures ?? (beginCaptureRules is null ? captures : null),
			BeginCaptureRules = beginCaptureRules ?? (beginCaptures is null ? captureRules : null),
			EndCaptures = endCaptures ?? (endCaptureRules is null ? captures : null),
			EndCaptureRules = endCaptureRules ?? (endCaptures is null ? captureRules : null),
			WhileCaptures = whileCaptures ?? (whileCaptureRules is null ? captures : null),
			WhileCaptureRules = whileCaptureRules ?? (whileCaptures is null ? captureRules : null),
			EndPatternLast = entry.TryGetProperty("applyEndPatternLast", out JsonElement last) && (last.ValueKind == JsonValueKind.True || last.ValueKind == JsonValueKind.Number && last.GetInt32() != 0),
			Patterns = ReadPatterns(entry, "patterns", all, scope),
		};

		all.Add(rule);
		return rule;
	}

	private static (Dictionary<int, string>?, Dictionary<int, GrammarRule>?) ReadCaptures(
		in JsonElement owner, string name, List<GrammarRule> all, GrammarScope? scope = null) {
		if (!owner.TryGetProperty(name, out JsonElement entries)) return (null, null);

		Dictionary<int, string>? names = null;
		Dictionary<int, GrammarRule>? rules = null;

		void Read(int group, JsonElement capture) {
			if (capture.ValueKind != JsonValueKind.Object) return;
			if (Text(capture, "name") is { Length: > 0 } text) (names ??= [])[group] = text;
			if (capture.TryGetProperty("patterns", out JsonElement patterns) && patterns.ValueKind == JsonValueKind.Array && patterns.GetArrayLength() > 0) (rules ??= [])[group] = ReadRule(capture, all, scope)!;
		}

		if (entries.ValueKind == JsonValueKind.Array) {
			int index = 0;

			foreach (JsonElement capture in entries.EnumerateArray()) Read(index++, capture);
		}
		else if (entries.ValueKind == JsonValueKind.Object) {
			foreach (JsonProperty entry in entries.EnumerateObject())
				if (int.TryParse(entry.Name, out int group)) Read(group, entry.Value);
		}

		return (names, rules);
	}
}
