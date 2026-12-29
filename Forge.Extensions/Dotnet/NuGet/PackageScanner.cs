namespace Forge.Extensions.Dotnet.NuGet;

public readonly record struct PackageEntry(string Id, string? Version, int Start, int Line, int FirstLine, int LastLine, bool SameMajor, bool Defines);

public static class PackageScanner
{
	private ref struct Tag
	{
		public ReadOnlySpan<char> Name;
		public ReadOnlySpan<char> Id;
		public ReadOnlySpan<char> Condition;
		public int VersionStart;
		public int VersionLength;
		public bool Closes;
		public bool Empty;
	}

	private struct Pending
	{
		public string Id;
		public int VersionStart;
		public int VersionLength;
		public int TagStart;
		public bool SameMajor;
		public bool Defines;
	}

	public static bool IsProjectFile(string path) {
		ReadOnlySpan<char> extension = Path.GetExtension(path.AsSpan());

		foreach (string known in (ReadOnlySpan<string>)[".csproj", ".props", ".targets", ".fsproj", ".vbproj"]) {
			if (extension.Equals(known, StringComparison.OrdinalIgnoreCase)) return true;
		}

		return false;
	}

	public static List<PackageEntry> Scan(ReadOnlySpan<char> text) {
		List<(Pending Package, int End)> found = [];
		Dictionary<string, (int Start, int Length)> properties = new(StringComparer.OrdinalIgnoreCase);
		Pending? open = null;
		bool inProperties = false, groupLocked = false, whenLocked = false;
		int position = 0;

		while (position < text.Length) {
			int next = text[position..].IndexOf('<');

			if (next < 0) break;

			int start = position + next;

			if (text[start..].StartsWith("<!--")) {
				int end = text[start..].IndexOf("-->");

				if (end < 0) break;

				position = start + end + 3;
				continue;
			}

			if (!TryReadTag(text, start, out Tag tag, out position)) continue;

			if (tag.Name.SequenceEqual("PropertyGroup")) inProperties = !tag.Closes && !tag.Empty;
			else if (tag.Name.SequenceEqual("ItemGroup")) groupLocked = !tag.Closes && !tag.Empty && DependsOnFramework(tag.Condition);
			else if (tag.Name.SequenceEqual("When")) whenLocked = !tag.Closes && !tag.Empty && DependsOnFramework(tag.Condition);
			else if (tag.Name is "PackageReference" or "PackageVersion" or "GlobalPackageReference") {
				if (tag.Closes) {
					if (open is { } finished) found.Add((finished, position));

					open = null;
					continue;
				}

				if (open is { } unfinished) found.Add((unfinished, start));

				open = null;

				if (tag.Id.IsEmpty || tag.Id.ContainsAny("$@%*;")) continue;

				Pending package = new() { Id = tag.Id.ToString(), VersionStart = tag.VersionStart, VersionLength = tag.VersionLength, TagStart = start, SameMajor = groupLocked || whenLocked || DependsOnFramework(tag.Condition), Defines = !tag.Name.SequenceEqual("PackageReference") };

				if (tag.Empty) found.Add((package, position));
				else open = package;
			}
			else if (!tag.Closes && !tag.Empty && (open is not null || inProperties)) {
				int length = text[position..].IndexOf('<');

				if (length < 0) break;

				if (open is { } package) {
					if (tag.Name is not ("Version" or "VersionOverride")) continue;

					(package.VersionStart, package.VersionLength) = (position, length);
					open = package;
				}
				else if (!properties.TryAdd(tag.Name.ToString(), (position, length))) properties[tag.Name.ToString()] = default;
			}
		}

		return Resolve(text, found, properties);
	}

	public static (int Line, int Column) PositionOf(ReadOnlySpan<char> text, int offset) {
		ReadOnlySpan<char> before = text[..offset];

		return (before.Count('\n') + 1, offset - before.LastIndexOf('\n'));
	}

	private static List<PackageEntry> Resolve(ReadOnlySpan<char> text, List<(Pending Package, int End)> found, Dictionary<string, (int Start, int Length)> properties) {
		List<PackageEntry> entries = new(found.Count);
		int line = 0, counted = 0;

		foreach ((Pending package, int end) in found) {
			line += text[counted..package.TagStart].Count('\n');
			counted = package.TagStart;

			int last = line + text[package.TagStart..end].TrimEnd().Count('\n');

			if (package.VersionLength == 0) {
				entries.Add(new PackageEntry(package.Id, null, 0, line, line, last, package.SameMajor, package.Defines));
				continue;
			}

			(int start, int length) = (package.VersionStart, package.VersionLength);
			int shown = line + text[package.TagStart..start].Count('\n');
			ReadOnlySpan<char> version = text.Slice(start, length);

			if (version.StartsWith("$(") && version.EndsWith(")")) {
				if (!properties.TryGetValue(version[2..^1].ToString(), out (int Start, int Length) property) || property.Length == 0) continue;

				(start, length) = property;
				version = text.Slice(start, length);
			}

			start += length - version.TrimStart().Length;
			entries.Add(new PackageEntry(package.Id, version.Trim().ToString(), start, shown, line, last, package.SameMajor, package.Defines));
		}

		return entries;
	}

	private static bool DependsOnFramework(ReadOnlySpan<char> condition) => condition.Contains("TargetFramework", StringComparison.OrdinalIgnoreCase);

	private static bool TryReadTag(ReadOnlySpan<char> text, int start, out Tag tag, out int end) {
		tag = default;
		end = start + 1;

		if (end < text.Length && text[end] == '/') {
			tag.Closes = true;
			end++;
		}

		tag.Name = ReadName(text, ref end);

		if (tag.Name.IsEmpty) return false;

		while (end < text.Length) {
			char character = text[end];

			if (character == '>') {
				tag.Empty = text[end - 1] == '/';
				end++;
				return true;
			}

			if (character == '<') return false;

			ReadOnlySpan<char> name = ReadName(text, ref end);

			if (name.IsEmpty) {
				end++;
				continue;
			}

			SkipSpace(text, ref end);

			if (end >= text.Length || text[end] != '=') continue;

			end++;
			SkipSpace(text, ref end);

			if (end >= text.Length || text[end] is not ('"' or '\'')) continue;

			int valueStart = end + 1;
			int length = text[valueStart..].IndexOfAny(text[end], '<');

			if (length < 0 || text[valueStart + length] == '<') {
				end = length < 0 ? text.Length : valueStart + length;
				return false;
			}

			ReadOnlySpan<char> value = text.Slice(valueStart, length);
			end = valueStart + length + 1;

			if (name is "Include" or "Update") tag.Id = value.Trim();
			else if (name is "Condition") tag.Condition = value;
			else if (name is "VersionOverride" || (name is "Version" && tag.VersionLength == 0)) (tag.VersionStart, tag.VersionLength) = (valueStart, length);
		}

		return false;
	}

	private static ReadOnlySpan<char> ReadName(ReadOnlySpan<char> text, scoped ref int position) {
		int start = position;

		while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] is '_' or '-' or '.' or ':')) position++;

		return text[start..position];
	}

	private static void SkipSpace(ReadOnlySpan<char> text, ref int position) {
		while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
	}
}
