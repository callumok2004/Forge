using System.Text.Json;
using System.Text.Json.Serialization;

namespace Forge.Core;

public sealed class GlobalMemory
{
	private const int MaxRecentFolders = 50;

	[JsonIgnore]
	private string _path = string.Empty;

	[JsonIgnore]
	private string? _folder;

	[JsonIgnore]
	private bool _accountChanged;

	public List<string> RecentCommands { get; set; } = [];

	public List<string> RecentFolders { get; set; } = [];

	public List<string> RecentFiles { get; set; } = [];

	public float PeekRatio { get; set; } = 0.7f;

	public int PeekHeightInLines { get; set; } = 18;

	public string? GitHubAccount { get; set; }

	public List<string> DisabledExtensions { get; set; } = [];

	public List<SavedSearch> SavedSearches { get; set; } = [];

	[JsonIgnore]
	private bool _searchesChanged;

	public void SetSavedSearches(IReadOnlyList<SavedSearch> searches) {
		SavedSearches = [.. searches];
		_searchesChanged = true;
		Save();
		_searchesChanged = false;
	}

	public static GlobalMemory Load(string path) {
		try {
			if (File.Exists(path) && JsonSerializer.Deserialize(File.ReadAllText(path), GlobalMemoryContext.Default.GlobalMemory) is { } loaded) {
				loaded._path = path;
				return loaded;
			}
		}
		catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException) {
		}

		return new GlobalMemory { _path = path };
	}

	public string? LastFolder() => RecentFolders.Find(static folder => !IsInstallDirectory(folder) && Directory.Exists(folder));

	private static bool IsInstallDirectory(ReadOnlySpan<char> folder) => Path.TrimEndingDirectorySeparator(folder).Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory.AsSpan()), StringComparison.OrdinalIgnoreCase);

	private static void Merge(List<string> list, List<string> saved, int limit) {
		foreach (string item in saved) {
			if (list.Count >= limit) return;
			if (!list.Contains(item, StringComparer.OrdinalIgnoreCase)) list.Add(item);
		}
	}

	public static void Touch(List<string> list, string value, int limit) {
		int existing = list.FindIndex(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase));

		if (existing >= 0) list.RemoveAt(existing);

		list.Insert(0, value);

		if (list.Count > limit) list.RemoveRange(limit, list.Count - limit);
	}

	public void TouchFolder(string folder) {
		_folder = folder;
		Touch(RecentFolders, folder, MaxRecentFolders);
	}

	public void SetGitHubAccount(string? account) {
		GitHubAccount = account;
		_accountChanged = true;
		Save();
	}

	public void TouchFile(string file) => Touch(RecentFiles, file, MaxRecentFolders);

	public void Save() {
		if (_path.Length == 0) return;

		GlobalMemory saved = Load(_path);
		Merge(saved.RecentFolders, RecentFolders, MaxRecentFolders);
		RecentFolders = saved.RecentFolders;

		if (_folder is not null) Touch(RecentFolders, _folder, MaxRecentFolders);

		RecentFolders.RemoveAll(static folder => IsInstallDirectory(folder));
		if (!_searchesChanged) SavedSearches = saved.SavedSearches;
		if (!_accountChanged) GitHubAccount = saved.GitHubAccount;

		Merge(RecentFiles, saved.RecentFiles, MaxRecentFolders);

		try {
			string temporary = _path + ".tmp";
			File.WriteAllText(temporary, JsonSerializer.Serialize(this, GlobalMemoryContext.Default.GlobalMemory));
			File.Move(temporary, _path, overwrite: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException) {
		}
	}
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GlobalMemory))]
internal partial class GlobalMemoryContext : JsonSerializerContext
{
}
