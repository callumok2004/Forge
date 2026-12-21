using Forge.Common.Git;
using Forge.Language;
using Forge.Shell;

namespace Forge.Tests;

public class CommitHoverTests
{
	[Theory]
	[InlineData(10, "now")]
	[InlineData(45, "45 seconds ago")]
	[InlineData(60, "1 minute ago")]
	[InlineData(7200, "2 hours ago")]
	[InlineData(86400 * 8, "1 week ago")]
	[InlineData(86400 * 400, "1 year ago")]
	[InlineData(-3600, "in 1 hour")]
	public void FormatsRelativeDatesLikeTheFork(long age, string expected) => Assert.Equal(expected, CommitHover.FromNow(1_000_000_000 - age, 1_000_000_000));

	[Fact]
	public void LinksIssuesAndEscapesNames() {
		GitCommit commit = new("abcdef1234", [], "some_bot[x]", "a@b.c", 1_000_000_000, "Fix (#12)", "Fix (#12)\n\nCo-authored-by: Jo Doe <jo@d.e>", []);
		List<MarkdownBlock> blocks = HoverMarkdown.Parse(CommitHover.Markdown(commit, ("me", "repo"), 1_000_000_100));

		Assert.Contains("some_bot[x]", blocks[0].PlainText);
		Assert.Contains(blocks[0].Spans, span => span.Href == "mailto:a@b.c");
		Assert.Contains("Jo Doe", blocks[1].PlainText);
		Assert.Contains(blocks[2].Spans, span => span.Href == "https://github.com/me/repo/issues/12");
		Assert.Equal(BlockKind.Rule, blocks[^1].Kind);
	}
}
