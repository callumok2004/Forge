using System.Text;

using Forge.Git;

namespace Forge.Tests;

public sealed class GitBlameTests : IDisposable
{
	private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-blame-" + Guid.NewGuid().ToString("N"));

	public GitBlameTests() => Directory.CreateDirectory(_root);

	public void Dispose() {
		foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);

		Directory.Delete(_root, recursive: true);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void UnchangedFirstLineBelongsToItsCommit(bool byteOrderMark) {
		UTF8Encoding encoding = new(byteOrderMark);
		string path = Path.Combine(_root, "a.cs");
		File.WriteAllText(path, "one\r\ntwo\r\n", encoding);

		Assert.NotNull(GitProcess.Run(_root, "init", "-q"));
		Assert.NotNull(GitProcess.Run(_root, "add", "a.cs"));
		Assert.NotNull(GitProcess.Run(_root, "-c", "user.name=a", "-c", "user.email=a@example.com", "-c", "commit.gpgsign=false", "commit", "-q", "-m", "first"));

		GitBlame blame = GitBlame.Run(_root, path, "one\r\nchanged\r\n", encoding)!;

		Assert.NotNull(blame.CommitAt(0));
		Assert.Null(blame.CommitAt(1));
	}
}
