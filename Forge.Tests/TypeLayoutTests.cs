using Forge.Extensions.Dotnet.Layout;
using Forge.Language;

namespace Forge.Tests;

public class TypeLayoutTests
{
	private const string Path = @"C:\work\Shapes.cs";

	private static async Task<List<DeclarationLayout>> Layouts(string source) {
		LayoutEngine engine = new(null, path => path == Path ? source : null, _ => true);

		return await engine.LayoutsInAsync(Path, CancellationToken.None);
	}

	private static async Task<TypeLayout> Single(string source) => (await Layouts(source)).Single().Layout;

	[Fact]
	public async Task SequentialStructPadsAndSuggestsReorder() {
		TypeLayout layout = await Single("struct Mixed { byte a; long b; byte c; }");

		Assert.Equal(24, layout.Size);
		Assert.Equal(LayoutMode.Sequential, layout.Mode);
		Assert.Equal([0, 8, 16], layout.Fields.Select(field => field.Offset));
		Assert.Equal(7, layout.Fields[1].PadBefore);
		Assert.Equal(16, layout.Reorder?.Size);
		Assert.Equal(["b", "a", "c"], layout.Reorder!.Order.Select(field => field.Name));
	}

	[Fact]
	public async Task ClassHasHeaderAndAutoLayoutReferencesFirst() {
		TypeLayout layout = await Single("class Node { int value; string name; byte flag; }");

		Assert.Equal(LayoutKind.Class, layout.Kind);
		Assert.Equal(LayoutMode.Auto, layout.Mode);
		Assert.Equal(["name", "value", "flag"], layout.Fields.Select(field => field.Name));
		Assert.Equal(13, layout.Size);
		Assert.Equal(32, layout.HeapSize);
	}

	[Fact]
	public async Task EmptyClassIsMinimumObject() => Assert.Equal(LayoutEngine.MinimumObject, (await Single("class Empty { }")).HeapSize);

	[Fact]
	public async Task EnumUsesBaseType() => Assert.Equal(1, (await Single("enum Small : byte { A, B }")).Size);

	[Fact]
	public async Task ExplicitLayoutUsesFieldOffsets() {
		TypeLayout layout = await Single("[StructLayout(LayoutKind.Explicit)] struct Union { [FieldOffset(0)] int i; [FieldOffset(0)] float f; [FieldOffset(4)] long l; }");

		Assert.Equal(LayoutMode.Explicit, layout.Mode);
		Assert.Equal(16, layout.Size);
	}

	[Fact]
	public async Task PackLimitsAlignment() => Assert.Equal(9, (await Single("[StructLayout(LayoutKind.Sequential, Pack = 1)] struct Packed { byte a; long b; }")).Size);

	[Fact]
	public async Task NullableAndTuplesAndArrays() {
		TypeLayout layout = await Single("struct Holder { int? maybe; (int, byte) pair; int[] items; }");

		Assert.Equal([8, 8, 8], layout.Fields.Select(field => field.Size).OrderBy(size => size));
		Assert.True(layout.HasReferences);
	}

	[Fact]
	public async Task GenericDeclarationsAreSkipped() => Assert.Empty(await Layouts("struct Box<T> { T value; }"));

	[Fact]
	public async Task SummaryAndFieldHintsMatchFork() {
		TypeLayout layout = await Single("struct Mixed { byte a; long b; byte c; }");

		Assert.Equal("24 B  ·  14 B wasted  ·  16 B if reordered", TypeLayoutFeature.Summary(layout));
		Assert.Equal("8 B at byte 8  ·  7 B hole before", TypeLayoutFeature.FieldHint(layout.Fields[1]));
	}

	[Fact]
	public async Task HintsLandOnDeclarationAndFieldLines() {
		const string source = "struct Mixed\n{\n\tbyte a;\n\tlong b;\n}";
		LayoutEngine engine = new(null, _ => source, _ => true);
		List<DeclarationLayout> found = await engine.LayoutsInAsync(Path, CancellationToken.None);

		Dictionary<int, Forge.Common.Editor.LineHint> hints = TypeLayoutFeature.BuildHints(found, engine.Document(Path)!, true);

		Assert.Equal([0, 2, 3], hints.Keys.Order());
		Assert.True(hints[3].Warning);
		Assert.False(hints[2].Warning);
	}

	[Fact]
	public async Task StaticClassesHaveNoObjects() {
		const string source = "static class Empty\n{\n\tstatic int count;\n}";
		LayoutEngine engine = new(null, _ => source, _ => true);
		List<DeclarationLayout> found = await engine.LayoutsInAsync(Path, CancellationToken.None);

		Assert.Empty(TypeLayoutFeature.BuildHints(found, engine.Document(Path)!, true));
	}

	[Fact]
	public async Task TableParsesIntoHeaderRowsAndRules() {
		string table = TypeLayoutFeature.Table(await Single("struct Mixed { byte a; long b; byte c; }"));
		List<MarkdownBlock> blocks = HoverMarkdown.Parse(table);
		MarkdownBlock parsed = blocks.First(static block => block.Kind == BlockKind.Table);

		Assert.Equal(["bytes", "size", "field", "type"], parsed.Rows[0].Select(HoverMarkdown.Plain));
		Assert.Contains(blocks, static block => block.Kind == BlockKind.Rule);
		Assert.Contains(parsed.Rows, static row => row.Count > 2 && HoverMarkdown.Plain(row[2]) == "(padding)");
	}

	[Fact]
	public void EscapedPipesStayInCell() {
		MarkdownBlock table = HoverMarkdown.Parse("| a | b |\n|---|---|\n| `x\\|y` | z |").Single();

		Assert.Equal(["x|y", "z"], table.Rows[1].Select(HoverMarkdown.Plain));
	}
}
