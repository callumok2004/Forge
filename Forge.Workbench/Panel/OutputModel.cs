using System.Text;
using System.Text.RegularExpressions;

using Forge.Common.Commands;
using Forge.Common.Render;
using Forge.Theming;
using Forge.Syntax.TextMate;

namespace Forge.Workbench;

public sealed class OutputLine(string text, OutputLevel? level)
{
	public string Text { get; } = text;

	public OutputLevel? Level { get; } = level;

	public bool Hidden { get; set; }

	public int FirstRow { get; set; }

	public int[] Breaks { get; set; } = [];

	public (int Start, int Length)[] Matches { get; set; } = [];

	public (int Start, int Length, Color Color)[]? Colors { get; set; }

	public OutputLink[]? Links { get; set; }

	public int Rows => Hidden ? 0 : Breaks.Length + 1;

	public (int Start, int End) Row(int index) => (index == 0 ? 0 : Breaks[index - 1], index < Breaks.Length ? Breaks[index] : Text.Length);
}

public readonly record struct OutputLink(int Start, int Length, string Target, int Line, int Column);

public sealed partial class OutputModel
{
	private const int HeaderLength = 24;
	private const int MaximumTokenizedLength = 4000;

	private static readonly Lazy<Grammar?> LogGrammar = new(static () => Grammars.ForId("log"));

	private readonly List<OutputLine> _lines = [];
	private readonly List<string> _incoming = [];

	private IOutputChannel? _channel;
	private long _start;
	private string[] _include = [];
	private string[] _exclude = [];
	private int _columns = int.MaxValue;
	private bool _refilter;

	public IReadOnlyList<OutputLine> Lines => _lines;

	public int RowCount { get; private set; }

	public bool[] Levels { get; } = [true, true, true, true, true];

	public bool IsFiltered => _include.Length > 0 || _exclude.Length > 0 || Array.IndexOf(Levels, false) >= 0;

	public static bool IsWarm => LogGrammar.IsValueCreated;

	public static Task Warm() => Task.Run(static () => _ = LogGrammar.Value);

	public void SetFilter(ReadOnlySpan<char> filter) {
		List<string> include = [];
		List<string> exclude = [];

		foreach (Range range in filter.Split(',')) {
			ReadOnlySpan<char> part = filter[range].Trim();

			if (part.StartsWith('!')) {
				if (part.Length > 1) exclude.Add(new string(part[1..].Trim()));
			}
			else if (!part.IsEmpty) include.Add(new string(part));
		}

		_include = [.. include];
		_exclude = [.. exclude];
		_refilter = true;
	}

	public void SetLevel(OutputLevel level, bool shown) {
		Levels[(int)level] = shown;
		_refilter = true;
	}

	public bool Sync(IOutputChannel channel, int columns, out int removed, out int removedRows) {
		removed = 0;
		removedRows = 0;

		if (!ReferenceEquals(channel, _channel)) {
			_channel = channel;
			_lines.Clear();
			_start = 0;
		}

		int previous = _lines.Count;
		_incoming.Clear();
		long start = channel.Read(_start + previous, _incoming);
		removed = (int)Math.Min(start - _start, previous);

		if (removed > 0) {
			removedRows = removed < previous ? _lines[removed].FirstRow : RowCount;
			_lines.RemoveRange(0, removed);
		}

		_start = start;

		int added = _lines.Count;

		foreach (string text in _incoming) _lines.Add(new OutputLine(text, LevelOf(text)));

		bool rewrap = columns != _columns;
		bool changed = removed > 0 || _incoming.Count > 0 || rewrap || _refilter;

		if (!changed) return false;

		_columns = columns;

		for (int i = rewrap ? 0 : added; i < _lines.Count; i++) _lines[i].Breaks = Wrap(_lines[i].Text, columns);

		if (_refilter) Filter(0);
		else if (added < _lines.Count) Filter(EntryStart(added));

		_refilter = false;

		int row = 0;

		foreach (OutputLine line in _lines) {
			line.FirstRow = row;
			row += line.Rows;
		}

		RowCount = row;
		return true;
	}

	public int LineAtRow(int row) {
		int low = 0;
		int high = _lines.Count - 1;

		while (low < high) {
			int middle = (low + high + 1) / 2;

			if (_lines[middle].FirstRow <= row) low = middle;
			else high = middle - 1;
		}

		while (low > 0 && _lines[low].Hidden) low--;

		return low;
	}

	private static OutputLevel? LevelOf(ReadOnlySpan<char> text) {
		if (text.Length < HeaderLength + 2 || text[4] != '-' || text[7] != '-' || text[10] != ' ' || text[13] != ':' || text[16] != ':' || text[19] != '.' || text[23] != ' ' || text[24] != '[') return null;

		int close = text[(HeaderLength + 1)..].IndexOf(']');

		return close < 0 ? null : text.Slice(HeaderLength + 1, close) switch {
			"trace" => OutputLevel.Trace,
			"debug" => OutputLevel.Debug,
			"info" => OutputLevel.Info,
			"warning" => OutputLevel.Warning,
			"error" => OutputLevel.Error,
			_ => null,
		};
	}

