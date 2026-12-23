using System.Text.RegularExpressions;

namespace Forge.Syntax.TextMate;

public readonly record struct ScopedToken(int Start, int Length, IReadOnlyList<string> Scopes);

public sealed class GrammarState
{
	public static readonly GrammarState Root = new(null, null, [], [], null, null, false);
	public static readonly GrammarState Resumed = new(null, null, [], [], null, null, false);

	private GrammarState(GrammarState? parent, GrammarRule? rule, IReadOnlyList<string> outerScopes, IReadOnlyList<string> scopes, string? endPattern, string? whilePattern, bool openedAtLineEnd) {
		Parent = parent;
		Rule = rule;
		OuterScopes = outerScopes;
		Scopes = scopes;
		EndPattern = endPattern;
		WhilePattern = whilePattern;
		OpenedAtLineEnd = openedAtLineEnd;
	}

	public GrammarState? Parent { get; }

	public GrammarRule? Rule { get; }

	public IReadOnlyList<string> OuterScopes { get; }

	public IReadOnlyList<string> Scopes { get; }

	public string? EndPattern { get; }

	public string? WhilePattern { get; }

	public bool OpenedAtLineEnd { get; }

	private (long Line, int Position, int Anchor) _entered;

	public GrammarState Push(GrammarRule? rule, IReadOnlyList<string> outerScopes, IReadOnlyList<string> scopes, string? endPattern, string? whilePattern, bool openedAtLineEnd) => new(this, rule, outerScopes, scopes, endPattern, whilePattern, openedAtLineEnd);

	public GrammarState EnteredAt(long line, int position, int anchor) {
		_entered = (line, position, anchor);
		return this;
	}

	public int EnterPosition(long line) => _entered.Line == line ? _entered.Position : -1;

	public int EnterAnchor(long line) => _entered.Line == line ? _entered.Anchor : -1;

	public GrammarState Pop() => Parent ?? Resumed;

	public static bool Same(GrammarState? left, GrammarState? right) {
		while (!ReferenceEquals(left, right)) {
			if (left is null || right is null || !ReferenceEquals(left.Rule, right.Rule) || left.OpenedAtLineEnd != right.OpenedAtLineEnd || left.EndPattern != right.EndPattern || left.WhilePattern != right.WhilePattern) return false;
			if (!ReferenceEquals(left.Scopes, right.Scopes) && !left.Scopes.SequenceEqual(right.Scopes)) return false;

			left = left.Parent;
			right = right.Parent;
		}

		return true;
	}
}

public sealed partial class GrammarTokenizer(Grammar grammar)
{
	private const int MaxStepsPerLine = 10_000;

	public Grammar Grammar { get; } = grammar;

	private readonly record struct CachedMatch(int From, Match? Result);

	private readonly Stack<Dictionary<TieredRegex, CachedMatch>> _cachePool = [];

	private static long _lines;

	private long _line;
	private List<ScopedToken> _tokens = [];
	private int _produced;

	private static Match? Search(TieredRegex regex, string line, int position, int anchor, bool first, Dictionary<TieredRegex, CachedMatch> cache) {
		if (!first) regex = regex.NotFirstLine;
		if (position != anchor) regex = regex.Unanchored;

		if (cache.TryGetValue(regex, out CachedMatch cached) && cached.From <= position && (cached.Result is null || cached.Result.Index >= position)) return cached.Result;

		Match match = regex.Use().Match(line, position);
		Match? result = match.Success ? match : null;

		if (!regex.AnchorsAtStart) cache[regex] = new CachedMatch(position, result);

		return result;
	}

	public GrammarState Tokenize(string line, GrammarState state, List<ScopedToken> into) {
		_line = Interlocked.Increment(ref _lines);
		_tokens = into;
		_produced = 0;

		GrammarState end = Run(line, state, 0, ReferenceEquals(state, GrammarState.Root), continuing: true);

		return ReferenceEquals(end, GrammarState.Root) ? GrammarState.Resumed : end;
	}

