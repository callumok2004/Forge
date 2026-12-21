using Forge.Common.Commands;
using Forge.Workbench;

namespace Forge.Tests;

public class ReferenceRowsTests
{
	private static HostLocation At(string path, int line, string preview = "", int column = 1, int endColumn = 1) => new(path, line, column, line, endColumn, preview);

	[Fact]
	public void GroupsByFileInLineOrder() {
		List<ReferenceRow> rows = [];
		ReferenceRows.Group([At("a.cs", 9), At("b.cs", 1), At("A.cs", 2)], new HashSet<string>(), rows, out int files);
		Assert.Equal(2, files);
		Assert.Equal([new(2, 2), new(2, 0), new(0, 0), new(1, 1), new(1, 0)], rows);
	}

	[Fact]
	public void CollapsedFilesKeepOnlyTheirHeader() {
		List<ReferenceRow> rows = [];
		ReferenceRows.Group([At("a.cs", 9), At("b.cs", 1)], new HashSet<string> { "a.cs" }, rows, out _);
		Assert.Equal([new(0, 1), new(1, 1), new(1, 0)], rows);
	}

	[Fact]
	public void MatchCoversTheReference() => Assert.Equal((1, 4), ReferenceRows.MatchOf(At("a.cs", 1, "\tFoo();", 2, 5)));

	[Fact]
	public void MatchStaysInsideAShorterPreview() => Assert.Equal((3, 3), ReferenceRows.MatchOf(At("a.cs", 1, "Foo", 9, 12)));

	[Theory]
	[InlineData("at App.Game.Player.Run(String a)", "Player.Run")]
	[InlineData("at App.Player..ctor(Int32 x)", "Player..ctor")]
	[InlineData("at App.Weapon.<Fire>d__3.MoveNext()", "Weapon.<Fire>d__3.MoveNext")]
	[InlineData("at System.Linq.Enumerable.First[TSource](IEnumerable`1 source)", "Enumerable.First[TSource]")]
	[InlineData("at Main() in D:\\x\\y.cs:line 4", "Main")]
	public void EmphasisesTheMethod(string text, string strong) {
		StackLine line = ReferenceRows.ParseStackLine(At("", 0, text), first: false);
		Assert.Equal(StackLineKind.Frame, line.Kind);
		Assert.Equal(strong, line.Text[line.StrongStart..line.StrongEnd]);
		Assert.DoesNotContain(" in ", line.Text);
	}

	[Theory]
	[InlineData("Unhandled exception. System.InvalidOperationException: went wrong", true, StackLineKind.Error, "System.InvalidOperationException")]
	[InlineData("---> System.IO.IOException: disk", false, StackLineKind.Error, "System.IO.IOException")]
	[InlineData("--- End of inner exception stack trace ---", false, StackLineKind.Text, "")]
	[InlineData("some other text", false, StackLineKind.Text, "")]
	public void RecognisesMessages(string text, bool first, StackLineKind kind, string strong) {
		StackLine line = ReferenceRows.ParseStackLine(At("", 0, text), first);
		Assert.Equal((kind, strong), (line.Kind, line.Text[line.StrongStart..line.StrongEnd]));
	}
}
