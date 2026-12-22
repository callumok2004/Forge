using Forge.Common.Commands;

namespace Forge.Language;

public readonly record struct ConditionOutcome(int Line, int StartColumn, int EndColumn, string Text, bool? Outcome, string Values);

public static class ConditionExplainer
{
	private const int MaximumText = 40;
	private const int MaximumValue = 40;

	public static async Task<IReadOnlyList<ConditionOutcome>> ExplainAsync(ConditionNode condition, Func<string, Task<string?>> evaluate) {
		List<ConditionOutcome> outcomes = [];
		await VisitAsync(condition, evaluate, outcomes).ConfigureAwait(false);
		outcomes.RemoveAll(static outcome => outcome.Outcome is null && outcome.Values.Length == 0);
		return outcomes;
	}

	private static async Task<bool?> VisitAsync(ConditionNode node, Func<string, Task<string?>> evaluate, List<ConditionOutcome> outcomes) {
		if (node.Kind == ConditionKind.Not) return node.Parts is [var operand] ? !await VisitAsync(operand, evaluate, outcomes).ConfigureAwait(false) : null;

		if (node.Kind == ConditionKind.Leaf) return await LeafAsync(node, evaluate, outcomes).ConfigureAwait(false);

		bool stop = node.Kind == ConditionKind.Or;
		bool known = true;

		foreach (ConditionNode part in node.Parts) {
			bool? outcome = await VisitAsync(part, evaluate, outcomes).ConfigureAwait(false);

			if (outcome == stop) return stop;

			known &= outcome is not null;
		}

		return known ? !stop : null;
	}

	private static async Task<bool?> LeafAsync(ConditionNode node, Func<string, Task<string?>> evaluate, List<ConditionOutcome> outcomes) {
		string? first = node.Values.Count > 0 ? await evaluate(node.Values[0]).ConfigureAwait(false) : null;
		bool? outcome = node.Expected is { } expected && first is { Length: > 0 } ? first == expected != node.Negated : node.Evaluate is { } expression ? await evaluate(expression).ConfigureAwait(false) switch {
			"true" => true,
			"false" => false,
			_ => null,
		} : null;

		List<string> values = [];

		for (int i = 0; i < node.Values.Count; i++) {
			string name = node.Values[i];

			if ((i == 0 ? first : await evaluate(name).ConfigureAwait(false)) is { Length: > 0 } value) values.Add($"{Shorten(name, MaximumText)} = {Shorten(value, MaximumValue)}");
		}

		outcomes.Add(new ConditionOutcome(node.Line, node.StartColumn, node.EndColumn, Shorten(node.Text, MaximumText), outcome, values.Count == 0 ? string.Empty : $"({string.Join(", ", values)})"));
		return outcome;
	}

	private static string Shorten(string text, int length) => text.Length <= length ? text : string.Concat(text.AsSpan(0, length - 1), "…");
}
