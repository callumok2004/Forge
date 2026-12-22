using System.Text.Json.Nodes;

using Forge.Common.Commands;

namespace Forge.Extensions.Dotnet.Server.Features;

public sealed class ConditionRequests(RoslynLanguageClient client)
{
	public async Task<ConditionNode?> RequestAsync(string path, int line, int column) => Read(await client.RequestAsync("textDocument/_roslyn_condition", client.DocumentAt(path, line, column)).ConfigureAwait(false));

	internal static ConditionNode? Read(JsonNode? node) {
		if (node is not JsonObject || node["kind"]?.GetValue<string>() is not { } kind) return null;

		List<ConditionNode> parts = [];

		foreach (JsonNode? child in node["parts"] as JsonArray ?? []) {
			if (Read(child) is { } part) parts.Add(part);
		}

		return new ConditionNode(kind switch {
			"and" => ConditionKind.And,
			"or" => ConditionKind.Or,
			"not" => ConditionKind.Not,
			_ => ConditionKind.Leaf,
		}, parts, node["text"]?.GetValue<string>() ?? string.Empty, node["line"]?.GetValue<int>() ?? 0, node["start"]?.GetValue<int>() ?? 0, node["end"]?.GetValue<int>() ?? 0, node["evaluate"]?.GetValue<string>(), [.. (node["values"] as JsonArray ?? []).Select(static value => value!.GetValue<string>())], node["expected"]?.GetValue<string>(), node["negated"]?.GetValue<bool>() ?? false);
	}
}
