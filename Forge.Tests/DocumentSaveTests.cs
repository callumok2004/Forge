using Forge.Workspace;

namespace Forge.Tests;

public class DocumentSaveTests
{
	[Theory]
	[InlineData(new byte[] { (byte)'a', (byte)'\n', (byte)'b' })]
	[InlineData(new byte[] { (byte)'a', (byte)'\r', (byte)'\n', (byte)'b', (byte)'\r', (byte)'\n' })]
	[InlineData(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'a', (byte)'\r', (byte)'\n' })]
	[InlineData(new byte[] { 0xFF, 0xFE, (byte)'a', 0, (byte)'\n', 0 })]
	public void SavingUnchangedFileKeepsBytes(byte[] content) {
		string path = Path.Combine(Path.GetTempPath(), $"forge-save-{Guid.NewGuid():N}.txt");

		try {
			File.WriteAllBytes(path, content);

			Assert.True(Document.Open(path).Save());
			Assert.Equal(content, File.ReadAllBytes(path));
		}
		finally {
			File.Delete(path);
		}
	}

	[Theory]
	[InlineData("a\r\nb\nc\r\n", "a\r\nb\r\nc\r\n")]
	[InlineData("a\nb\r\nc\n", "a\nb\nc\n")]
	public void MixedLineEndingsFollowTheMajority(string text, string expected) => WithFile(text, (path, document) => {
		Assert.Equal(expected, document.Buffer.GetText());
		Assert.False(document.IsDirty());
		Assert.True(document.Save());
		Assert.Equal(expected, File.ReadAllText(path));
	});

	private static void WithFile(string text, Action<string, Document> test) {
		string path = Path.Combine(Path.GetTempPath(), $"forge-save-{Guid.NewGuid():N}.txt");

		try {
			File.WriteAllText(path, text);
			test(path, Document.Open(path));
		}
		finally {
			File.Delete(path);
		}
	}

	private static void WriteNewer(string path, string text) {
		File.WriteAllText(path, text);
		File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
	}

	[Fact]
	public void SavingDoesNotOverwriteNewerFile() => WithFile("one", static (path, document) => {
		document.Buffer.Insert(0, "mine ");
		WriteNewer(path, "two");

		Assert.True(document.ConflictsWithDisk());
		Assert.False(document.Save());
		Assert.Equal("two", File.ReadAllText(path));
		Assert.True(document.IsDirty());

		Assert.True(document.Save(overwrite: true));
		Assert.Equal("mine one", File.ReadAllText(path));
		Assert.False(document.ConflictsWithDisk());
	});

	[Fact]
	public void SavingCleanDocumentTakesNewerFile() => WithFile("one", static (path, document) => {
		WriteNewer(path, "two");

		Assert.True(document.Save());
		Assert.Equal("two", File.ReadAllText(path));
		Assert.Equal("two", document.Buffer.GetText());
	});

	[Fact]
	public void NewerFileWithSameTextIsNoConflict() => WithFile("one", static (path, document) => {
		document.Buffer.Insert(0, "mine ");
		WriteNewer(path, "mine one");

		Assert.True(document.Save());
	});

	[Fact]
	public void ReloadingFromDiskIsNeverDirty() => WithFile("one", static (path, document) => {
		bool dirty = false;
		document.Buffer.Changed += (_, _) => dirty |= document.IsDirty();
		WriteNewer(path, "two");

		Assert.True(document.ReloadIfChangedOnDisk());
		Assert.False(dirty);
		Assert.False(document.IsDirty());
	});

	[Fact]
	public void FormattingAloneDoesNotStopReloading() => WithFile("one", static (path, document) => {
		document.Buffer.Insert(0, " ");
		document.MarkUntouched();
		WriteNewer(path, "two");

		Assert.True(document.Save());
		Assert.Equal("two", File.ReadAllText(path));
		Assert.Equal("two", document.Buffer.GetText());

		document.Buffer.Insert(0, "mine ");
		Assert.True(document.HasUserChanges());
	});

	[Fact]
	public void SameEditInTabAndOnDiskIsClean() => WithFile("one", static (path, document) => {
		document.Buffer.Insert(3, " two");
		WriteNewer(path, "one two");
		document.ReloadIfChangedOnDisk();
		Assert.False(document.IsDirty());

		WriteNewer(path, "one two three");
		File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(9));
		Assert.True(document.ReloadIfChangedOnDisk());
		Assert.Equal("one two three", document.Buffer.GetText());
	});

	[Fact]
	public void RevertDropsChanges() => WithFile("one", static (_, document) => {
		document.Buffer.Insert(0, "mine ");
		document.Revert();

		Assert.Equal("one", document.Buffer.GetText());
		Assert.False(document.IsDirty());
	});

	[Fact]
	public void UndoingBackToSavedStateIsClean() {
		Document document = Document.Untitled("x", "hello");

		document.Buffer.Insert(5, " world");
		Assert.True(document.IsDirty());

		document.Buffer.Undo();
		Assert.False(document.IsDirty());

		document.Buffer.Redo();
		Assert.True(document.IsDirty());
	}

	[Fact]
	public void TypingAfterSaveInSameUndoStepIsDirty() {
		string path = Path.Combine(Path.GetTempPath(), $"forge-save-{Guid.NewGuid():N}.txt");

		try {
			File.WriteAllText(path, string.Empty);
			Document document = Document.Open(path);

			document.Buffer.SetEditKind(document.Buffer.TypingKindFor('a'));
			document.Buffer.Insert(0, "a");
			Assert.True(document.Save());

			document.Buffer.SetEditKind(document.Buffer.TypingKindFor('b'));
			document.Buffer.Insert(1, "b");
			Assert.True(document.IsDirty());
		}
		finally {
			File.Delete(path);
		}
	}
}
