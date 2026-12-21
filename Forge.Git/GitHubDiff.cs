using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;

using Forge.Common.Git;

namespace Forge.Git;

public enum GitHubDiffKind
{
	Commit,
	Pull,
	Compare,
}

public readonly record struct GitHubReference(string Owner, string Repository, GitHubDiffKind Kind, string Value)
{
	public static bool TryParse(ReadOnlySpan<char> input, out GitHubReference reference) {
		reference = default;

		if (!Uri.TryCreate(new string(input.Trim()), UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("https" or "http") || uri.Host is not ("github.com" or "www.github.com")) return false;

		string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

		if (segments.Length < 4) return false;

		GitHubDiffKind? kind = segments[2] switch {
			"commit" or "commits" => GitHubDiffKind.Commit,
			"pull" => GitHubDiffKind.Pull,
			"compare" => GitHubDiffKind.Compare,
			_ => null,
		};

		if (kind is not { } known) return false;

		string value = known == GitHubDiffKind.Compare ? Uri.UnescapeDataString(string.Join('/', segments[3..])) : segments[3];

		if (known == GitHubDiffKind.Pull && !value.All(char.IsAsciiDigit)) return false;

		reference = new GitHubReference(segments[0], segments[1], known, value);
		return true;
	}
}

public sealed class GitHubDiff
{
	private const string EmptyTree = "4b825dc642cb6eb9a060e54bf8d69288fbee4904";

	private readonly GitHubClient _client;
	private readonly GitHubReference _reference;
	private readonly ConcurrentDictionary<(string Reference, string Path), Lazy<Task<string?>>> _contents = new();

	private GitHubDiff(GitHubClient client, GitHubReference reference, string title, string from, string to) {
		_client = client;
		_reference = reference;
		Title = $"{reference.Owner}/{reference.Repository}: {title}";
		From = from;
		To = to;
	}

	public string Title { get; }

	public string From { get; }

	public string To { get; }

	public string Root => Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\", "github.com", _reference.Owner, _reference.Repository);

	public string Patch { get; private set; } = string.Empty;

	public IReadOnlyList<GitCommitChange> Changes { get; private set; } = [];

	public Action<string>? Failed { get; set; }

	public string AddressOf(string path) => $"https://github.com/{_reference.Owner}/{_reference.Repository}/blob/{To}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}";

	public string? Read(string reference, string path) {
		try {
			return _contents.GetOrAdd((reference, path), key => new Lazy<Task<string?>>(() => _client.ContentAsync(_reference.Owner, _reference.Repository, key.Reference, key.Path))).Value.GetAwaiter().GetResult();
		}
		catch (Exception exception) when (exception is GitHubException or HttpRequestException or OperationCanceledException or IOException) {
			_contents.TryRemove((reference, path), out _);
			Failed?.Invoke($"Could not load {path}: {exception.Message}");
			return null;
		}
	}

	public static async Task<GitHubDiff> LoadAsync(GitHubClient client, GitHubReference reference, CancellationToken cancellation = default) {
		string repository = $"/repos/{reference.Owner}/{reference.Repository}";
		string diffPath;
		GitHubDiff diff;
		JsonDocument document;

		switch (reference.Kind) {
			case GitHubDiffKind.Commit: {
				diffPath = $"{repository}/commits/{Uri.EscapeDataString(reference.Value)}";
				document = await client.JsonAsync(diffPath, cancellation).ConfigureAwait(false);
				JsonElement root = document.RootElement;
				string sha = Text(root, "sha");
				string message = Text(root.GetProperty("commit"), "message");
				JsonElement parents = root.GetProperty("parents");
				diff = new GitHubDiff(client, reference, $"{message.Split('\n')[0]} ({sha[..7]})", parents.GetArrayLength() > 0 ? Text(parents[0], "sha") : EmptyTree, sha);
				break;
			}

			case GitHubDiffKind.Pull: {
				using JsonDocument pull = await client.JsonAsync($"{repository}/pulls/{reference.Value}", cancellation).ConfigureAwait(false);
				string target = Text(pull.RootElement.GetProperty("base"), "sha");
				string head = Text(pull.RootElement.GetProperty("head"), "sha");
				diffPath = $"{repository}/compare/{target}...{head}";
				document = await client.JsonAsync(diffPath, cancellation).ConfigureAwait(false);
				diff = new GitHubDiff(client, reference, $"{Text(pull.RootElement, "title")} (#{reference.Value})", MergeBase(document.RootElement), head);
				break;
			}

			default: {
				string range = reference.Value;

				if (!range.Contains("..", StringComparison.Ordinal)) {
					using JsonDocument information = await client.JsonAsync(repository, cancellation).ConfigureAwait(false);
					range = $"{Text(information.RootElement, "default_branch")}...{range}";
				}

				int dots = range.IndexOf("..", StringComparison.Ordinal);
				string name = range[(dots + 2)..].TrimStart('.');
				range = $"{range[..dots]}...{name}";
				diffPath = $"{repository}/compare/{string.Join('/', range.Split('/').Select(Uri.EscapeDataString))}";
				document = await client.JsonAsync(diffPath, cancellation).ConfigureAwait(false);
				JsonElement commits = document.RootElement.GetProperty("commits");
				int count = commits.GetArrayLength();
				bool complete = count > 0 && document.RootElement.GetProperty("total_commits").GetInt32() == count;
				diff = new GitHubDiff(client, reference, range, MergeBase(document.RootElement), complete ? Text(commits[count - 1], "sha") : name[(name.IndexOf(':') + 1)..]);
				break;
			}
		}

		using (document) {
			List<GitCommitChange> listed = diff.Listed(document.RootElement, out string fallback);

			try {
				diff.Patch = await client.DiffAsync(diffPath, cancellation).ConfigureAwait(false);
			}
			catch (GitHubException) {
				diff.Patch = fallback;
			}

			List<GitCommitChange> parsed = ParsePatch(diff.Patch, diff.Root);
			diff.Changes = parsed.Count >= listed.Count ? parsed : listed;
		}

		return diff;
	}

	private static string MergeBase(JsonElement comparison) => Text(comparison.TryGetProperty("merge_base_commit", out JsonElement merge) ? merge : comparison.GetProperty("base_commit"), "sha");

	private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString() ?? string.Empty;

	private static string Full(string root, string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));

	private List<GitCommitChange> Listed(JsonElement root, out string patch) {
		List<GitCommitChange> changes = [];
		StringBuilder builder = new();
		patch = string.Empty;

		if (!root.TryGetProperty("files", out JsonElement files)) return changes;

		foreach (JsonElement file in files.EnumerateArray()) {
			string name = Text(file, "filename");
			string? previous = file.TryGetProperty("previous_filename", out JsonElement renamed) ? renamed.GetString() : null;

			GitFileStatus status = Text(file, "status") switch {
				"added" => GitFileStatus.Added,
				"removed" => GitFileStatus.Deleted,
				"renamed" => GitFileStatus.Renamed,
				_ => GitFileStatus.Modified,
			};

			changes.Add(new GitCommitChange(Full(Root, name), previous is null ? null : Full(Root, previous), status, file.GetProperty("additions").GetInt32(), file.GetProperty("deletions").GetInt32()));

			if (!file.TryGetProperty("patch", out JsonElement hunks)) continue;

			builder.Append("diff --git a/").Append(previous ?? name).Append(" b/").Append(name).Append('\n');
			builder.Append(status == GitFileStatus.Added ? "--- /dev/null" : $"--- a/{previous ?? name}").Append('\n');
			builder.Append(status == GitFileStatus.Deleted ? "+++ /dev/null" : $"+++ b/{name}").Append('\n');
			builder.Append(hunks.GetString()).Append('\n');
		}

		patch = builder.ToString();
		return changes;
	}

	public static List<GitCommitChange> ParsePatch(ReadOnlySpan<char> patch, string root) {
		List<GitCommitChange> changes = [];
		(string Previous, string Name)? current = null;
		GitFileStatus status = GitFileStatus.Modified;
		int insertions = 0;
		int deletions = 0;
		bool hunk = false;

		void Flush() {
			if (current is not { } file) return;

			bool renamed = status == GitFileStatus.Modified && file.Previous != file.Name;
			changes.Add(new GitCommitChange(Full(root, file.Name), renamed ? Full(root, file.Previous) : null, renamed ? GitFileStatus.Renamed : status, insertions, deletions));
		}

		foreach (Range range in patch.Split('\n')) {
			ReadOnlySpan<char> line = patch[range];

			if (line.StartsWith("diff --git ")) {
				Flush();
				current = SplitHeader(line["diff --git ".Length..].TrimEnd('\r'));
				status = GitFileStatus.Modified;
				insertions = deletions = 0;
				hunk = false;
			}
			else if (line.StartsWith("@@")) hunk = true;
			else if (hunk) {
				if (line.StartsWith('+')) insertions++;
				else if (line.StartsWith('-')) deletions++;
			}
			else if (line.StartsWith("new file mode") || line.StartsWith("--- /dev/null")) status = GitFileStatus.Added;
			else if (line.StartsWith("deleted file mode") || line.StartsWith("+++ /dev/null")) status = GitFileStatus.Deleted;
			else if (line.StartsWith("rename from ") && current is { } from) current = (Unquote(line["rename from ".Length..].TrimEnd('\r')), from.Name);
			else if (line.StartsWith("rename to ") && current is { } to) current = (to.Previous, Unquote(line["rename to ".Length..].TrimEnd('\r')));
		}

		Flush();
		return changes;
	}

	private static (string, string)? SplitHeader(ReadOnlySpan<char> header) {
		if (header.StartsWith('"')) {
			int end = 1;

			while (end < header.Length && header[end] != '"') end += header[end] == '\\' ? 2 : 1;

			if (end >= header.Length - 1) return null;

			return (Strip(header[..(end + 1)]), Strip(header[(end + 1)..].Trim()));
		}

		if (header.EndsWith('"') && header.IndexOf(" \"") is var quote and > 0) return (Strip(header[..quote]), Strip(header[(quote + 1)..]));

		int half = header.Length / 2;

		if (header.Length % 2 == 1 && header[half] == ' ' && header[..half].StartsWith("a/") && header[..half][2..].SequenceEqual(header[(half + 1)..][2..])) return (Strip(header[..half]), Strip(header[(half + 1)..]));

		int split = header.IndexOf(" b/");
		return split < 0 ? null : (Strip(header[..split]), Strip(header[(split + 1)..]));
	}

	private static string Strip(ReadOnlySpan<char> path) => Unquote(path) is { Length: > 2 } name ? name[2..] : string.Empty;

	public static string Unquote(ReadOnlySpan<char> path) {
		if (path.Length < 2 || path[0] != '"' || path[^1] != '"') return new string(path);

		List<byte> bytes = [with(path.Length)];
		Span<byte> encoded = stackalloc byte[4];
		ReadOnlySpan<char> inner = path[1..^1];

		for (int i = 0; i < inner.Length; i++) {
			if (inner[i] != '\\' || i + 1 >= inner.Length) {
				int width = char.IsHighSurrogate(inner[i]) && i + 1 < inner.Length ? 2 : 1;
				int written = Encoding.UTF8.GetBytes(inner.Slice(i, width), encoded);
				bytes.AddRange(encoded[..written]);
				i += width - 1;
				continue;
			}

			char escape = inner[++i];

			if (escape is >= '0' and <= '3' && i + 2 < inner.Length && int.TryParse(inner.Slice(i, 3), NumberStyles.None, CultureInfo.InvariantCulture, out _)) {
				bytes.Add((byte)(((inner[i] - '0') << 6) | ((inner[i + 1] - '0') << 3) | (inner[i + 2] - '0')));
				i += 2;
				continue;
			}

			bytes.Add((byte)(escape switch {
				't' => '\t',
				'n' => '\n',
				'r' => '\r',
				'a' => '\a',
				'b' => '\b',
				'f' => '\f',
				'v' => '\v',
				_ => escape,
			}));
		}

		return Encoding.UTF8.GetString([.. bytes]);
	}
}
