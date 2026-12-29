using System.Globalization;

namespace Forge.Extensions.Dotnet.NuGet;

public readonly record struct NuGetVersion(int Major, int Minor, int Patch, int Revision, string Release) : IComparable<NuGetVersion>
{
	public bool IsPrerelease => Release.Length > 0;

	public static bool TryParse(ReadOnlySpan<char> text, out NuGetVersion version) {
		version = default;
		text = text.Trim();

		if (text.IndexOf('+') is >= 0 and int metadata) text = text[..metadata];

		ReadOnlySpan<char> release = [];

		if (text.IndexOf('-') is >= 0 and int dash) {
			release = text[(dash + 1)..];
			text = text[..dash];

			if (release.IsEmpty || release.Contains('*')) return false;
		}

		Span<int> parts = stackalloc int[4];
		int count = 0;

		foreach (Range range in text.Split('.')) {
			if (count == parts.Length || !int.TryParse(text[range], NumberStyles.None, CultureInfo.InvariantCulture, out parts[count++])) return false;
		}

		version = new NuGetVersion(parts[0], parts[1], parts[2], parts[3], release.ToString());
		return true;
	}

	public int CompareTo(NuGetVersion other) {
		int order = (Major, Minor, Patch, Revision).CompareTo((other.Major, other.Minor, other.Patch, other.Revision));

		if (order != 0) return order;
		if (IsPrerelease != other.IsPrerelease) return IsPrerelease ? -1 : 1;

		return CompareReleases(Release, other.Release);
	}

	public static string? Newest(IReadOnlyList<string> versions, in NuGetVersion current, bool sameMajor) {
		string? stable = null, preview = null;
		NuGetVersion bestStable = current, bestPreview = current;

		foreach (string text in versions) {
			if (!TryParse(text, out NuGetVersion version) || (sameMajor && version.Major != current.Major)) continue;

			if (!version.IsPrerelease && version.CompareTo(bestStable) > 0) (stable, bestStable) = (text, version);
			else if (version.IsPrerelease && current.IsPrerelease && version.CompareTo(bestPreview) > 0) (preview, bestPreview) = (text, version);
		}

		return stable ?? preview;
	}

	private static int CompareReleases(ReadOnlySpan<char> left, ReadOnlySpan<char> right) {
		while (!left.IsEmpty && !right.IsEmpty) {
			ReadOnlySpan<char> first = Next(ref left);
			ReadOnlySpan<char> second = Next(ref right);
			bool firstNumeric = long.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out long firstNumber);
			bool secondNumeric = long.TryParse(second, NumberStyles.None, CultureInfo.InvariantCulture, out long secondNumber);
			int order = firstNumeric && secondNumeric ? firstNumber.CompareTo(secondNumber) : firstNumeric != secondNumeric ? (firstNumeric ? -1 : 1) : first.CompareTo(second, StringComparison.OrdinalIgnoreCase);

			if (order != 0) return order;
		}

		return left.IsEmpty == right.IsEmpty ? 0 : left.IsEmpty ? -1 : 1;
	}

	private static ReadOnlySpan<char> Next(scoped ref ReadOnlySpan<char> rest) {
		int dot = rest.IndexOf('.');
		ReadOnlySpan<char> part = dot < 0 ? rest : rest[..dot];

		rest = dot < 0 ? [] : rest[(dot + 1)..];
		return part;
	}
}
