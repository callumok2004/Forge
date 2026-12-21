using Forge.Common.Commands;
using Forge.Workbench;

namespace Forge.Tests;

public class BreadcrumbTests
{
	private static readonly DocumentSymbol[] Symbols = [
		new("Demo", SymbolKind.Namespace, 0, 1, 11, 1, 1, 50, 2),
		new("First", SymbolKind.Class, 1, 3, 7, 3, 1, 20, 2),
		new("Run", SymbolKind.Method, 2, 5, 6, 5, 2, 9, 3),
		new("Second", SymbolKind.Class, 1, 22, 7, 22, 1, 40, 2),
		new("Run", SymbolKind.Method, 2, 24, 6, 24, 2, 30, 3),
	];

	[Theory]
	[InlineData(6, 1, new[] { 0, 1, 2 })]
	[InlineData(12, 1, new[] { 0, 1 })]
	[InlineData(21, 1, new[] { 0 })]
	[InlineData(24, 2, new[] { 0, 3, 4 })]
	[InlineData(24, 1, new[] { 0, 3 })]
	[InlineData(60, 1, new int[0])]
	public void FindsTheSymbolsAroundTheCaret(int line, int column, int[] expected) {
		List<int> chain = [];
		Breadcrumbs.Enclosing(Symbols, line, column, chain);
		Assert.Equal(expected, chain);
	}
}
