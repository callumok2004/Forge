namespace Forge.Core;

public sealed class SearchMemory
{
	public string Query { get; set; } = string.Empty;

	public string Replace { get; set; } = string.Empty;

	public string Include { get; set; } = string.Empty;

	public string Exclude { get; set; } = string.Empty;

	public bool MatchCase { get; set; }

	public bool WholeWord { get; set; }

	public bool Regex { get; set; }

	public bool PreserveCase { get; set; }

	public bool OpenEditors { get; set; }

	public bool UseExclude { get; set; } = true;

	public bool ReplaceVisible { get; set; }

	public bool DetailsVisible { get; set; }

	public bool TreeView { get; set; } = true;

	public float ScrollRows { get; set; }

	public List<string> Collapsed { get; set; } = [];

	public List<string> QueryHistory { get; set; } = [];

	public List<string> ReplaceHistory { get; set; } = [];

	public List<string> IncludeHistory { get; set; } = [];

	public List<string> ExcludeHistory { get; set; } = [];
}

public sealed class FindMemory
{
	public bool MatchCase { get; set; }

	public bool WholeWord { get; set; }

	public bool Regex { get; set; }

	public bool PreserveCase { get; set; }

	public List<string> QueryHistory { get; set; } = [];

	public List<string> ReplaceHistory { get; set; } = [];
}

public sealed record SavedSearch(string Name, string Pattern, bool MatchCase, bool WholeWord, bool Regex, string Include = "", string Exclude = "")
{
	public bool Matches(SavedSearch other) => Pattern == other.Pattern && MatchCase == other.MatchCase && WholeWord == other.WholeWord && Regex == other.Regex && Include == other.Include && Exclude == other.Exclude;
}
