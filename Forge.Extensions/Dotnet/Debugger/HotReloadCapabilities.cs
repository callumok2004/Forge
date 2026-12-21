using System.Text.Json;
using System.Text.Json.Nodes;

namespace Forge.Extensions.Dotnet.Debugger;

public static class HotReloadCapabilities
{
	private static readonly (int Version, string Name)[] All = [
		(6, "Baseline"),
		(6, "AddMethodToExistingType"),
		(6, "AddStaticFieldToExistingType"),
		(6, "AddInstanceFieldToExistingType"),
		(6, "NewTypeDefinition"),
		(6, "ChangeCustomAttributes"),
		(6, "UpdateParameters"),
		(8, "GenericUpdateMethod"),
		(8, "GenericAddMethodToExistingType"),
		(8, "GenericAddFieldToExistingType"),
		(10, "AddFieldRva"),
	];

	public static IEnumerable<string> For(string program) {
		int version = RuntimeVersion(program);

		return All.Where(capability => capability.Version <= version).Select(static capability => capability.Name);
	}

	private static int RuntimeVersion(string program) {
		try {
			JsonNode? options = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(program, ".runtimeconfig.json")))?["runtimeOptions"];
			JsonNode? framework = options?["framework"] ?? options?["frameworks"]?[0] ?? options?["includedFrameworks"]?[0];
			string version = framework?["version"]?.GetValue<string>() ?? string.Empty;
			int dot = version.IndexOf('.');

			return dot > 0 && int.TryParse(version.AsSpan(0, dot), out int major) ? major : 6;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) {
			return 6;
		}
	}
}
