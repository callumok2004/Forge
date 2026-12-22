using Forge.Theming;

namespace Forge.Common.Editor;

public readonly record struct LineHint(string Text, bool Warning, Color? Color = null)
{
	public static void Add(Dictionary<int, LineHint> hints, int line, in LineHint hint) {
		if (!hints.TryGetValue(line, out LineHint existing)) hints[line] = hint;
		else if (existing.Text != hint.Text) hints[line] = hint.Warning && !existing.Warning ? new LineHint($"{hint.Text}, {existing.Text}", true, hint.Color) : existing with { Text = $"{existing.Text}, {hint.Text}" };
	}
}
