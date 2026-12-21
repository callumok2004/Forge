using Forge.Text;

namespace Forge.Editor;

public sealed class SelectionHighlight
{
	private const int MaxFileLength = 20 * 1024 * 1024;
	private const int MaxLines = 300_000;

	private readonly FindModel _model = new();

	private string _query = string.Empty;
	private FindOptions _options;
	private string? _revealed;
	private (bool, bool, int) _settings;
	private int _version = -1;
	private TextSpan _selection;

	public static bool Enabled { get; set; } = true;

	public static bool Multiline { get; set; }

	public static int MaxLength { get; set; } = 200;

	public int Generation { get; private set; }

	public bool IsActive => _query.Length > 0;

	public IReadOnlyList<FindMatch> Matches => _model.Matches;

	public void Update(TextSnapshot snapshot, TextSpan selection, FindOptions find, string? revealedQuery) {
		if (snapshot.Version == _version && selection == _selection && find == _options && revealedQuery == _revealed && _settings == (Enabled, Multiline, MaxLength)) return;

		_version = snapshot.Version;
		_selection = selection;
		_options = find;
		_revealed = revealedQuery;
		_settings = (Enabled, Multiline, MaxLength);

		string query = QueryFor(snapshot, selection, find, revealedQuery);

		if (query.Length == 0 && _query.Length == 0) return;

		_query = query;

		if (_model.Update(snapshot, query, find with { Regex = false }, null)) Generation++;
	}

	private static bool IsShadowed(ReadOnlySpan<char> query, FindOptions find, ReadOnlySpan<char> revealed) => query.Length > 0 && !find.Regex && revealed.Equals(query, find.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

	private static string QueryFor(TextSnapshot snapshot, TextSpan selection, FindOptions find, string? revealed) {
		if (!Enabled || selection.Length == 0 || (MaxLength > 0 && selection.Length > MaxLength) || snapshot.Length > MaxFileLength || snapshot.LineCount > MaxLines) return string.Empty;

		if (!Multiline && snapshot.GetLineAt(selection.Start) != snapshot.GetLineAt(selection.End)) return string.Empty;

		string query = snapshot.GetText(selection);
		return query.AsSpan().Trim(" \t").IsEmpty || IsShadowed(query, find, revealed) ? string.Empty : query;
	}
}
