using Forge.Common.Editor;
using Forge.Text;

namespace Forge.Workspace;

public sealed class Document : IDocument
{
	public string? GetPath() => Path;

	public string GetName() => Name;

	public TextBuffer GetBuffer() => Buffer;

	public bool IsDirty() => Source?.IsDirty() ?? (!_reloading && Buffer.State != _savedState);

	public void MarkSaved() {
		if (Source is { } source) source.MarkSaved();
		else _savedState = Buffer.State;
	}

	public Document? Source { get; private init; }

	public string? SourcePath => Source?.Path ?? Path;

	public static Document DiffOf(Document source, string uri, string name) => new(null, name, source.Buffer) { VirtualUri = uri, Source = source };

	private int _savedState;
	private int _untouchedState = int.MinValue;
	private bool _reloading;

	private Document(string? path, string name, TextBuffer buffer) {
		Path = path;
		Name = name;
		Buffer = buffer;
		_savedState = buffer.State;
	}

	public string? Path { get; private set; }

	public string Name { get; private set; }

	public TextBuffer Buffer { get; }

	public static Document Open(string path) {
		DateTime stamp = Stamp(path);
		TextBuffer buffer = TextLoader.Load(path);
		return new Document(path, System.IO.Path.GetFileName(path), buffer) { DiskStamp = stamp };
	}

	public static Document Untitled(string name, string text) => new(null, name, new TextBuffer(text));

	public static Document Virtual(string uri, string name, string text) => new(null, name, new TextBuffer(text)) { VirtualUri = uri };

	public static Document Restored(string name, string text) => new(null, name, new TextBuffer(text)) { _savedState = int.MinValue };

	public void RestoreBackup(string text, DateTime diskStamp) {
		string current = Buffer.GetText();

		if (string.Equals(current, text, StringComparison.Ordinal)) return;

		Buffer.ReplaceChanged(current, text);
		DiskStamp = diskStamp;
	}

	public string? VirtualUri { get; private init; }

	public DateTime DiskStamp { get; private set; }

	private static DateTime Stamp(string path) {
		try {
			return File.GetLastWriteTimeUtc(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return default;
		}
	}

	public bool HasUserChanges() => Source?.HasUserChanges() ?? (IsDirty() && Buffer.State != _untouchedState);

	public void MarkUntouched() {
		if (Source is { } source) source.MarkUntouched();
		else _untouchedState = Buffer.State;
	}

	public bool ReloadIfChangedOnDisk() {
		if (Path is not { } path || Stamp(path) == DiskStamp) return false;

		if (!HasUserChanges()) return Load(path);

		if (!ConflictsWithDisk()) _savedState = Buffer.State;

		return false;
	}

	public bool Revert() => Path is { } path && Load(path);

	private bool Load(string path) {
		if (ReadDisk(path, out DateTime stamp) is not { } text) return false;

		DiskStamp = stamp;
		string current = Buffer.GetText();
		bool changed = !string.Equals(current, text, StringComparison.Ordinal);

		if (changed) {
			_reloading = true;

			try {
				Buffer.ReplaceChanged(current, text);
			}
			finally {
				_reloading = false;
			}
		}

		_savedState = Buffer.State;
		return changed;
	}

	private static string? ReadDisk(string path, out DateTime stamp) {
		stamp = Stamp(path);

		try {
			return TextLoader.Load(path).GetText();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return null;
		}
	}

	public bool ConflictsWithDisk() {
		if (Source is { } source) return source.ConflictsWithDisk();

		if (Path is not { } path || Stamp(path) == DiskStamp || ReadDisk(path, out DateTime stamp) is not { } text) return false;

		if (!string.Equals(text, Buffer.GetText(), StringComparison.Ordinal)) return true;

		DiskStamp = stamp;
		return false;
	}

	public string? DiffOriginalUri { get; set; }

	public string? DiffOriginalText { get; set; }

	public Func<string, bool>? SaveHandler { get; set; }

	public bool Save() => Save(overwrite: false);

	public bool Save(bool overwrite) {
		if (Source is { } source) return source.Save(overwrite);

		if (Path is not null) {
			if (overwrite) return SaveAs(Path);

			if (!ConflictsWithDisk() && Write(Path, expectUnchanged: true)) return true;

			return !HasUserChanges() && ReloadIfChangedOnDisk();
		}

		if (SaveHandler is not { } handler || !handler(Buffer.GetText())) return false;

		_savedState = Buffer.State;
		return true;
	}

	public void Moved(string path) {
		Path = path;
		Name = System.IO.Path.GetFileName(path);
		DiskStamp = Stamp(path);
	}

	public bool SaveAs(string path) => Write(path, expectUnchanged: false);

	private bool Write(string path, bool expectUnchanged) {
		string temporary = path + ".forge-tmp";
		DateTime stamp;

		try {
			using (StreamWriter writer = new(temporary, append: false, Buffer.Encoding)) {
				Buffer.CreateSnapshot().WriteTo(writer);
			}

			stamp = Stamp(temporary);

			if (expectUnchanged && Stamp(path) is var current && current != default && current != DiskStamp) {
				TryDelete(temporary);
				return false;
			}

			File.Move(temporary, path, overwrite: true);
		}
		catch (IOException) {
			TryDelete(temporary);
			return false;
		}
		catch (UnauthorizedAccessException) {
			TryDelete(temporary);
			return false;
		}

		Path = path;
		Name = System.IO.Path.GetFileName(path);
		_savedState = Buffer.State;
		DiskStamp = stamp;
		return true;
	}

	private static void TryDelete(string path) {
		try {
			File.Delete(path);
		}
		catch (IOException) {
		}
		catch (UnauthorizedAccessException) {
		}
	}
}
