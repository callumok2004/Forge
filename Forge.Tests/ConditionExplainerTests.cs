using System.Text.Json.Nodes;

using Forge.Common.Commands;
using Forge.Extensions.Dotnet.Server.Features;
using Forge.Language;

namespace Forge.Tests;

public class ConditionExplainerTests
{
	private static ConditionNode Leaf(string text, params string[] values) => new(ConditionKind.Leaf, [], text, 0, 0, 0, text, values);

	private static ConditionNode Of(ConditionKind kind, params ConditionNode[] parts) => new(kind, parts, string.Empty, 0, 0, 0, null, []);

	private static async Task<string> Explain(ConditionNode condition, Dictionary<string, string> values, List<string>? asked = null) {
		IReadOnlyList<ConditionOutcome> outcomes = await ConditionExplainer.ExplainAsync(condition, expression => {
			asked?.Add(expression);
			return Task.FromResult(values.GetValueOrDefault(expression));
		});

		return string.Join("; ", outcomes.Select(static outcome => $"{outcome.Text} {outcome.Outcome} {outcome.Values}".TrimEnd()));
	}

	[Fact]
	public async Task StopsWhereTheProgramWould() {
		List<string> asked = [];
		ConditionNode condition = Of(ConditionKind.And, Leaf("alive"), Leaf("hp > 0", "hp"), Leaf("target.Ready"));

		Assert.Equal("alive True; hp > 0 False (hp = -3)", await Explain(condition, new() { ["alive"] = "true", ["hp > 0"] = "false", ["hp"] = "-3", ["target.Ready"] = "true" }, asked));
		Assert.DoesNotContain("target.Ready", asked);
	}

	[Fact]
	public async Task OrContinuesUntilSomethingIsTrue() {
		ConditionNode condition = Of(ConditionKind.Or, Of(ConditionKind.And, Leaf("a"), Leaf("b")), Leaf("c"), Leaf("d"));

		Assert.Equal("a False; c True", await Explain(condition, new() { ["a"] = "false", ["b"] = "true", ["c"] = "true", ["d"] = "true" }));
	}

	[Fact]
	public async Task NotFlipsWhatFollows() {
		ConditionNode condition = Of(ConditionKind.And, Of(ConditionKind.Not, Of(ConditionKind.Or, Leaf("a"), Leaf("b"))), Leaf("c"));

		Assert.Equal("a False; b True", await Explain(condition, new() { ["a"] = "false", ["b"] = "true", ["c"] = "true" }));
	}

	[Fact]
	public async Task PartsThatCannotBeEvaluatedAreLeftOut() {
		ConditionNode call = new(ConditionKind.Leaf, [], "Try(out x)", 0, 0, 0, null, []);

		Assert.Equal("b False", await Explain(Of(ConditionKind.And, call, Leaf("b")), new() { ["b"] = "false" }));
	}

	[Theory]
	[InlineData("Npc", false, false)]
	[InlineData("Player", false, true)]
	[InlineData("Npc", true, true)]
	public async Task ComparesWhatTheDebuggerCannot(string value, bool negated, bool expected) {
		ConditionNode node = new(ConditionKind.Leaf, [], "kind", 0, 0, 0, "kind == Kind.Player", ["kind"], "Player", negated);

		Assert.Equal($"kind {expected} (kind = {value})", await Explain(node, new() { ["kind"] = value }));
	}

	[Fact]
	public void ReadsTheServersAnswer() {
		ConditionNode? node = ConditionRequests.Read(JsonNode.Parse("""{"kind":"and","line":0,"parts":[{"kind":"leaf","text":"a > 1","line":3,"evaluate":"a > 1","values":["a"]},{"kind":"leaf","text":"b","line":4}]}"""));

		Assert.Equal(ConditionKind.And, node?.Kind);
		Assert.Equal(["a"], node!.Parts[0].Values);
		Assert.Equal(4, node.Parts[1].Line);
		Assert.Null(node.Parts[1].Evaluate);
	}
}
