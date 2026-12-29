using Forge.Common.Commands;
using Forge.Common.Editor;

namespace Forge.Extensions.Dotnet.NuGet;

public sealed class PackageFeatures(ICommandHost host, DotnetSettings settings, PackageVersions versions, string userConfig, Func<string, Task<IReadOnlyList<WorkspaceSymbol>>> symbols) : ILanguageFeatures
{
	private const int EditDelayMilliseconds = 1500;
	private const string CentralFile = "Directory.Packages.props";

	public readonly record struct Change(string Path, int Start, string Current, string Latest);

	private readonly record struct Outdated(PackageEntry Entry, Change Latest, string? SameMajor);

	private sealed record Context(PackageFeeds Feeds, string? CentralPath, List<PackageEntry> Central);

	private readonly Lock _gate = new();

	private string? _path;
	private int _version = -1;
	private int _stamp = -1;
	private int _current;
	private Context? _context;
	private Dictionary<int, LineHint>? _hints;
	private CancellationTokenSource? _waiting;
	private List<Change>[] _actions = [];

	public int EditDelay { get; init; } = EditDelayMilliseconds;

	public bool Handles(string path) => settings.ShowOutdatedPackages && PackageScanner.IsProjectFile(path);

	public Task<CompletionList> CompletionsAsync(string path, int line, int column, char trigger, CompletionTrigger kind) => Task.FromResult(new CompletionList([], false));

	public Task<CompletionDetail?> ResolveCompletionAsync(int index) => Task.FromResult<CompletionDetail?>(null);

	public Task<SignatureHelp?> SignatureHelpAsync(string path, int line, int column, char trigger) => Task.FromResult<SignatureHelp?>(null);

	public Task<string?> HoverAsync(string path, int line, int column) => Task.FromResult<string?>(null);

	public Task<IReadOnlyList<WorkspaceSymbol>> WorkspaceSymbolsAsync(string query) => symbols(query);

	public void Observe() => host.ObserveDocuments((kind, path, _) => {
		if (kind == DocumentEvent.Saved && (Path.GetFileName(path.AsSpan()).Equals(CentralFile, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path.AsSpan()).Equals("nuget.config", StringComparison.OrdinalIgnoreCase))) Recheck();
	});

	public IReadOnlyDictionary<int, LineHint>? LineHints(string path, int version) {
		lock (_gate) {
			bool same = string.Equals(_path, path, StringComparison.OrdinalIgnoreCase);

			if (same && _version == version && _stamp == _current) return _hints;

			string text = host.GetDocumentText(path) ?? string.Empty;

			if (!same || _version != version) {
				if (!same) _context = null;

				_waiting?.Cancel();
				_waiting = new CancellationTokenSource();
				_ = CheckAsync(path, text, same && _version >= 0 ? EditDelay : 0, _waiting.Token);
			}

			(_path, _version, _stamp) = (path, version, _current);
			_hints = _context is { } context ? Build(Find(path, text, context)) : null;
			return _hints;
		}
	}

	public Task<IReadOnlyList<CodeActionEntry>> CodeActionsAsync(string path, int startLine, int startColumn, int endLine, int endColumn, bool automatic) {
		if (Text(path) is not { } text) return Task.FromResult<IReadOnlyList<CodeActionEntry>>([]);

		List<Outdated> all = Find(path, text, LoadContext(path));
		List<CodeActionEntry> entries = [];
		List<List<Change>> actions = [];

		foreach (Outdated package in all) {
			if (package.Entry.LastLine < startLine - 1 || package.Entry.FirstLine > endLine - 1) continue;

			Add($"Update {package.Entry.Id} to {package.Latest.Latest}", true, [package.Latest]);

			if (package.SameMajor is { } minor) Add($"Update {package.Entry.Id} to {minor} (same major version)", false, [package.Latest with { Latest = minor }]);
		}

		if (entries.Count > 0) {
			List<Change> every = [.. all.Select(static package => package.Latest).DistinctBy(static change => (change.Path, change.Start))];

			if (every.Count > 1) Add($"Update all {every.Count} outdated packages in this file", false, every);
		}

		_actions = [.. actions];
		return Task.FromResult<IReadOnlyList<CodeActionEntry>>(entries);

		void Add(string title, bool preferred, List<Change> changes) {
			entries.Add(new CodeActionEntry(entries.Count, title, "quickfix", preferred, null));
			actions.Add(changes);
		}
	}

