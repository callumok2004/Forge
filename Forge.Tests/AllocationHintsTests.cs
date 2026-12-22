using Forge.Common.Editor;
using Forge.Extensions.Dotnet.Language;

namespace Forge.Tests;

public class AllocationHintsTests
{
	[Fact]
	public void JoinsWhatALineAllocates() {
		Dictionary<int, LineHint> hints = AllocationHints.Build([new(3, "boxing", "int", false), new(3, "boxing", "long", false), new(3, "closure", "a, b", false), new(5, "string", null, true)]);

		Assert.Equal("allocates a box for int, long, a closure over a, b", hints[3].Text);
		Assert.Null(hints[3].Color);
		Assert.Equal("allocates a string, every loop", hints[5].Text);
		Assert.NotNull(hints[5].Color);
	}
}
