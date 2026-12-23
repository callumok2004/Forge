using System.Security.Cryptography;
using System.Text;

using Forge.Core;
using Forge.Text;
using Forge.Workspace;

namespace Forge.Shell;

internal sealed class DocumentBackups : IDisposable
{
	private const int Delay = 1000;

	private readonly Workbench _workbench;
	private readonly BackupStore _store;
	private readonly Timer _timer;
	private readonly Dictionary<Document, (string Key, int State)> _written = [];

	private int _untitled;
	private bool _discarded;
	private Task _queue = Task.CompletedTask;

	public DocumentBackups(Workbench workbench, string root, Action<Action> post) {
		_workbench = workbench;
		_store = new BackupStore(Path.Combine(UserData.Directory, "backups", UserData.WorkspaceKey(root)));
		_timer = new Timer(_ => post(() => Sync(wait: false)));

		workbench.DocumentAdded += Track;
		workbench.DocumentSaved += _ => Schedule();
		workbench.DocumentRemoved += document => {
			document.Buffer.Changed -= Changed;
			Forget(document);
		};
	}

	public static bool Enabled => Settings.Current.GetString("files.hotExit") != "off";

	public void Restore() {
		List<DocumentBackup> backups = _store.TakeAbandoned(out Action discard);

		if (backups.Count > 0) {
			Document? active = _workbench.ActiveDocument;

			foreach (DocumentBackup backup in backups) Restore(backup);

			if (active is not null) _workbench.Activate(active);

			if (!Sync(wait: true)) return;
		}

		discard();
	}

	private void Restore(DocumentBackup backup) {
		if (backup.Path is { } path && File.Exists(path)) {
			_workbench.OpenFile(path, preview: false);

			if (_workbench.AllDocuments.FirstOrDefault(document => string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase)) is { } opened) {
				opened.RestoreBackup(backup.Text, backup.DiskStamp);
				return;
			}
		}

		_workbench.Open(Document.Restored(backup.Name, backup.Text));
	}

	public bool Sync(bool wait) {
		bool complete = true;

		foreach (Document document in _workbench.AllDocuments) {
			if (document.Source is not null || document.VirtualUri is not null || document.Buffer.ReadOnly) continue;

			if (!document.HasUserChanges()) {
				Forget(document);
				continue;
			}

			int state = document.Buffer.State;
			bool known = _written.TryGetValue(document, out (string Key, int State) last);

			if (known && last.State == state) continue;

			string key = known ? last.Key : KeyFor(document);
			TextSnapshot snapshot = document.Buffer.CreateSnapshot();
			(string? path, string name, DateTime stamp) = (document.Path, document.Name, document.DiskStamp);

			_written[document] = (key, state);

			Enqueue(() => {
				if (!_store.Write(key, path, name, stamp, snapshot)) complete = false;
			});
		}

		if (wait) _queue.Wait();

		return complete;
	}

	private string KeyFor(Document document) => document.Path is { } path ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())), 0, 8) : $"untitled-{++_untitled}";

	private void Track(Document document) {
		document.Buffer.Changed += Changed;

		if (document.IsDirty()) Schedule();
	}

	private void Changed(TextBuffer buffer, TextChange change) => Schedule();

	private void Schedule() => _timer.Change(Delay, Timeout.Infinite);

	private void Forget(Document document) {
		if (_written.Remove(document, out (string Key, int State) last)) Enqueue(() => _store.Remove(last.Key));
	}

	private void Enqueue(Action work) => _queue = _queue.ContinueWith(_ => work(), TaskScheduler.Default);

	public void Discard() {
		foreach (Document document in _written.Keys.ToArray()) Forget(document);

		_discarded = true;
	}

	public void Dispose() {
		if (!_discarded) Sync(wait: false);

		_queue.Wait();
		_timer.Dispose();
		_store.Dispose();
	}
}
