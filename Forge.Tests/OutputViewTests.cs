using Forge.Commands;
using Forge.Common.Commands;
using Forge.Workbench;

namespace Forge.Tests;

public class OutputViewTests
{
	private static OutputModel Model(OutputChannel channel, int columns = 200) {
		OutputModel model = new();
		model.Sync(channel, columns, out _, out _);
		return model;
	}

	private static string[] Shown(OutputModel model) => [.. model.Lines.Where(static line => !line.Hidden).Select(static line => line.Text)];

	[Fact]
	public void ChannelSplitsLinesAndDropsTheOldest() {
		OutputChannel channel = new("Test");
		channel.AppendRaw("first\r\nsecond\nthird");
		Assert.Equal(3, channel.GetCount());

		for (int i = 0; i < 10000; i++) channel.AppendRaw($"{i}");

		Assert.Equal(10000, channel.GetCount());
		Assert.Equal(3, channel.GetStart());

		List<string> lines = [];
		channel.Read(10000, lines);
		Assert.Equal(["9997", "9998", "9999"], lines);
	}

	[Fact]
	public void ModelFollowsTheChannelIncrementally() {
		OutputChannel channel = new("Test");
		channel.AppendRaw("a\nb");
		OutputModel model = Model(channel);

		Assert.False(model.Sync(channel, 200, out _, out _));

		for (int i = 0; i < 10000; i++) channel.AppendRaw($"{i}");

		Assert.True(model.Sync(channel, 200, out int removed, out int rows));
		Assert.Equal(2, removed);
		Assert.Equal(2, rows);
		Assert.Equal("0", model.Lines[0].Text);
		Assert.Equal(10000, model.RowCount);

		channel.Clear();
		Assert.True(model.Sync(channel, 200, out _, out _));
		Assert.Equal(0, model.RowCount);

		channel.AppendRaw("after");
		model.Sync(channel, 200, out _, out _);
		Assert.Equal(["after"], Shown(model));
	}

	[Theory]
	[InlineData("hello world again", 11, new[] { 6 })]
	[InlineData("hello world again", 12, new[] { 12 })]
	[InlineData("abcdefghij", 4, new[] { 4, 8 })]
	[InlineData("short", 40, new int[0])]
	public void WrapsAtWords(string text, int columns, int[] breaks) => Assert.Equal(breaks, OutputModel.Wrap(text, columns));

	[Fact]
	public void FiltersWholeEntries() {
		OutputChannel channel = new("Test");
		channel.Append("Loading alpha\n   at Alpha.Run()", OutputLevel.Error);
		channel.Append("Loading beta");
		channel.Append("Loaded gamma", OutputLevel.Warning);
		OutputModel model = Model(channel);

		void Filter(string filter) {
			model.SetFilter(filter);
			model.Sync(channel, 200, out _, out _);
		}

		Filter("alpha.run");
		Assert.Equal(2, Shown(model).Length);
		Filter("loading, !beta");
		Assert.Equal(2, Shown(model).Length);
		Filter("beta,gamma");
		Assert.Equal(2, Shown(model).Length);
		Assert.Equal(2, model.RowCount);
		Filter("");
		Assert.Equal(4, model.RowCount);

		model.SetLevel(OutputLevel.Error, false);
		model.Sync(channel, 200, out _, out _);
		Assert.Equal(2, model.RowCount);

		channel.AppendRaw("trailing beta detail");
		model.Sync(channel, 200, out _, out _);
		Assert.Equal(3, model.RowCount);
	}

	[Theory]
	[InlineData(@"at Foo() in C:\src\My App\Foo.cs:line 12", @"C:\src\My App\Foo.cs", 12, 0)]
	[InlineData(@"C:\src\Foo.cs(45,18): error CS1002: ; expected", @"C:\src\Foo.cs", 45, 18)]
	[InlineData(@"open C:/src/foo.lua:336:9 now", "C:/src/foo.lua", 336, 9)]
	[InlineData(@"Workspace: C:\src\repo", @"C:\src\repo", 0, 0)]
	[InlineData(@"Saved C:\src\Foo.cs.", @"C:\src\Foo.cs", 0, 0)]
	[InlineData("see https://example.com/a?b=1.", "https://example.com/a?b=1", 0, 0)]
	public void FindsLinks(string text, string target, int line, int column) {
		OutputLink link = Assert.Single(OutputModel.FindLinks(text));
		Assert.Equal((target, line, column), (link.Target, link.Line, link.Column));
	}

	[Fact]
	public void ColoursLogLines() {
		OutputChannel channel = new("Test");
		channel.Append("Something broke", OutputLevel.Error);
		Assert.NotEmpty(OutputModel.ColorsOf(Model(channel).Lines[0]));
	}
}
