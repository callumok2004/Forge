using Forge.Language;

namespace Forge.Tests;

public class NullReceiverTests
{
	[Theory]
	[InlineData("string s = player.Weapon.Owner.Name;", "player|player.Weapon|player.Weapon.Owner")]
	[InlineData("this.a.B();", "this.a")]
	[InlineData("items[i].Run(other.Value);", "items|items[i]|other")]
	[InlineData("Get(1).Name.Trim();", "Get(1)|Get(1).Name")]
	[InlineData("a?.B.C();", "a?.B")]
	[InlineData("var x = new Foo.Bar(a.B);", "a")]
	[InlineData("Log(\"a.b.c\", 'x', x.Y); z.Q();", "x")]
	[InlineData("foreach (var item in list.Items) {", "list|list.Items")]
	[InlineData("a.B<int>().C;", "a|a.B<int>()")]
	[InlineData("x = y!.Z + 1.5;", "y")]
	[InlineData("int[] r = v[1..2];", "v")]
	[InlineData("return a /* b.c */ + c.D;", "c")]
	public void FindsReceivers(string statement, string expected) => Assert.Equal(expected.Split('|'), NullReceivers.Find(statement).Select(static receiver => receiver.Expression));

	[Theory]
	[InlineData("a.B.C.D();", "a.B", "a.B was null.")]
	[InlineData("a.Get().D();", "", "a.Get() returned null.")]
	[InlineData("a.Get().D(b.C);", "b", "b was null.")]
	[InlineData("a.Get().D(b.Run().C);", "", null)]
	[InlineData("a.B(c.D);", "a,c", "a or c was null.")]
	public async Task NamesTheNull(string statement, string nulls, string? expected) {
		IReadOnlyList<NullReceiver> found = await NullReceivers.ResolveAsync(statement, expression => {
			Assert.DoesNotContain("(", expression);
			return Task.FromResult<string?>(nulls.Split(',').Contains(expression) ? "null" : "{Thing}");
		});

		Assert.Equal(expected, found.Count == 0 ? null : NullReceivers.Describe(found));
	}
}
