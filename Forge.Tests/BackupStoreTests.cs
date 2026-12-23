using Forge.Text;
using Forge.Workspace;

using Xunit;

namespace Forge.Tests;

public sealed class BackupStoreTests : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-backups-" + Guid.NewGuid().ToString("N"));

	public BackupStoreTests() => Directory.CreateDirectory(_root);

	public void Dispose() => Directory.Delete(_root, recursive: true);

	private static TextSnapshot Snapshot(string text) => new TextBuffer(text).CreateSnapshot();

	[Fact]
	public void BackupsAreReadBackOnlyOnceTheSessionIsGone() {
		DateTime stamp = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
		BackupStore first = new(_root);

		Assert.True(first.Write("a", @"C:\x\a.cs", "a.cs", stamp, Snapshot("one\r\ntwo\nthree")));
		Assert.True(first.Write("u", null, "Untitled-1", default, Snapshot("")));

		using BackupStore second = new(_root);
		Assert.Empty(second.TakeAbandoned(out _));

		first.Dispose();

		List<DocumentBackup> found = [.. second.TakeAbandoned(out Action discard).OrderBy(static backup => backup.Name, StringComparer.OrdinalIgnoreCase)];
		Assert.Equal([new DocumentBackup(@"C:\x\a.cs", "a.cs", stamp, "one\r\ntwo\nthree"), new DocumentBackup(null, "Untitled-1", new DateTime(0, DateTimeKind.Utc), "")], found);

		discard();
		Assert.Empty(Directory.GetDirectories(_root));
	}

	[Fact]
	public void ClosingWithNothingUnsavedLeavesNothingBehind() {
		BackupStore store = new(_root);

		Assert.True(store.Write("a", null, "a", default, Snapshot("x")));
		store.Remove("a");
		store.Dispose();

		Assert.Empty(Directory.GetDirectories(_root));
	}

	[Fact]
	public void ARestoredFileKeepsItsConflictWithANewerDiskVersion() {
		string path = Path.Combine(_root, "a.txt");
		File.WriteAllText(path, "old");
		DateTime stamp = File.GetLastWriteTimeUtc(path);
		File.WriteAllText(path, "someone else");
		File.SetLastWriteTimeUtc(path, stamp.AddSeconds(5));

		Document document = Document.Open(path);
		document.RestoreBackup("mine", stamp);

		Assert.True(document.HasUserChanges());
		Assert.False(document.Save());
		Assert.Equal("someone else", File.ReadAllText(path));
		Assert.True(document.Save(overwrite: true));
		Assert.Equal("mine", File.ReadAllText(path));
	}
}
