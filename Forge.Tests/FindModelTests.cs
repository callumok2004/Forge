using Forge.Editor;
using Forge.Text;

namespace Forge.Tests;

public class FindModelTests
{
	private static FindModel Find(string text, string query, FindOptions options, (int, int)? scope = null) {
		FindModel model = new();
		model.Update(new TextBuffer(text).CreateSnapshot(), query, options, scope);
		return model;
	}

	[Fact]
	public void WholeWordSkipsMatchesInsideWords() {
		FindModel model = Find("cat concat cat_ cat.", "cat", new FindOptions(false, true, false));

		Assert.Equal([0, 16], model.Matches.Select(static match => match.Start));
	}

	private static TextView SelectAll(string text, string query, int caret = 0) {
		TextView view = new(new TextBuffer(text), null);
		view.MoveTo(caret, extend: false);
		view.SelectMatches([.. Find(text, query, new FindOptions(false, false, false)).Matches]);
		return view;
	}

	[Fact]
	public void SelectedMatchesAreCopiedOnePerLine() {
		TextView view = SelectAll("Foo a\nb foo\nfOO", "foo");

		Assert.Equal(3, view.SelectedMatches.Length);
		Assert.Equal(["Foo", "foo", "fOO"], view.CopyText().Split('\n', StringSplitOptions.TrimEntries));
	}

	[Fact]
	public void MovingTheCaretForgetsSelectedMatches() {
		TextView view = SelectAll("foo foo", "foo");
		view.MoveTo(2, extend: false);

		Assert.True(view.SelectedMatches.IsEmpty);
	}

	[Fact]
	public void DeletingSelectedMatchesIsOneUndo() {
		TextView view = SelectAll("foo a foo b", "foo");
		view.Backspace();
		Assert.Equal(" a  b", view.Snapshot.GetText());

		view.Undo();
		Assert.Equal("foo a foo b", view.Snapshot.GetText());
	}

	[Fact]
	public void MatchCaseIsRespected() {
		Assert.Equal(2, Find("Foo foo", "foo", new FindOptions(false, false, false)).Matches.Count);
		Assert.Single(Find("Foo foo", "foo", new FindOptions(true, false, false)).Matches);
	}

	[Fact]
	public void RegexReplacementExpandsGroups() {
		const string text = "a1 b2";
		FindModel model = Find(text, @"(\w)(\d)", new FindOptions(false, false, true));

		Assert.Equal(2, model.Matches.Count);
		Assert.Equal("1a", model.ReplacementFor(text, model.Matches[0], "$2$1", false));
	}

	[Theory]
	[InlineData("foo$", "0+3 10+3")]
	[InlineData("o.*$", "1+2 11+2")]
	[InlineData(@"\nb", "3+3")]
	[InlineData("[$.]", "15+1")]
	public void RegexesTreatCrlfAsOneLineBreak(string pattern, string expected) {
		FindModel model = Find("foo\r\nbar\r\nfoo\r\n$", pattern, new FindOptions(true, false, true));

		Assert.Equal(expected, string.Join(' ', model.Matches.Select(static match => $"{match.Start}+{match.Length}")));
	}

	[Fact]
	public void InvalidRegexReportsNoMatches() {
		FindModel model = Find("abc", "(", new FindOptions(false, false, true));

		Assert.True(model.InvalidPattern);
		Assert.Empty(model.Matches);
	}

	[Fact]
	public void ScopeLimitsMatches() {
		Assert.Single(Find("x x x", "x", new FindOptions(false, false, false), (1, 4)).Matches);
	}

	[Theory]
	[InlineData("FOO", "bar", "BAR")]
	[InlineData("foo", "Bar", "bar")]
	[InlineData("Foo", "bar", "Bar")]
	public void PreserveCaseFollowsTheMatch(string matched, string replacement, string expected) => Assert.Equal(expected, FindModel.PreserveCase(matched, replacement));

	[Fact]
	public void NextWrapsAround() {
		FindModel model = Find("a a", "a", new FindOptions(false, false, false));

		Assert.Equal(0, model.Next(3));
		Assert.Equal(1, model.Previous(0));
	}
}
