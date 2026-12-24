using Forge.Common.Commands;
using Forge.Extensions.Dotnet.Server;
using Forge.Extensions.Dotnet.Server.Features;

namespace Forge.Tests;

public class TextShiftTests
{
	private static ServerDiagnostic At(int line, int column, int endLine, int endColumn) => new(@"C:\a.cs", line, column, "message", DiagnosticSeverity.Warning, "CA1", endLine, endColumn);

	private static (int, int, int, int) Moved(string from, string to, ServerDiagnostic item) {
		ServerDiagnostic moved = Assert.Single(TextShift.Apply([item], from, to));

		return (moved.Line, moved.Column, moved.EndLine, moved.EndColumn);
	}

	[Theory]
	[InlineData("one\ntwo\nthree", "one\nnew\ntwo\nthree", 3, 1, 3, 6, 4, 1, 4, 6)]
	[InlineData("one\ntwo\nthree", "one\ntwo\nthree\nfour", 1, 1, 1, 4, 1, 1, 1, 4)]
	[InlineData("one\ntwo\nthree", "three", 3, 1, 3, 6, 1, 1, 1, 6)]
	[InlineData("a bb c", "a bbbb c", 1, 3, 1, 5, 1, 3, 1, 5)]
	[InlineData("a bb c", "a x bb c", 1, 6, 1, 7, 1, 8, 1, 9)]
	[InlineData("one\r\ntwo\r\nthree", "zero\r\none\r\ntwo\r\nthree", 2, 1, 2, 4, 3, 1, 3, 4)]
	public void ItemsFollowTheText(string from, string to, int line, int column, int endLine, int endColumn, int newLine, int newColumn, int newEndLine, int newEndColumn) => Assert.Equal((newLine, newColumn, newEndLine, newEndColumn), Moved(from, to, At(line, column, endLine, endColumn)));

	[Fact]
	public void DeletedTextCollapsesToTheEdit() => Assert.Equal((1, 3, 1, 3), Moved("a bb c", "a  c", At(1, 3, 1, 5)));

	[Fact]
	public void PositionsPastTheEndStayInside() => Assert.Equal((1, 3, 1, 3), Moved("one", "on", At(9, 1, 9, 4)));

	[Fact]
	public void SameTextKeepsTheList() {
		List<ServerDiagnostic> items = [At(1, 1, 1, 2)];

		Assert.Same(items, TextShift.Apply(items, "one", "one"));
	}
}