	private void Produce(IReadOnlyList<string> scopes, int end) {
		if (end <= _produced) return;

		if (_tokens.Count > 0 && _tokens[^1] is var last && ReferenceEquals(last.Scopes, scopes)) _tokens[^1] = last with { Length = end - last.Start };
		else _tokens.Add(new ScopedToken(_produced, end - _produced, scopes));

		_produced = end;
	}

	private GrammarState Run(string line, GrammarState state, int position, bool first, bool continuing) {
		Dictionary<TieredRegex, CachedMatch> cache = _cachePool.Count > 0 ? _cachePool.Pop() : new(ReferenceEqualityComparer.Instance);
		int anchor = -1;

		if (continuing) {
			anchor = state.OpenedAtLineEnd ? 0 : -1;
			state = ContinueWhile(line, state, state, ref position, ref anchor, ref first, cache);
		}

		for (int steps = 0; steps < MaxStepsPerLine; steps++) {
			Match? endMatch = state.EndPattern is { } pattern && TieredRegex.For(pattern) is { } endRegex ? Search(endRegex, line, position, anchor, first, cache) : null;
			(GrammarRule? rule, Match? match, bool priority) = Best(line, position, anchor, first, state, endMatch, cache);

			if (match is null) break;

			int start = match.Index;
			int end = start + match.Length;
			bool advanced = end > position;

			Produce(state.Scopes, start);

			if (rule is null) {
				if (state.Rule is { } closing) Captures(line, state, state.OuterScopes, first, match, closing.EndCaptures, closing.EndCaptureRules);

				Produce(state.OuterScopes, end);

				GrammarState popped = state;
				state = state.Pop();
				anchor = popped.EnterAnchor(_line);

				if (!advanced && popped.EnterPosition(_line) == position) {
					state = popped;
					break;
				}
			}
			else {
				IReadOnlyList<string> outer = With(state.Scopes, rule.Name, match);

				if (rule.Match is not null) {
					Captures(line, state, outer, first, match, rule.Captures, rule.CaptureRules);
					Produce(outer, end);

					if (!advanced) {
						state = state.Parent ?? state;
						break;
					}
				}
				else {
					GrammarState before = state;

					Captures(line, state, outer, first, match, rule.BeginCaptures, rule.BeginCaptureRules);
					Produce(outer, end);

					bool whileRule = rule.While is not null;
					state = state.Push(rule, outer, With(outer, rule.ContentName, match), whileRule ? null : Substitute(rule.End, match), whileRule ? Substitute(rule.While, match) : null, end == line.Length).EnteredAt(_line, position, anchor);
					anchor = end;

					if (!advanced && IsRepeated(before, rule, position)) {
						state = before;
						break;
					}
				}
			}

			if (!advanced) continue;

			position = end;
			first = false;
		}

		Produce(state.Scopes, line.Length);

		cache.Clear();
		_cachePool.Push(cache);
		return state;
	}

	private bool IsRepeated(GrammarState? state, GrammarRule rule, int position) {
		for (; state is not null && state.EnterPosition(_line) == position; state = state.Parent)
			if (ReferenceEquals(state.Rule, rule)) return true;

		return false;
	}

	private GrammarState ContinueWhile(string line, GrammarState state, GrammarState top, ref int position, ref int anchor, ref bool first, Dictionary<TieredRegex, CachedMatch> cache) {
		if (state.Parent is not { } parent) return top;

		GrammarState continued = ContinueWhile(line, parent, top, ref position, ref anchor, ref first, cache);

		if (!ReferenceEquals(continued, top) || state.WhilePattern is not { } pattern) return continued;

		if (TieredRegex.For(pattern) is not { } regex || Search(regex, line, position, anchor, first, cache) is not { } match) return parent;

		int end = match.Index + match.Length;

		Produce(state.Scopes, match.Index);
		Captures(line, state, state.Scopes, first, match, state.Rule!.WhileCaptures, state.Rule.WhileCaptureRules);
		Produce(state.Scopes, end);
		anchor = end;

		if (end > position) {
			position = end;
			first = false;
		}

		return top;
	}

