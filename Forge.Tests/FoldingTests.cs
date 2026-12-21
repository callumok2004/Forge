using Forge.Editor;
using Forge.Text;

namespace Forge.Tests;

public class FoldingTests
{
	private const float Row = 10f;

	private const string Nested = "class A {\n\tvoid B() {\n\t\tx();\n\t\ty();\n\t}\n\n\tvoid C() {\n\t\tz();\n\t}\n}\nend";

	private static List<FoldRange> Ranges(string text, bool offSide = false) => FoldRanges.FromIndentation(new TextBuffer(text).CreateSnapshot(), 4, offSide);

	private static TextView View(string text = Nested) {
		TextView view = new(new TextBuffer(text)) { Folding = new FoldingModel() };
		Refresh(view);
		return view;
	}

	private static void Refresh(TextView view) {
		view.Folding!.Offer(new FoldingModel.Result(view.Buffer.Version, FoldRanges.FromIndentation(view.Snapshot, 4, false), true));
		view.TakeFoldRanges();
	}

	private static int[] Visible(TextView view) => [.. Enumerable.Range(0, view.Snapshot.LineCount).Where(line => !view.IsHiddenLine(line))];

	private static void FoldAt(TextView view, int line) {
		view.MoveTo(view.Snapshot.GetLineStartOffset(line), false);
		view.Fold(static (folding, caret) => folding.Fold(caret));
	}

	[Fact]
	public void IndentationKeepsClosingBraces() => Assert.Equal([new FoldRange(0, 8), new FoldRange(1, 3), new FoldRange(6, 7)], Ranges(Nested));

	[Fact]
	public void OffSideLanguagesLeaveTrailingBlankLinesOut() {
		const string text = "def a():\n  b\n\n\ndef c():\n  d";
		Assert.Equal(3, Ranges(text)[0].End);
		Assert.Equal(1, Ranges(text, true)[0].End);
	}

	[Fact]
	public void MarkersIncludeTheirEndLine() => Assert.Contains(new FoldRange(0, 3, FoldKind.Region), Ranges("#region X\nint a;\nint b;\n#endregion\nint c;"));

	[Fact]
	public void OverlappingServerRangesAreDropped() => Assert.Equal([new FoldRange(0, 9), new FoldRange(2, 5), new FoldRange(7, 8)], FoldRanges.Sanitize([new(2, 5), new(0, 9), new(2, 3), new(7, 8), new(4, 4)]));

	[Fact]
	public void FoldingHidesLinesAndMapsCoordinates() {
		TextView view = View();
		FoldAt(view, 1);

		Assert.Equal([0, 1, 4, 5, 6, 7, 8, 9, 10], Visible(view));
		Assert.Equal(20f, view.TopOf(4, Row));
		Assert.Equal(4, view.LineAtY(25f, Row));
		Assert.Equal(90f, view.ContentHeight(Row));
	}

	[Fact]
	public void FoldingAgainTakesTheParentAndUnfoldKeepsInnerFolds() {
		TextView view = View();
		FoldAt(view, 1);
		view.Fold(static (folding, caret) => folding.Fold(caret));
		Assert.Equal([0, 9, 10], Visible(view));
		Assert.Equal(0, view.CaretLine);

		view.Fold(static (folding, caret) => folding.Unfold(caret));
		Assert.Equal([0, 1, 4, 5, 6, 7, 8, 9, 10], Visible(view));
	}

	[Fact]
	public void CaretStepsOverFoldedLines() {
		TextView view = View();
		FoldAt(view, 1);
		view.MoveVertical(1, false);
		Assert.Equal(4, view.CaretLine);
		view.MoveVertical(-1, false);
		Assert.Equal(1, view.CaretLine);
		view.MoveToLineEnd(false);
		view.MoveHorizontal(1, false);
		Assert.Equal(4, view.CaretLine);
		view.MoveToLineStart(false);
		view.MoveToLineStart(false);
		view.MoveHorizontal(-1, false);
		Assert.Equal(1, view.CaretLine);
		Assert.Equal(view.Snapshot.GetLineSpan(1).End, view.CaretOffset);
	}

	[Fact]
	public void NavigatingIntoAFoldOpensIt() {
		TextView view = View();
		FoldAt(view, 0);
		view.MoveTo(view.Snapshot.GetLineStartOffset(2), false);
		Assert.True(view.RevealFolded());
		Assert.False(view.IsHiddenLine(2));
	}

	[Fact]
	public void FoldsFollowEditsAbove() {
		TextView view = View();
		FoldAt(view, 1);
		view.Buffer.Insert(0, "// one\n// two\n");
		Assert.Equal([0, 1, 2, 3, 6, 7, 8, 9, 10, 11, 12], Visible(view));
		Refresh(view);
		Assert.Equal([0, 1, 2, 3, 6, 7, 8, 9, 10, 11, 12], Visible(view));
	}

	[Fact]
	public void CodeLensesInsideFoldsTakeNoSpace() {
		TextView view = View();
		view.AddZone(0, 7f, 0, TextView.ZoneKind.Lens);
		view.AddZone(1, 7f, 0, TextView.ZoneKind.Lens);
		view.AddZone(8, 7f, 0, TextView.ZoneKind.Lens);
		Assert.Equal(131f, view.ContentHeight(Row));

		FoldAt(view, 0);
		Assert.Equal(37f, view.ContentHeight(Row));
		Assert.Equal(17f, view.TopOf(9, Row));
	}

	[Fact]
	public void FoldsSurviveReopening() {
		TextView view = View();
		FoldAt(view, 1);
		int[] saved = view.Folding!.Collapsed();

		TextView reopened = new(new TextBuffer(Nested)) { Folding = new FoldingModel() };
		reopened.Folding.Restore(saved);
		Refresh(reopened);
		Assert.Equal(Visible(view), Visible(reopened));
	}

	[Fact]
	public void LevelsSkipTheCaretsOwnRegions() {
		TextView view = View();
		view.MoveTo(view.Snapshot.GetLineStartOffset(2), false);
		view.Fold(static (folding, caret) => folding.FoldLevel(2, caret));
		Assert.Equal([0, 1, 2, 3, 4, 5, 6, 8, 9, 10], Visible(view));
	}

	[Fact]
	public void ThousandsOfFoldsStayFast() {
		string text = string.Join('\n', Enumerable.Range(0, 4000).Select(static i => $"a{i} {{\n\tb\n\tc\n}}"));
		TextView view = View(text);
		view.Fold(static (folding, _) => folding.SetAll(true));

		long start = Environment.TickCount64;
		Assert.Equal(8000, Visible(view).Length);
		for (int line = 0; line < view.Snapshot.LineCount; line++) view.TopOf(line, Row);
		Assert.InRange(Environment.TickCount64 - start, 0, 1000);
	}
}
