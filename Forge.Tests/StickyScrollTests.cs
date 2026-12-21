using Forge.Editor;
using Forge.Text;

namespace Forge.Tests;

public class StickyScrollTests
{
	private const float LineHeight = 20f;

	private static int[] At(float line, int limit = 5, float viewport = 800f) {
		TextView view = new(new TextBuffer(string.Join('\n', Enumerable.Range(0, 200))), "a.txt") { StickyLineCount = limit };
		view.SetStickyScopes(view, static () => [(60, 61), (30, 50), (10, 100), (35, 45), (12, 28)]);
		view.SetScrollY(line * LineHeight);
		view.ComputeSticky(LineHeight, viewport);
		return [.. view.StickyLines];
	}

	[Fact]
	public void NothingSticksAtTheTop() => Assert.Empty(At(0f));

	[Fact]
	public void ScopesStickOnceScrolledPast() {
		Assert.Empty(At(10f));
		Assert.Equal([10], At(11f));
		Assert.Equal([10, 12], At(12f));
		Assert.Equal([10, 30, 35], At(36f));
	}

	[Fact]
	public void ScopesLeaveWhenTheyEnd() {
		Assert.Equal([10], At(28f));
		Assert.Equal([10, 30], At(46f));
		Assert.Equal([10], At(62f));
		Assert.Empty(At(101f));
	}

	[Fact]
	public void RespectsTheLineLimits() {
		Assert.Equal([10, 30], At(36f, limit: 2));
		Assert.Empty(At(36f, limit: 0));
		Assert.Equal([10], At(36f, viewport: 80f));
	}
}
