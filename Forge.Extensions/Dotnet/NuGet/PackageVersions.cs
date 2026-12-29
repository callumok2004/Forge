using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Forge.Extensions.Dotnet.NuGet;

public sealed class PackageVersions(string cachePath, HttpMessageHandler? handler = null)
{
	private const int MaximumPages = 4;

	private static readonly TimeSpan Fresh = TimeSpan.FromHours(24);
	private static readonly TimeSpan Kept = TimeSpan.FromDays(30);
	private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

	private readonly record struct Key(string Feed, string Id);

	private sealed record Entry(DateTimeOffset Checked, string[] Values);

	private readonly ConcurrentDictionary<Key, Entry> _entries = new();
	private readonly ConcurrentDictionary<Key, DateTimeOffset> _failures = new();
	private readonly ConcurrentDictionary<Key, Lazy<Task<bool>>> _running = new();
	private readonly SemaphoreSlim _slots = new(6);
	private readonly Lock _file = new();
	private bool _loaded;

	private HttpClient Http => field ??= new HttpClient(handler ?? new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30) }) { Timeout = TimeSpan.FromSeconds(20) };

	public IReadOnlyList<string>? Known(string feed, string id) => _entries.TryGetValue(KeyOf(feed, id), out Entry? entry) ? entry.Values : null;

	public void Load() {
		lock (_file) {
			if (_loaded) return;

			_loaded = true;
			Merge();
		}
	}

	public async Task<bool> UpdateAsync(string feed, string id) {
		Key key = KeyOf(feed, id);

		if (IsFresh(key) || (_failures.TryGetValue(key, out DateTimeOffset failed) && DateTimeOffset.UtcNow - failed < RetryAfterFailure)) return false;

		try {
			return await _running.GetOrAdd(key, static (key, self) => new Lazy<Task<bool>>(() => self.FetchAsync(key)), this).Value.ConfigureAwait(false);
		}
		finally {
			_running.TryRemove(key, out _);
		}
	}

	public void Save() {
		lock (_file) {
			Merge();

			StringBuilder text = new();
			DateTimeOffset oldest = DateTimeOffset.UtcNow - Kept;

			foreach ((Key key, Entry entry) in _entries) {
				if (entry.Checked >= oldest) text.Append(key.Feed).Append('\t').Append(key.Id).Append('\t').Append(entry.Checked.ToUnixTimeSeconds()).Append('\t').AppendJoin(' ', entry.Values).Append('\n');
			}

			string temporary = $"{cachePath}.{Environment.ProcessId}.tmp";

			try {
				File.WriteAllText(temporary, text.ToString());
				File.Move(temporary, cachePath, overwrite: true);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			}
		}
	}

	private static Key KeyOf(string feed, string id) => new(feed, id.ToLowerInvariant());

	private bool IsFresh(Key key) => _entries.TryGetValue(key, out Entry? entry) && DateTimeOffset.UtcNow - entry.Checked < Fresh;

	private void Merge() {
		string text;

		try {
			if (!File.Exists(cachePath)) return;

			text = File.ReadAllText(cachePath);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return;
		}

		foreach (string line in text.Split('\n')) {
			string[] parts = line.Split('\t');

			if (parts.Length != 4 || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) || seconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) continue;

			Entry entry = new(DateTimeOffset.FromUnixTimeSeconds(seconds), parts[3].Split(' ', StringSplitOptions.RemoveEmptyEntries));
			_entries.AddOrUpdate(new Key(parts[0], parts[1]), entry, (_, current) => current.Checked >= entry.Checked ? current : entry);
		}
	}

	private async Task<bool> FetchAsync(Key key) {
		if (IsFresh(key)) return false;

		try {
			string[] values = key.Id.Length == 0 ? await FetchBaseAsync(key.Feed).ConfigureAwait(false) : await FetchVersionsAsync(key).ConfigureAwait(false);

			_entries[key] = new Entry(DateTimeOffset.UtcNow, values);
			_failures.TryRemove(key, out _);
			return true;
		}
		catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or UriFormatException) {
			_failures[key] = DateTimeOffset.UtcNow;
			return false;
		}
	}

	private async Task<string[]> FetchBaseAsync(string feed) {
		using JsonDocument index = await GetAsync(feed).ConfigureAwait(false) ?? throw new HttpRequestException("No service index.");
		string? found = null;

		foreach (JsonElement resource in index.RootElement.GetProperty("resources").EnumerateArray()) {
			string type = resource.GetProperty("@type").ToString();

			if (!type.StartsWith("RegistrationsBaseUrl", StringComparison.Ordinal)) continue;

			if (found is null || type.EndsWith("/3.6.0", StringComparison.Ordinal)) found = resource.GetProperty("@id").GetString();
		}

		return found is null ? [] : [found.TrimEnd('/')];
	}

	private async Task<string[]> FetchVersionsAsync(Key key) {
		await UpdateAsync(key.Feed, string.Empty).ConfigureAwait(false);

		if (Known(key.Feed, string.Empty) is not [string root]) throw new HttpRequestException("No package metadata.");

		using JsonDocument? index = await GetAsync($"{root}/{Uri.EscapeDataString(key.Id)}/index.json").ConfigureAwait(false);

		if (index is null) return [];

		List<string> versions = [];
		JsonElement pages = index.RootElement.GetProperty("items");

		for (int i = pages.GetArrayLength() - 1, read = 0; i >= 0 && read < MaximumPages; i--, read++) {
			bool stable;

			if (pages[i].TryGetProperty("items", out JsonElement inline)) stable = Collect(inline, versions);
			else {
				using JsonDocument? page = await GetAsync(pages[i].GetProperty("@id").GetString()!).ConfigureAwait(false);
				stable = page is not null && Collect(page.RootElement.GetProperty("items"), versions);
			}

			if (stable) break;
		}

		return [.. versions];
	}

	private static bool Collect(JsonElement leaves, List<string> versions) {
		bool stable = false;

		foreach (JsonElement leaf in leaves.EnumerateArray()) {
			JsonElement package = leaf.GetProperty("catalogEntry");

			if (package.TryGetProperty("listed", out JsonElement listed) && listed.ValueKind == JsonValueKind.False) continue;

			if (package.GetProperty("version").GetString() is not { } text || !NuGetVersion.TryParse(text, out NuGetVersion version)) continue;

			versions.Add(text.Split('+')[0]);
			stable |= !version.IsPrerelease;
		}

		return stable;
	}

	private async Task<JsonDocument?> GetAsync(string url) {
		if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new HttpRequestException("Only https feeds are read.");

		await _slots.WaitAsync().ConfigureAwait(false);

		try {
			using HttpResponseMessage response = await Http.GetAsync(url).ConfigureAwait(false);

			if (response.StatusCode == HttpStatusCode.NotFound) return null;

			response.EnsureSuccessStatusCode();
			return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
		}
		finally {
			_slots.Release();
		}
	}
}
