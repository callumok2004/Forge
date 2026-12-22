using System.Text.Json.Nodes;

namespace Forge.Extensions.Dotnet.Server.Features;

public readonly record struct HiddenAllocation(int Line, string Kind, string? Detail, bool InLoop, int? Bytes = null, bool Fixable = false);

public sealed class AllocationRequests(RoslynLanguageClient client)
{
	public async Task<IReadOnlyList<HiddenAllocation>?> RequestAsync(string path) {
		if (await client.RequestAsync("textDocument/_roslyn_allocations", new JsonObject { ["textDocument"] = client.Contexts.Identifier(path) }).ConfigureAwait(false) is not JsonArray entries) return null;

		List<HiddenAllocation> found = new(entries.Count);

		foreach (JsonNode? entry in entries) {
			if (entry?["line"] is not { } line || entry["kind"] is not { } kind) continue;

			found.Add(new HiddenAllocation(line.GetValue<int>(), kind.GetValue<string>(), entry["detail"]?.GetValue<string>(), entry["inLoop"]?.GetValue<bool>() ?? false, entry["bytes"]?.GetValue<int>(), entry["fixable"]?.GetValue<bool>() ?? false));
		}

		return found;
	}
}
