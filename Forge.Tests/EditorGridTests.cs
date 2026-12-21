using Forge.Workbench;

namespace Forge.Tests;

public class EditorGridTests
{
	private static readonly GridRect Area = new(0f, 0f, 1201f, 600f);

	private static EditorGrid<string> Grid(params ReadOnlySpan<(string At, SplitDirection Direction, string Added)> splits) {
		EditorGrid<string> grid = new("a");

		foreach ((string at, SplitDirection direction, string added) in splits) grid.Split(at, direction, added);

		grid.Layout(Area, 1f);
		return grid;
	}

	[Fact]
	public void SplittingSharesSpaceEvenly() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"));
		Assert.Equal(new GridRect(0f, 0f, 600f, 600f), grid.BoundsOf("a"));
		Assert.Equal(new GridRect(601f, 0f, 600f, 600f), grid.BoundsOf("b"));

		grid.Split("b", SplitDirection.Right, "c");
		grid.Layout(Area, 1f);
		Assert.Equal(["a", "b", "c"], grid.Items);
		Assert.InRange(grid.BoundsOf("a").Width, 399f, 401f);
	}

	[Fact]
	public void SplittingAcrossNests() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"), ("b", SplitDirection.Up, "c"));
		Assert.Equal(["a", "c", "b"], grid.Items);
		Assert.Equal(600f, grid.BoundsOf("a").Height);
		Assert.Equal(grid.BoundsOf("c").Left, grid.BoundsOf("b").Left);
		Assert.Equal(2, grid.Sashes.Count);
	}

	[Fact]
	public void RemovingCollapsesBranches() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"), ("b", SplitDirection.Down, "c"), ("c", SplitDirection.Right, "d"));
		grid.Remove("b");
		grid.Layout(Area, 1f);
		Assert.Equal(["a", "c", "d"], grid.Items);
		Assert.Equal(3, grid.Root.Children.Count);
		Assert.Equal(1201f, grid.BoundsOf("d").Right);

		grid.Remove("a");
		grid.Remove("c");
		grid.Layout(Area, 1f);
		Assert.Equal(Area, grid.BoundsOf("d"));
	}

	[Fact]
	public void DraggingPushesNeighboursToTheirMinimumAndBack() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"), ("b", SplitDirection.Right, "c"));
		float before = grid.BoundsOf("b").Width;
		EditorGrid<string>.Sash sash = grid.Sashes[0];
		grid.BeginDrag(sash, 400f);
		grid.Drag(0, 5000f);
		grid.Layout(Area, 1f);
		Assert.Equal(220f, grid.BoundsOf("b").Width, 1f);
		Assert.Equal(220f, grid.BoundsOf("c").Width, 1f);
		Assert.Equal(1201f, grid.BoundsOf("c").Right);

		grid.Drag(0, 400f);
		grid.Layout(Area, 1f);
		Assert.Equal(before, grid.BoundsOf("b").Width, 1f);
	}

	[Fact]
	public void SmallWindowsNeverOverlapOrOverflow() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"), ("b", SplitDirection.Right, "c"));
		grid.Layout(new GridRect(0f, 0f, 300f, 100f), 1f);
		Assert.Equal(300f, grid.BoundsOf("c").Right);
		Assert.True(grid.BoundsOf("a").Right <= grid.BoundsOf("b").Left);
	}

	[Fact]
	public void NeighboursFollowGeometry() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"), ("b", SplitDirection.Down, "c"));
		Assert.Equal("a", grid.Neighbour("c", SplitDirection.Left));
		Assert.Equal("b", grid.Neighbour("c", SplitDirection.Up));
		Assert.Null(grid.Neighbour("a", SplitDirection.Left));
		Assert.NotNull(grid.Neighbour("a", SplitDirection.Right));
	}

	[Fact]
	public void MaximizingHidesTheOthersUntilTheNextSplit() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"));
		grid.Maximized = "b";
		grid.Layout(Area, 1f);
		Assert.Equal(Area, grid.BoundsOf("b"));
		Assert.Equal(0f, grid.BoundsOf("a").Width);
		Assert.Empty(grid.Sashes);
	}

	[Fact]
	public void MovingRelocatesAGroup() {
		EditorGrid<string> grid = Grid(("a", SplitDirection.Right, "b"));
		grid.Move("a", "b", SplitDirection.Right);
		Assert.Equal(["b", "a"], grid.Items);
	}
}
