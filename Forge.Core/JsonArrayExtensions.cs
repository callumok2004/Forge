using System.Text.Json.Nodes;

namespace Forge.Core;

public static class JsonArrayExtensions
{
	public static void Push(this JsonArray array, JsonNode? node) => array.Add(node);
}
