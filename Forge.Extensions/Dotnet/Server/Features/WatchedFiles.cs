using System.Text.Json.Nodes;
using Forge.Core;

namespace Forge.Extensions.Dotnet.Server.Features;

public sealed class WatchedFiles(RoslynLanguageClient client) : IDisposable
{
	private const int Created = 1;
	private const int Changed = 2;
	private const int Deleted = 3;
	private const int CoalesceMilliseconds = 150;
	private const int ReloadMilliseconds = 500;

	private static readonly string[] Extensions = [".cs", ".csproj", ".props", ".targets", ".sln", ".slnx", ".slnf", ".editorconfig"];

	private readonly Dictionary<string, int> _pending = [with(StringComparer.OrdinalIgnoreCase)];
	private readonly Lock _sync = new();

	private FileSystemWatcher? _watcher;
	private Timer? _flush;
	private Timer? _reload;

	public event Action? ProjectsReopened;

	public void Watch(string? directory) {
		Dispose();

		if (directory is null || !Directory.Exists(directory)) return;

		_flush = new Timer(_ => Flush());
		_reload = new Timer(_ => Reopen());
		_watcher = new FileSystemWatcher(directory) {
			IncludeSubdirectories = true,
			NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
			InternalBufferSize = 64 * 1024,
		};

		_watcher.Created += (_, change) => Queue(change.FullPath, Created);
		_watcher.Changed += (_, change) => Queue(change.FullPath, Changed);
		_watcher.Deleted += (_, change) => Queue(change.FullPath, Deleted);
		_watcher.Renamed += (_, change) => {
			Queue(change.OldFullPath, Deleted);
			Queue(change.FullPath, Created);
		};

		_watcher.EnableRaisingEvents = true;
	}

	private static bool Relevant(string path) {
		if (path.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) || path.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) || path.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase) || path.Contains("\\.vs\\", StringComparison.OrdinalIgnoreCase) || path.Contains("\\node_modules\\", StringComparison.OrdinalIgnoreCase)) return false;

		foreach (string extension in Extensions) {
			if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) return true;
		}

		return false;
	}

	private void Queue(string path, int kind) {
		if (!Relevant(path)) return;

		lock (_sync) {
			if (Merge(_pending.GetValueOrDefault(path), kind) is var merged and not 0) _pending[path] = merged;
			else _pending.Remove(path);
		}

		_flush?.Change(CoalesceMilliseconds, Timeout.Infinite);
	}

	internal static int Merge(int previous, int next) => (previous, next) switch {
		(Created, Changed) => Created,
		(Created, Deleted) => 0,
		(Deleted, Created) => Changed,
		_ => next,
	};

	private void Flush() {
		JsonArray changes = [];
		bool reload = false;

		lock (_sync) {
			foreach ((string path, int kind) in _pending) {
				changes.Push(new JsonObject { ["uri"] = RoslynLanguageClient.ToUri(path), ["type"] = kind });
				reload |= kind != Changed && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
			}

			_pending.Clear();
		}

		if (changes.Count > 0) client.Notify("workspace/didChangeWatchedFiles", new JsonObject { ["changes"] = changes });
		if (reload) _reload?.Change(ReloadMilliseconds, Timeout.Infinite);
	}

	private void Reopen() {
		if (!client.OpenWorkspace()) return;

		client.Contexts.Invalidate();
		ProjectsReopened?.Invoke();
	}

	public void Dispose() {
		_watcher?.Dispose();
		_watcher = null;
		_flush?.Dispose();
		_flush = null;
		_reload?.Dispose();
		_reload = null;
	}
}