	private int EntryStart(int line) {
		int index = line;

		while (index > 0 && _lines[index].Level is null) index--;

		return _lines[index].Level is null ? line : index;
	}

	private void Filter(int from) {
		for (int start = from; start < _lines.Count;) {
			int end = start + 1;
			OutputLevel? level = _lines[start].Level;

			if (level is not null) while (end < _lines.Count && _lines[end].Level is null) end++;

			bool shown = level is not { } known || Levels[(int)known];
			bool matched = _include.Length == 0;

			for (int i = start; i < end && shown; i++) {
				string text = _lines[i].Text;

				foreach (string pattern in _exclude) shown &= !text.Contains(pattern, StringComparison.OrdinalIgnoreCase);

				_lines[i].Matches = FindMatches(text);
				matched |= _lines[i].Matches.Length > 0;
			}

			for (int i = start; i < end; i++) _lines[i].Hidden = !shown || !matched;

			start = end;
		}
	}

	private (int, int)[] FindMatches(string text) {
		if (_include.Length == 0) return [];

		List<(int, int)> matches = [];

		foreach (string pattern in _include)
			for (int at = text.IndexOf(pattern, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(pattern, at + pattern.Length, StringComparison.OrdinalIgnoreCase)) matches.Add((at, pattern.Length));

		return [.. matches];
	}

	public static int[] Wrap(ReadOnlySpan<char> text, int columns) {
		if (columns <= 0 || text.Length <= columns / 2) return [];

		List<int>? breaks = null;
		int start = 0;
		int column = 0;
		int candidate = 0;

		for (int i = 0; i < text.Length; i++) {
			int width = CellWidth(text[i]);

			if (column + width > columns && i > start) {
				int at = candidate > start ? candidate : i;
				(breaks ??= []).Add(at);
				start = at;
				column = 0;

				for (int j = at; j < i; j++) column += CellWidth(text[j]);
			}

			column += width;

			if (char.IsWhiteSpace(text[i])) candidate = i + 1;
		}

		return breaks is null ? [] : [.. breaks];
	}

	private static int CellWidth(char character) => character switch {
		'\t' => 4,
		< '\u1100' => 1,
		_ => Rune.TryCreate(character, out _) ? 2 : 1,
	};

	public static (int Start, int Length, Color Color)[] ColorsOf(OutputLine line) {
		if (line.Colors is { } known) return known;
		if (line.Text.Length > MaximumTokenizedLength || LogGrammar.Value is not { } grammar) return line.Colors = [];

		List<ScopedToken> tokens = [];
		new GrammarTokenizer(grammar).Tokenize(line.Text, GrammarState.Root, tokens);
		return line.Colors = [.. tokens.Where(static token => token.Scopes.Count > 1).Select(static token => (token.Start, token.Length, Grammars.ColorFor(token.Scopes)))];
	}

	public static OutputLink[] LinksOf(OutputLine line) => line.Links ??= FindLinks(line.Text);

	public static OutputLink[] FindLinks(string text) {
		if (text.Length > MaximumTokenizedLength || !text.Contains(':')) return [];

		List<OutputLink> links = [];

		foreach (Match match in Address().Matches(text)) links.Add(new OutputLink(match.Index, match.Length, match.Value, 0, 0));
		foreach (Match match in LocatedPath().Matches(text)) Add(match);
		foreach (Match match in PlainPath().Matches(text)) Add(match);

		return [.. links];

		void Add(Match match) {
			ReadOnlySpan<char> path = match.Groups["path"].ValueSpan;
			ReadOnlySpan<char> trimmed = path.TrimEnd('.');
			int length = match.Length - (match.Length == path.Length ? path.Length - trimmed.Length : 0);

			foreach (OutputLink link in links)
				if (match.Index < link.Start + link.Length && link.Start < match.Index + length) return;

			int.TryParse(match.Groups["line"].ValueSpan, out int line);
			int.TryParse(match.Groups["column"].ValueSpan, out int column);
			links.Add(new OutputLink(match.Index, length, new string(trimmed), line, column));
		}
	}

	[GeneratedRegex(@"\bhttps?://[^\s<>""'\]\)]+[^\s<>""'\]\).,;:]")]
	private static partial Regex Address();

	[GeneratedRegex(@"\b(?<path>[A-Za-z]:[\\/](?:[^\s():<>'""|*?]| (?=[^\s():<>'""|*?]))+\.[^\s():<>'""|*?]+)(?: on line (?<line>\d+)(?:, column (?<column>\d+))?|:line (?<line>\d+)(?:, column (?<column>\d+))?|\s?\((?<line>\d+)(?:,(?<column>\d+)(?:,\d+)*)?\))")]
	private static partial Regex LocatedPath();

	[GeneratedRegex(@"\b(?<path>[A-Za-z]:[\\/][^\s():<>'""|*?]+)(?::(?<line>\d+))?(?::(?<column>\d+))?")]
	private static partial Regex PlainPath();
}
