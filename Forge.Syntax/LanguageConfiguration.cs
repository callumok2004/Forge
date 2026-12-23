using System.Text.Json;
using System.Text.RegularExpressions;

namespace Forge.Syntax;

public enum IndentAction : byte
{
	None,
	Indent,
	IndentOutdent,
	Outdent,
}

public sealed record AutoClosingPair(string Open, string Close, bool InString, bool InComment, bool InRegex)
{
	public bool AllowedIn(StandardToken token) => token switch {
		StandardToken.String => InString,
		StandardToken.Comment => InComment,
		StandardToken.Regex => InRegex,
		_ => true,
	};
}

public sealed record EnterRule(Regex Before, Regex? After, Regex? PreviousLine, IndentAction Action, string Append, int Remove);

public sealed record IndentRules(Regex? Increase, Regex? Decrease, Regex? IndentNextLine, Regex? Unindented)
{
	public bool ShouldIncrease(string text) => Increase?.IsMatch(text) == true;

	public bool ShouldDecrease(string text) => Decrease?.IsMatch(text) == true;

	public bool ShouldIndentNextLine(string text) => IndentNextLine?.IsMatch(text) == true;

	public bool ShouldIgnore(string text) => Unindented?.IsMatch(text) == true;
}

public sealed class LanguageConfiguration
{
	private const string BeforeQuotes = ";:.,=}])> \n\t";
	private const string BeforeBrackets = "'\"`;:.,=}])> \n\t";

	private static readonly (string, string)[] PlainBrackets = [("(", ")"), ("[", "]"), ("{", "}")];
	private static readonly (string, string)[] PlainSurrounds = [("{", "}"), ("[", "]"), ("(", ")"), ("<", ">"), ("\"", "\""), ("'", "'"), ("`", "`")];

	private static readonly LanguageConfiguration Plain = new() {
		Brackets = PlainBrackets,
		AutoClosingPairs = [.. PlainBrackets.Select(static pair => new AutoClosingPair(pair.Item1, pair.Item2, true, true, true))],
		SurroundingPairs = PlainSurrounds,
	};

	private static readonly Dictionary<string, LanguageConfiguration> Loaded = [with(StringComparer.OrdinalIgnoreCase)];
	private static readonly Lock Sync = new();

	public (string Open, string Close)[] Brackets { get; private init; } = [];

	public AutoClosingPair[] AutoClosingPairs { get; private init; } = [];

	public (string Open, string Close)[] SurroundingPairs { get; private init; } = [];

	public string AutoCloseBeforeQuotes { get; private init; } = BeforeQuotes;

	public string AutoCloseBeforeBrackets { get; private init; } = BeforeBrackets;

	public EnterRule[] EnterRules { get; private init; } = [];

	public IndentRules? IndentRules { get; private init; }

	public string? LineComment { get; private init; }

	public string? BlockCommentStart { get; private init; }

	public string? BlockCommentEnd { get; private init; }

	public static LanguageConfiguration For(LanguageDefinition language) {
		if (language.GrammarId is not { } id || GrammarIndex.ForId(id)?.Configuration is not { } file) return Plain;

		lock (Sync) {
			if (Loaded.TryGetValue(file, out LanguageConfiguration? cached)) return cached;

			LanguageConfiguration configuration = Load(Path.Combine(GrammarIndex.Directory, file)) ?? Plain;
			Loaded[file] = configuration;
			return configuration;
		}
	}

	public string? SurroundingClose(char open) {
		foreach ((string start, string close) in SurroundingPairs)
			if (start.Length == 1 && start[0] == open) return close;

		return null;
	}

	public bool IsClosingBracket(char character, out string open, out string close) {
		foreach ((string start, string end) in Brackets) {
			if (end.Length != 1 || end[0] != character || start.Length != 1) continue;

			(open, close) = (start, end);
			return true;
		}

		open = close = string.Empty;
		return false;
	}

