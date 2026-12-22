using Forge.UI.Controls;

namespace Forge.Tests;

public class InputHistoryTests
{
	private static InputHistory Create(params string[] items) => new() { Items = [.. items] };

	[Fact]
	public void PreviousWalksBackAndStopsAtTheOldest() {
		InputHistory history = Create("a", "b");

		Assert.Equal("b", history.Previous(string.Empty));
		Assert.Equal("a", history.Previous("b"));
		Assert.Null(history.Previous("a"));
	}

	[Fact]
	public void RetypingAnOldEntryStartsFromTheNewestAgain() => Assert.Equal("b", Create("a", "b").Previous("a"));

	[Fact]
	public void TypedTextIsKeptWhenBrowsing() {
		InputHistory history = Create("a", "b");

		Assert.Equal("b", history.Previous("draft"));
		Assert.Equal("draft", history.Next("b"));
		Assert.Equal(string.Empty, history.Next("draft"));
	}

	[Fact]
	public void AddingAgainMovesToTheEndAndTheListIsCapped() {
		InputHistory history = Create("a", "b");
		history.Add("a");
		Assert.Equal(["b", "a"], history.Items);

		for (int i = 0; i < InputHistory.Limit; i++) history.Add(i.ToString());

		Assert.Equal(InputHistory.Limit, history.Items.Count);
		Assert.Equal("0", history.Items[0]);
	}
}