	private (GrammarRule?, Match?, bool) Best(string line, int position, int anchor, bool first, GrammarState state, Match? endMatch, Dictionary<TieredRegex, CachedMatch> cache) {
		(List<GrammarRule> candidates, int preferred) = Candidates(state.Rule?.Patterns ?? Grammar.Patterns, state.Scopes);
		GrammarRule? bestRule = null;
		Match? best = null;
		bool endLast = state.Rule is { EndPatternLast: true };
		bool priority = false;

		for (int i = 0; i < candidates.Count; i++) {
			if (i == preferred && !endLast && endMatch is not null && (best is null || endMatch.Index < best.Index)) {
				bestRule = null;
				best = endMatch;
				priority = false;
			}

			if (best is not null && best.Index == position) return (bestRule, best, priority);

			GrammarRule candidate = candidates[i];
			TieredRegex? regex = candidate.MatchRegex ?? candidate.BeginRegex;

			if (regex is null || Search(regex, line, position, anchor, first, cache) is not { } match || (best is not null && match.Index >= best.Index)) continue;

			bestRule = candidate;
			best = match;
			priority = i < preferred;
		}

		if (endMatch is not null && (best is null || endMatch.Index < best.Index || (preferred >= candidates.Count && !endLast && !priority && endMatch.Index == best.Index))) return (null, endMatch, false);

		return (bestRule, best, priority);
	}

	private IReadOnlyList<string>? _maskScopes;
	private long _mask;
	private readonly Dictionary<(IReadOnlyList<GrammarRule>, long), (List<GrammarRule>, int)> _injected = [];

	private (List<GrammarRule> Rules, int Preferred) Candidates(IReadOnlyList<GrammarRule> rules, IReadOnlyList<string> scopes) {
		IReadOnlyList<(ScopeSelector Selector, GrammarRule Rule)> injections = Grammar.Injections;

		if (injections.Count == 0) return (Flatten(rules), 0);

		if (!ReferenceEquals(_maskScopes, scopes)) {
			long mask = 0;

			for (int i = 0; i < injections.Count && i < 32; i++) {
				if (injections[i].Selector.Matches(Grammar.ScopeName, scopes, out int priority)) mask |= (priority < 0 ? 1L : 1L << 32) << i;
			}

			_maskScopes = scopes;
			_mask = mask;
		}

		if (_mask == 0) return (Flatten(rules), 0);

		if (_injected.TryGetValue((rules, _mask), out (List<GrammarRule>, int) cached)) return cached;

		List<GrammarRule> combined = [];

		for (int i = 0; i < injections.Count && i < 32; i++) {
			if ((_mask & (1L << i)) != 0) combined.AddRange(Flatten(injections[i].Rule.Patterns));
		}

		int preferred = combined.Count;
		combined.AddRange(Flatten(rules));

		for (int i = 0; i < injections.Count && i < 32; i++) {
			if ((_mask & (1L << (32 + i))) != 0) combined.AddRange(Flatten(injections[i].Rule.Patterns));
		}

		_injected[(rules, _mask)] = (combined, preferred);
		return (combined, preferred);
	}

	private List<GrammarRule> Flatten(IReadOnlyList<GrammarRule> rules) {
		if (_flattened.TryGetValue(rules, out List<GrammarRule>? cached)) return cached;

		List<GrammarRule> flat = [];
		Expand(rules, flat, [with(ReferenceEqualityComparer.Instance)]);
		_flattened[rules] = flat;
		return flat;
	}

	private readonly Dictionary<IReadOnlyList<GrammarRule>, List<GrammarRule>> _flattened =
		[with(ReferenceEqualityComparer.Instance)];

	private void Expand(IReadOnlyList<GrammarRule> rules, List<GrammarRule> into,
		HashSet<GrammarRule> visited) {
		foreach (GrammarRule rule in rules) {
			if (!visited.Add(rule)) continue;

			if (rule.Include is { Length: > 0 }) {
				Expand(Grammar.Resolve(rule), into, visited);
				continue;
			}

			if (rule.Match is null && rule.Begin is null && rule.Patterns.Count > 0) {
				Expand(rule.Patterns, into, visited);
				continue;
			}

			into.Add(rule);
		}
	}