	public async Task ExecuteCodeActionAsync(int index) {
		List<Change>[] actions = _actions;

		if ((uint)index >= (uint)actions.Length) return;

		List<WorkspaceOperation> operations = [];

		foreach (IGrouping<string, Change> file in actions[index].GroupBy(static change => change.Path, StringComparer.OrdinalIgnoreCase)) {
			if (Text(file.Key) is not { } text) continue;

			List<HostTextEdit> edits = [];

			foreach (Change change in file) {
				if (!text.AsSpan(Math.Min(change.Start, text.Length)).StartsWith(change.Current)) continue;

				(int line, int column) = PackageScanner.PositionOf(text, change.Start);
				edits.Add(new HostTextEdit(line, column, line, column + change.Current.Length, change.Latest));
			}

			if (edits.Count > 0) operations.Add(new WorkspaceOperation(WorkspaceOperationKind.Edit, file.Key, edits));
		}

		if (operations.Count > 0 && await host.ApplyWorkspaceEditAsync(new WorkspaceEdit(operations) { IsRefactoring = false }).ConfigureAwait(false)) Recheck();
	}

	private void Recheck() {
		lock (_gate) _version = -1;

		host.Refresh();
	}

	private async Task CheckAsync(string path, string text, int delay, CancellationToken cancellation) {
		try {
			await Task.Delay(delay, cancellation).ConfigureAwait(false);
			await Task.Yield();
			versions.Load();

			Context context = LoadContext(path);

			if (!Show(path, context, cancellation)) return;

			HashSet<(string Feed, string Id)> wanted = [];

			foreach (PackageEntry entry in PackageScanner.Scan(text)) {
				if (Versioned(entry, path, context) is not { } versioned || !NuGetVersion.TryParse(versioned.Entry.Version, out _)) continue;

				foreach (string feed in context.Feeds.For(entry.Id)) wanted.Add((feed, entry.Id.ToLowerInvariant()));
			}

			bool[] changed = await Task.WhenAll(wanted.Select(package => versions.UpdateAsync(package.Feed, package.Id))).ConfigureAwait(false);

			if (!changed.AsSpan().Contains(true)) return;

			versions.Save();
			Show(path, context, cancellation);
		}
		catch (OperationCanceledException) {
		}
	}

	private bool Show(string path, Context context, CancellationToken cancellation) {
		lock (_gate) {
			if (cancellation.IsCancellationRequested || !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase)) return false;

			_context = context;
			_current++;
		}

		host.Refresh();
		return true;
	}

	private Context LoadContext(string path) {
		string? directory = Path.GetDirectoryName(path);
		PackageFeeds feeds = PackageFeeds.Load(directory, userConfig);

		for (string? current = directory; current is not null; current = Path.GetDirectoryName(current)) {
			string central = Path.Combine(current, CentralFile);

			if (File.Exists(central)) return new Context(feeds, central, Text(central) is { } text ? PackageScanner.Scan(text) : []);
		}

		return new Context(feeds, null, []);
	}

	private string? Text(string path) {
		try {
			return host.GetDocumentText(path) ?? (File.Exists(path) ? File.ReadAllText(path) : null);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentOutOfRangeException) {
			return null;
		}
	}

	private static (PackageEntry Entry, string Path)? Versioned(in PackageEntry entry, string path, Context context) {
		if (entry.Version is not null) return (entry, path);
		if (entry.Defines || context.CentralPath is not { } central) return null;

		PackageEntry? found = null;

		foreach (PackageEntry candidate in context.Central) {
			if (candidate.Version is null || !candidate.Defines || !candidate.Id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase)) continue;
			if (found is not null) return null;

			found = candidate;
		}

		return found is { } match ? (match, central) : null;
	}

	private List<Outdated> Find(string path, ReadOnlySpan<char> text, Context context) {
		List<Outdated> outdated = [];

		foreach (PackageEntry entry in PackageScanner.Scan(text)) {
			if (Versioned(entry, path, context) is not { } versioned || !NuGetVersion.TryParse(versioned.Entry.Version, out NuGetVersion current)) continue;

			List<string> available = [];

			foreach (string feed in context.Feeds.For(entry.Id)) {
				if (versions.Known(feed, entry.Id) is { } known) available.AddRange(known);
			}

			bool locked = entry.SameMajor || versioned.Entry.SameMajor;

			if (NuGetVersion.Newest(available, current, locked) is not { } latest) continue;

			string? minor = locked ? null : NuGetVersion.Newest(available, current, sameMajor: true);
			outdated.Add(new Outdated(entry, new Change(versioned.Path, versioned.Entry.Start, versioned.Entry.Version!, latest), minor == latest ? null : minor));
		}

		return outdated;
	}

	private static Dictionary<int, LineHint>? Build(List<Outdated> outdated) {
		if (outdated.Count == 0) return null;

		Dictionary<int, LineHint> hints = [];

		foreach (Outdated package in outdated) LineHint.Add(hints, package.Entry.Line, new LineHint(package.Entry.Version is null ? $"{package.Latest.Current} → {package.Latest.Latest}" : $"→ {package.Latest.Latest}", false));

		return hints;
	}
}
