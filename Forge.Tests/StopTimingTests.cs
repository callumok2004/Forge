using Forge.Debug;

namespace Forge.Tests;

public class StopTimingTests
{
	[Theory]
	[InlineData(0.2, "≤1ms elapsed")]
	[InlineData(12.1, "≤13ms elapsed")]
	[InlineData(1540, "≤1.5s elapsed")]
	[InlineData(125_000, "≤2m 5s elapsed")]
	public void FormatsElapsedTime(double milliseconds, string expected) => Assert.Equal(expected, DebugSession.FormatElapsed(TimeSpan.FromMilliseconds(milliseconds)));
}