	private static IReadOnlyList<string> With(IReadOnlyList<string> scopes, string? name,
		Match? match = null) {
		if (name is not { Length: > 0 }) return scopes;

		if (match is not null && name.Contains('$')) {
			name = Substitution.Replace(name, found => {
				int group = int.Parse(found.Groups[1].ValueSpan);

				if (group >= match.Groups.Count) return found.Value;

				string value = match.Groups[group].Value.TrimStart('.');

				return found.Groups[2].ValueSpan switch {
					"downcase" => value.ToLowerInvariant(),
					"upcase" => value.ToUpperInvariant(),
					_ => value,
				};
			});
		}

		int parts = name.AsSpan().Count(' ') + 1;

		if (parts == 1) {
			string[] single = new string[scopes.Count + 1];

			for (int i = 0; i < scopes.Count; i++) single[i] = scopes[i];

			single[^1] = name;
			return single;
		}

		string[] split = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		string[] extended = new string[scopes.Count + split.Length];

		for (int i = 0; i < scopes.Count; i++) extended[i] = scopes[i];

		split.CopyTo(extended, scopes.Count);
		return extended;
	}

	private static readonly Regex Substitution = MyRegex();

	private void Captures(string line, GrammarState state, IReadOnlyList<string> scopes, bool first, Match match, Dictionary<int, string>? captures, Dictionary<int, GrammarRule>? captureRules) {
		if (captures is null && captureRules is null) return;

		int limit = match.Index + match.Length;
		int depth = _open.Count;

		for (int group = 0; group < match.Groups.Count; group++) {
			string? name = captures?.GetValueOrDefault(group);
			GrammarRule? nested = captureRules?.GetValueOrDefault(group);

			if (name is null && nested is null || match.Groups[group] is not { Success: true, Length: > 0 } captured) continue;
			if (captured.Index > limit) break;

			CloseCaptures(depth, captured.Index);
			Produce(_open.Count > depth ? _open.Peek().Scopes : scopes, captured.Index);

			if (nested is not null) {
				IReadOnlyList<string> outer = With(scopes, name, match);
				int end = captured.Index + captured.Length;

				Run(end == line.Length ? line : line[..end], state.Push(nested, outer, With(outer, nested.ContentName, match), null, null, false).EnteredAt(_line, captured.Index, -1), captured.Index, first && captured.Index == 0, continuing: false);
				continue;
			}

			_open.Push((With(_open.Count > depth ? _open.Peek().Scopes : scopes, name, match), captured.Index + captured.Length));
		}

		CloseCaptures(depth, int.MaxValue);
	}

	private readonly Stack<(IReadOnlyList<string> Scopes, int End)> _open = [];

	private void CloseCaptures(int depth, int position) {
		while (_open.Count > depth && _open.Peek().End <= position) {
			(IReadOnlyList<string> scopes, int end) = _open.Pop();
			Produce(scopes, end);
		}
	}

	private static string? Substitute(string? pattern, Match begin) {
		if (pattern is null || !pattern.Contains('\\')) return pattern;

		System.Text.StringBuilder builder = new(pattern.Length);

		for (int i = 0; i < pattern.Length; i++) {
			if (pattern[i] == '\\' && i + 1 < pattern.Length && char.IsDigit(pattern[i + 1])) {
				int group = pattern[i + 1] - '0';

				builder.Append(group < begin.Groups.Count && begin.Groups[group].Success
					? Regex.Escape(begin.Groups[group].Value)
					: string.Empty);

				i++;
				continue;
			}

			builder.Append(pattern[i]);
		}

		return builder.ToString();
	}

	[GeneratedRegex(@"\$(?:\{(?=\d+:/(?:down|up)case\}))?(\d+)(?::/(downcase|upcase)\})?", RegexOptions.CultureInvariant)]
	private static partial Regex MyRegex();
}
