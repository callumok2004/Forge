using System.Text.Json.Nodes;

namespace Forge.Theming;

public static class ColorCustomizations
{
	private static Dictionary<string, Color> _colors = [];

	public static Color? Get(string id) => _colors.TryGetValue(id, out Color color) ? color : null;

	public static void Set(JsonObject? customizations, string? themeName) {
		Dictionary<string, Color> colors = [];

		if (customizations is not null) {
			Collect(customizations, colors);

			foreach ((string key, JsonNode? value) in customizations) {
				if (themeName is not null && value is JsonObject scoped && key.Contains($"[{themeName}]", StringComparison.Ordinal)) Collect(scoped, colors);
			}
		}

		_colors = colors;
	}

	private static void Collect(JsonObject source, Dictionary<string, Color> colors) {
		foreach ((string key, JsonNode? value) in source) {
			if (value is JsonValue text && text.TryGetValue(out string? hex) && Color.TryParse(hex, out Color color)) colors[key] = color;
		}
	}
}
