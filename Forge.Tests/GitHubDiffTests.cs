using Forge.Common.Git;
using Forge.Git;

namespace Forge.Tests;

public class GitHubDiffTests
{
	[Theory]
	[InlineData("https://github.com/o/r/commit/abc123", GitHubDiffKind.Commit, "abc123")]
	[InlineData("https://github.com/o/r/pull/12/commits/", GitHubDiffKind.Pull, "12")]
	[InlineData(" https://www.github.com/o/r/pull/12/files#diff-1 ", GitHubDiffKind.Pull, "12")]
	[InlineData("https://github.com/o/r/compare/main...user:feature%2Fone/two", GitHubDiffKind.Compare, "main...user:feature/one/two")]
	public void ParsesReferences(string url, GitHubDiffKind kind, string value) {
		Assert.True(GitHubReference.TryParse(url, out GitHubReference reference));
		Assert.Equal(new GitHubReference("o", "r", kind, value), reference);
	}

	[Theory]
	[InlineData("")]
	[InlineData("https://gitlab.com/o/r/commit/abc")]
	[InlineData("https://github.com.evil.com/o/r/commit/abc")]
	[InlineData("https://github.com/o/r/issues/1")]
	[InlineData("https://github.com/o/r/pull/../1")]
	[InlineData("file:///github.com/o/r/commit/abc")]
	public void RejectsOtherAddresses(string url) => Assert.False(GitHubReference.TryParse(url, out _));

	[Fact]
	public void ParsesPatches() {
		string patch = string.Join('\n',
			"diff --git a/src/one two.cs b/src/one two.cs", "index 1..2 100644", "--- a/src/one two.cs", "+++ b/src/one two.cs", "@@ -1,3 +1,3 @@", " same", "--- was a comment", "+++ plus", "+more",
			"diff --git a/empty.txt b/empty.txt", "new file mode 100644", "index 0..0",
			"diff --git a/gone.txt b/gone.txt", "deleted file mode 100644", "--- a/gone.txt", "+++ /dev/null", "@@ -1 +0,0 @@", "-x",
			"diff --git a/old.txt b/dir/new.txt", "similarity index 100%", "rename from old.txt", "rename to dir/new.txt",
			"diff --git \"a/caf\\303\\251.txt\" \"b/caf\\303\\251.txt\"", "--- \"a/caf\\303\\251.txt\"", "+++ \"b/caf\\303\\251.txt\"", "@@ -1 +1 @@", "-a", "+b", "");

		Assert.Equal([
			new GitCommitChange(@"C:\r\src\one two.cs", null, GitFileStatus.Modified, 2, 1),
			new GitCommitChange(@"C:\r\empty.txt", null, GitFileStatus.Added),
			new GitCommitChange(@"C:\r\gone.txt", null, GitFileStatus.Deleted, 0, 1),
			new GitCommitChange(@"C:\r\dir\new.txt", @"C:\r\old.txt", GitFileStatus.Renamed),
			new GitCommitChange(@"C:\r\café.txt", null, GitFileStatus.Modified, 1, 1),
		], GitHubDiff.ParsePatch(patch, @"C:\r"));
	}
}
