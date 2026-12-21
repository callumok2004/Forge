using Forge.Common.Debug;
using Forge.Debug;
using Forge.Shell;
using Forge.Text;

namespace Forge.Tests;

public class BreakpointTrackerTests
{
	private const string Text = "one\n\ttwo\nthree\nfour";

	private static int LineAfter(int offset, int removed, string inserted, int line) {
		TextBuffer buffer = new(Text);
		TextSnapshot before = buffer.CreateSnapshot();
		int mapped = -1;
		buffer.Changed += (sender, change) => mapped = BreakpointTracker.MapLine(before, sender.CreateSnapshot(), change, line);
		buffer.Replace(offset, removed, inserted);
		return mapped;
	}

	[Theory]
	[InlineData(0, 0, "x\n", 1, 2)]
	[InlineData(4, 0, "\n", 1, 2)]
	[InlineData(5, 0, "\n\t", 1, 2)]
	[InlineData(8, 0, "\n", 1, 1)]
	[InlineData(0, 4, "", 1, 0)]
	[InlineData(4, 5, "", 1, 1)]
	[InlineData(9, 0, "x\n", 1, 1)]
	[InlineData(3, 6, "", 2, 0)]
	public void BreakpointsFollowTheirLine(int offset, int removed, string inserted, int line, int expected) => Assert.Equal(expected, LineAfter(offset, removed, inserted, line));

	[Fact]
	public void MovesKeepConditionsMergeCollisionsAndStayQuietUntilSaved() {
		BreakpointStore store = new();
		string path = Path.GetFullPath("tracked.cs");
		store.Add(new SourceBreakpoint(path, 3, "x > 1"));
		store.Add(new SourceBreakpoint(path, 4));
		int changed = 0;
		int moved = 0;
		store.Changed += () => changed++;
		store.Moved += () => moved++;

		Assert.True(store.Move(path, static _ => 7));
		Assert.Equal((0, 1), (changed, moved));

		SourceBreakpoint only = Assert.Single(store.For(path));
		Assert.Equal((7, "x > 1"), (only.Line, only.Condition));

		store.CommitMoves(path);
		store.CommitMoves(path);
		Assert.Equal(1, changed);
	}
}
