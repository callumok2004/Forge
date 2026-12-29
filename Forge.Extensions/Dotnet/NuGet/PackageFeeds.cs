using System.Xml;

namespace Forge.Extensions.Dotnet.NuGet;

public sealed class PackageFeeds
{
	public const string Default = "https://api.nuget.org/v3/index.json";

	private readonly Dictionary<string, string> _sources = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, List<string>> _patterns = new(StringComparer.OrdinalIgnoreCase);

	public static string UserConfig => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NuGet", "NuGet.Config");

	public static PackageFeeds Load(string? directory, string userConfig) {
		PackageFeeds feeds = new();
		List<string> files = [];

		for (string? current = directory; current is not null; current = Path.GetDirectoryName(current)) files.Add(Path.Combine(current, "nuget.config"));

		files.Add(userConfig);

		bool any = false;

		for (int i = files.Count - 1; i >= 0; i--) any |= feeds.Read(files[i]);

		if (!any) feeds._sources["nuget.org"] = Default;

		return feeds;
	}

	public List<string> For(ReadOnlySpan<char> id) {
		List<string> urls = [];
		int best = -1;

		if (_patterns.Count > 0) {
			foreach (List<string> patterns in _patterns.Values) best = Math.Max(best, Strength(patterns, id));

			if (best < 0) return urls;
		}

		foreach ((string name, string url) in _sources) {
			if (_disabled.Contains(name) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !url.EndsWith("index.json", StringComparison.OrdinalIgnoreCase)) continue;
			if (best >= 0 && (!_patterns.TryGetValue(name, out List<string>? patterns) || Strength(patterns, id) != best)) continue;

			urls.Add(url);
		}

		return urls;
	}

	private static int Strength(List<string> patterns, ReadOnlySpan<char> id) {
		int best = -1;

		foreach (ReadOnlySpan<char> pattern in patterns) {
			if (pattern.EndsWith("*") ? id.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase) : id.Equals(pattern, StringComparison.OrdinalIgnoreCase)) best = Math.Max(best, pattern.EndsWith("*") ? pattern.Length - 1 : int.MaxValue);
		}

		return best;
	}

	private bool Read(string path) {
		if (!File.Exists(path)) return false;

		XmlDocument document = new();

		try {
			using XmlReader reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreComments = true });
			document.Load(reader);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException) {
			return false;
		}

		foreach (XmlElement section in document.DocumentElement!.ChildNodes.OfType<XmlElement>()) {
			foreach (XmlElement item in section.ChildNodes.OfType<XmlElement>()) {
				switch (section.Name) {
					case "packageSources" when item.Name == "clear": _sources.Clear(); break;
					case "packageSources" when item.Name == "remove": _sources.Remove(item.GetAttribute("key")); break;
					case "packageSources": _sources[item.GetAttribute("key")] = item.GetAttribute("value").Trim(); break;
					case "disabledPackageSources" when item.Name == "clear": _disabled.Clear(); break;
					case "disabledPackageSources" when item.GetAttribute("value").Equals("true", StringComparison.OrdinalIgnoreCase): _disabled.Add(item.GetAttribute("key")); break;
					case "packageSourceMapping" when item.Name == "clear": _patterns.Clear(); break;
					case "packageSourceMapping": _patterns[item.GetAttribute("key")] = [.. item.ChildNodes.OfType<XmlElement>().Select(static pattern => pattern.GetAttribute("pattern"))]; break;
				}
			}
		}

		return true;
	}
}
