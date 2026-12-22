using Forge.Common.Editor;
using Forge.Extensions.Dotnet.Language;

namespace Forge.Tests;

public class AllocationHintsTests
{
	[Fact]
	public void JoinsWhatALineAllocates() {
		Dictionary<int, LineHint> hints = AllocationHints.Build([new(3, "boxing", "int", false), new(3, "boxing", "long", false), new(3, "closure", "a, b", false), new(5, "delegate", null, true)]);

		Assert.Equal("allocates a box for int, long, a closure over a, b", hints[3].Text);
		Assert.Null(hints[3].Color);
		Assert.Equal("allocates a delegate, every loop", hints[5].Text);
		Assert.NotNull(hints[5].Color);
	}

	[Fact]
	public void SaysHowMuch() {
		Dictionary<int, LineHint> hints = AllocationHints.Build([new(1, "boxing", "int", false, 24), new(1, "boxing", "decimal", false, 32), new(2, "closure", "a", false, 80, true), new(2, "LINQ", "OrderBy", false)]);

		Assert.Equal("allocates 56 B: a box for int, decimal", hints[1].Text);
		Assert.Equal("allocates ~80+ B: a closure over a, in LINQ OrderBy (Ctrl+. to fix)", hints[2].Text);
	}

	[Fact]
	public void KeepsCopiesApartFromAllocations() {
		Dictionary<int, LineHint> hints = AllocationHints.Build([new(1, "copy", "Sum() isn't readonly", true, 56, true), new(2, "boxing", "int", false, 24), new(2, "copy", "b is passed by value", false, 1024)]);

		Assert.Equal("copies 56 B: Sum() isn't readonly, every loop (Ctrl+. to fix)", hints[1].Text);
		Assert.Equal("allocates 24 B: a box for int, copies 1,024 B: b is passed by value", hints[2].Text);
	}
}
