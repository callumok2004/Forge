using Forge.Editor;
using Forge.Text;

namespace Forge.Tests;

public class SelectionHighlightTests
{
	private static int[] Starts(string text, int start, int length, FindOptions options = default, string? revealed = null) {
		SelectionHighlight highlight = new();
		highlight.Update(new TextBuffer(text).CreateSnapshot(), new TextSpan(start, length), options, revealed);
		return [.. highlight.Matches.Select(static match => match.Start)];
	}

	[Fact]
	public void SelectedTextMatchesIgnoringCaseByDefault() => Assert.Equal([0, 4, 8], Starts("foo Foo foo", 0, 3));

	[Fact]
	public void FindWidgetOptionsApply() => Assert.Equal([0, 8], Starts("foo Foo foo", 0, 3, new FindOptions(true, false, false)));

	[Theory]
	[InlineData("a  b  c", 1, 2)]
	[InlineData("a\nb a\nb", 0, 3)]
	[InlineData("foo foo", 0, 0)]
	public void WhitespaceMultilineAndEmptySelectionsAreIgnored(string text, int start, int length) => Assert.Empty(Starts(text, start, length));

	[Fact]
	public void VisibleFindForTheSameTextWins() => Assert.Empty(Starts("foo foo", 0, 3, default, "FOO"));

	[Fact]
	public void ClosingFindBringsTheHighlightBack() {
		SelectionHighlight highlight = new();
		TextSnapshot snapshot = new TextBuffer("foo foo").CreateSnapshot();
		highlight.Update(snapshot, new TextSpan(0, 3), default, "foo");
		int generation = highlight.Generation;
		highlight.Update(snapshot, new TextSpan(0, 3), default, null);

		Assert.Equal(2, highlight.Matches.Count);
		Assert.NotEqual(generation, highlight.Generation);
	}

	[Fact]
	public void ClearingTheSelectionClearsMatches() {
		SelectionHighlight highlight = new();
		TextSnapshot snapshot = new TextBuffer("foo foo").CreateSnapshot();
		highlight.Update(snapshot, new TextSpan(0, 3), default, null);
		int generation = highlight.Generation;
		highlight.Update(snapshot, new TextSpan(3, 0), default, null);

		Assert.Empty(highlight.Matches);
		Assert.NotEqual(generation, highlight.Generation);
	}
}
