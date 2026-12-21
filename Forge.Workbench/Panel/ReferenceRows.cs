using Forge.Common.Commands;

namespace Forge.Workbench;

public readonly record struct ReferenceRow(int Location, int Count)
{
	public bool IsFile => Count > 0;
}

public enum StackLineKind
{
	Frame,
	Error,
	Text,
}

public readonly record struct StackLine(StackLineKind Kind, string Text, int StrongStart, int StrongEnd);

public static class ReferenceRows
{
	private const string UnhandledPrefix = "Unhandled exception. ";

	public static void Group(IReadOnlyList<HostLocation> locations, IReadOnlySet<string> collapsed, List<ReferenceRow> into, out int files) {
		into.Clear();
		files = 0;

		foreach (IGrouping<string, int> group in Enumerable.Range(0, locations.Count).GroupBy(index => locations[index].Path, StringComparer.OrdinalIgnoreCase)) {
			int[] members = [.. group.OrderBy(index => locations[index].Line).ThenBy(index => locations[index].Column)];
			files++;
			into.Add(new ReferenceRow(members[0], members.Length));

			if (collapsed.Contains(group.Key)) continue;

			foreach (int member in members) into.Add(new ReferenceRow(member, 0));
		}
	}

	public static (int Start, int End) MatchOf(in HostLocation location) {
		int start = Math.Clamp(location.Column - 1, 0, location.Preview.Length);
		int end = location.EndLine == location.Line ? Math.Clamp(location.EndColumn - 1, start, location.Preview.Length) : start;
		return (start, end);
	}

	public static StackLine ParseStackLine(in HostLocation location, bool first) {
		ReadOnlySpan<char> text = location.Preview.AsSpan().Trim();
		bool frame = text.StartsWith("at ", StringComparison.Ordinal);

		if (frame) text = text[3..].TrimStart();

		if (frame || location.Path.Length > 0) {
			int source = text.IndexOf(") in ", StringComparison.Ordinal);

			if (source >= 0) text = text[..(source + 1)];

			(int start, int end) = MethodOf(text);
			return new StackLine(StackLineKind.Frame, new string(text), start, end);
		}

		bool nested = text.StartsWith("---> ", StringComparison.Ordinal);

		if (nested) text = text[5..];
		if (text.StartsWith(UnhandledPrefix, StringComparison.Ordinal)) text = text[UnhandledPrefix.Length..];

		int colon = text.IndexOf(':');
		bool named = colon > 0 && !text[..colon].ContainsAny(' ', '\t');
		bool error = !text.StartsWith("---", StringComparison.Ordinal) && (first || nested || (named && text[..colon].EndsWith("Exception", StringComparison.Ordinal)));
		return new StackLine(error ? StackLineKind.Error : StackLineKind.Text, new string(text), 0, error && named ? colon : 0);
	}

	private static (int Start, int End) MethodOf(ReadOnlySpan<char> text) {
		int end = text.IndexOf('(');

		if (end < 0) end = text.Length;

		ReadOnlySpan<char> name = text[..end];

		if (name.ContainsAny(' ', '\t')) return (0, text.Length);

		int generated = name.LastIndexOf('<');
		int bracket = name.IndexOf('[');
		int limit = generated > 0 ? generated : bracket > 0 ? bracket : name.Length;
		int method = name[..limit].LastIndexOf('.');

		if (method > 0 && name[method - 1] == '.') method--;
		if (method <= 0) return (0, end);

		return (name[..method].LastIndexOfAny('.', '+') + 1, end);
	}
}