	public static LanguageConfiguration? Load(string path) {
		try {
			using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
			return Read(document.RootElement);
		}
		catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) {
			return null;
		}
	}

	private static LanguageConfiguration Read(in JsonElement root) {
		(string, string)[] brackets = Pairs(root, "brackets");
		AutoClosingPair[]? closing = Closing(root);
		closing ??= [.. brackets.Select(static pair => new AutoClosingPair(pair.Item1, pair.Item2, true, true, true))];
		string? before = Text(root, "autoCloseBefore");
		bool comments = root.TryGetProperty("comments", out JsonElement comment);
		(string? blockStart, string? blockEnd) = comments ? Block(comment) : (null, null);

		return new LanguageConfiguration {
			Brackets = brackets,
			AutoClosingPairs = closing,
			SurroundingPairs = root.TryGetProperty("surroundingPairs", out _) ? Pairs(root, "surroundingPairs") : [.. closing.Select(static pair => (pair.Open, pair.Close))],
			AutoCloseBeforeQuotes = before ?? BeforeQuotes,
			AutoCloseBeforeBrackets = before ?? BeforeBrackets,
			EnterRules = Rules(root),
			IndentRules = Indentation(root),
			LineComment = comments ? LineCommentOf(comment) : null,
			BlockCommentStart = blockStart,
			BlockCommentEnd = blockEnd,
		};
	}

	private static string? LineCommentOf(in JsonElement comments) {
		if (!comments.TryGetProperty("lineComment", out JsonElement value)) return null;

		return value.ValueKind == JsonValueKind.Object ? Text(value, "comment") : value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}

	private static (string?, string?) Block(in JsonElement comments) => comments.TryGetProperty("blockComment", out JsonElement value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2 ? (value[0].GetString(), value[1].GetString()) : (null, null);

	private static string? Text(in JsonElement element, string name) => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

	private static bool ReadPair(in JsonElement item, out string open, out string close) {
		open = close = string.Empty;

		if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() == 2) {
			open = item[0].GetString() ?? string.Empty;
			close = item[1].GetString() ?? string.Empty;
		}
		else if (item.ValueKind == JsonValueKind.Object) {
			open = Text(item, "open") ?? string.Empty;
			close = Text(item, "close") ?? string.Empty;
		}

		return open.Length > 0 && close.Length > 0;
	}

	private static (string, string)[] Pairs(in JsonElement root, string name) {
		if (!root.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array) return [];

		List<(string, string)> pairs = [];

		foreach (JsonElement item in array.EnumerateArray())
			if (ReadPair(item, out string open, out string close)) pairs.Add((open, close));

		return [.. pairs];
	}

	private static AutoClosingPair[]? Closing(in JsonElement root) {
		if (!root.TryGetProperty("autoClosingPairs", out JsonElement array) || array.ValueKind != JsonValueKind.Array) return null;

		List<AutoClosingPair> pairs = [];

		foreach (JsonElement item in array.EnumerateArray()) {
			if (!ReadPair(item, out string open, out string close)) continue;

			bool inString = true;
			bool inComment = true;
			bool inRegex = true;

			if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("notIn", out JsonElement excluded) && excluded.ValueKind == JsonValueKind.Array) {
				foreach (JsonElement kind in excluded.EnumerateArray()) {
					if (kind.ValueEquals("string")) inString = false;
					else if (kind.ValueEquals("comment")) inComment = false;
					else if (kind.ValueEquals("regex")) inRegex = false;
				}
			}

			pairs.Add(new AutoClosingPair(open, close, inString, inComment, inRegex));
		}

		return [.. pairs];
	}

	private static EnterRule[] Rules(in JsonElement root) {
		if (!root.TryGetProperty("onEnterRules", out JsonElement array) || array.ValueKind != JsonValueKind.Array) return [];

		List<EnterRule> rules = [];

		foreach (JsonElement item in array.EnumerateArray()) {
			if (Pattern(item, "beforeText") is not { } before || !item.TryGetProperty("action", out JsonElement action)) continue;

			IndentAction indent = Text(action, "indent") switch {
				"indent" => IndentAction.Indent,
				"indentOutdent" => IndentAction.IndentOutdent,
				"outdent" => IndentAction.Outdent,
				_ => IndentAction.None,
			};

			int remove = action.TryGetProperty("removeText", out JsonElement removed) && removed.TryGetInt32(out int count) ? count : 0;
			rules.Add(new EnterRule(before, Pattern(item, "afterText"), Pattern(item, "previousLineText"), indent, Text(action, "appendText") ?? string.Empty, remove));
		}

		return [.. rules];
	}

	private static IndentRules? Indentation(in JsonElement root) => root.TryGetProperty("indentationRules", out JsonElement rules) && rules.ValueKind == JsonValueKind.Object ? new IndentRules(Pattern(rules, "increaseIndentPattern"), Pattern(rules, "decreaseIndentPattern"), Pattern(rules, "indentNextLinePattern"), Pattern(rules, "unIndentedLinePattern")) : null;

	private static Regex? Pattern(in JsonElement element, string name) {
		if (!element.TryGetProperty(name, out JsonElement value)) return null;

		bool described = value.ValueKind == JsonValueKind.Object;
		string? pattern = described ? Text(value, "pattern") : value.ValueKind == JsonValueKind.String ? value.GetString() : null;

		if (pattern is null) return null;

		RegexOptions options = RegexOptions.CultureInvariant;
		if (described && Text(value, "flags")?.Contains('i') == true) options |= RegexOptions.IgnoreCase;

		try {
			return new Regex(pattern, options);
		}
		catch (ArgumentException) {
			return null;
		}
	}
}
