using System.Diagnostics.CodeAnalysis;
using System.Text;

using Forge.Text;

namespace Forge.Workspace;

public sealed record DocumentBackup(string? Path, string Name, DateTime DiskStamp, string Text);

public sealed class BackupStore(string root) : IDisposable
{
	private const string LockName = ".lock";
	private const string Extension = ".backup";
	private const string Header = "forge-backup-1";

	private readonly string _directory = Path.Combine(root, Guid.NewGuid().ToString("N"));
	private readonly Lock _sync = new();

	private FileStream? _lock;

	public bool Write(string key, string? path, string name, DateTime diskStamp, TextSnapshot snapshot) {
		string target = Path.Combine(_directory, key + Extension);
		string temporary = target + ".tmp";

		lock (_sync) {
			try {
				if (_lock is null) {
					Directory.CreateDirectory(_directory);
					_lock = new FileStream(Path.Combine(_directory, LockName), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
				}

				using (StreamWriter writer = new(temporary, append: false, new UTF8Encoding(false))) {
					writer.Write($"{Header}\n{path}\n{name}\n{diskStamp.Ticks}\n");
					snapshot.WriteTo(writer);
				}

				File.Move(temporary, target, overwrite: true);
				return true;
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				return false;
			}
		}
	}

	public void Remove(string key) {
		lock (_sync) TryDelete(Path.Combine(_directory, key + Extension));
	}

	public List<DocumentBackup> TakeAbandoned(out Action discard) {
		List<DocumentBackup> found = [];
		List<string> taken = [];

		discard = () => {
			foreach (string directory in taken) TryDeleteDirectory(directory);
		};

		if (!Directory.Exists(root)) return found;

		foreach (string directory in Directory.GetDirectories(root)) {
			if (directory == _directory || !IsAbandoned(directory)) continue;

			taken.Add(directory);

			foreach (string file in Directory.GetFiles(directory, "*" + Extension))
				if (TryRead(file, out DocumentBackup? backup)) found.Add(backup);
		}

		return found;
	}

	private static bool IsAbandoned(string directory) {
		string path = Path.Combine(directory, LockName);

		if (!File.Exists(path)) return true;

		try {
			using FileStream stream = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
			return true;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return false;
		}
	}

	private static bool TryRead(string file, [NotNullWhen(true)] out DocumentBackup? backup) {
		backup = null;

		try {
			string content = File.ReadAllText(file);
			Span<Range> lines = stackalloc Range[5];

			if (content.AsSpan().Split(lines, '\n') != 5 || content.AsSpan()[lines[0]] is not Header || !long.TryParse(content.AsSpan()[lines[3]], out long ticks)) return false;

			string path = content[lines[1]];
			backup = new DocumentBackup(path.Length == 0 ? null : path, content[lines[2]], new DateTime(ticks, DateTimeKind.Utc), content[lines[4]]);
			return true;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return false;
		}
	}

	private static void TryDelete(string path) {
		try {
			File.Delete(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
		}
	}

	private static void TryDeleteDirectory(string directory) {
		try {
			Directory.Delete(directory, recursive: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
		}
	}

	public void Dispose() {
		lock (_sync) {
			if (_lock is null) return;

			_lock.Dispose();
			_lock = null;

			if (Directory.GetFiles(_directory, "*" + Extension).Length == 0) TryDeleteDirectory(_directory);
		}
	}
}
