using System.Text.RegularExpressions;

using Forge.Common.Commands;

namespace Forge.Workspace;

public static partial class StackTraces
{
	private const int MaximumLines = 2000;
	private const int MaximumLineLength = 2000;

	public readonly record struct Frame(string Text, string Path, int Line, int Column, string Type, string Method);

	public static List<Frame> Parse(string text) {
		List<Frame> frames = [];

		foreach (string raw in JoinedFrame().Replace(text.ReplaceLineEndings("\n"), "\n").Split('\n')) {
			string line = raw.Trim().Trim('`').Trim();

			if (line.Length is 0 or > MaximumLineLength) continue;
			if (frames.Count == MaximumLines) break;

			Match location = DotnetLocation().Match(line);

			if (!location.Success) location = PythonLocation().Match(line);
			if (!location.Success) location = PlainLocation().Match(line);

			Match method = DotnetMethod().Match(line);
			int.TryParse(location.Groups["line"].ValueSpan, out int number);
			int.TryParse(location.Groups["column"].ValueSpan, out int column);
			frames.Add(new Frame(line, location.Groups["path"].Value, number, column, method.Groups["type"].Value, method.Groups["method"].Value));
		}

		return frames;
	}

	public static List<HostLocation> Resolve(IReadOnlyList<Frame> frames, string root, IReadOnlyList<string> files, Func<string, bool> exists, Func<string, IEnumerable<string>> read) {
		ILookup<string, string> byName = files.ToLookup(static file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase);
		List<HostLocation> locations = [];

		foreach (Frame frame in frames) {
			string? path = frame.Path.Length > 0 ? Locate(frame.Path, root, byName, exists) : null;
			int line = frame.Line;

			if (path is null && frame.Path.Length == 0 && frame.Type.Length > 0) (path, line) = FindMethod(frame, root, byName, read);

			locations.Add(path is null ? new HostLocation(string.Empty, 0, 0, 0, 0, frame.Text) : new HostLocation(path, Math.Max(1, line), Math.Max(1, frame.Column), Math.Max(1, line), Math.Max(1, frame.Column), Label(frame)));
		}

		return locations;
	}

	private static string Label(in Frame frame) {
		if (frame.Path.Length == 0) return frame.Text;

		int at = frame.Text.IndexOf(frame.Path, StringComparison.Ordinal);
		string before = LocationLead().Replace(frame.Text[..at], string.Empty);
		return before.Length > 3 ? before : frame.Text;
	}

	private static string? Locate(string reported, string root, ILookup<string, string> byName, Func<string, bool> exists) {
		string path = reported.StartsWith("file:///", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(reported["file:///".Length..]) : reported;

		if (Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith("//", StringComparison.Ordinal) && exists(path)) return Path.GetFullPath(path);

		string[] wanted = path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

		if (wanted.Length == 0) return null;

		string? best = null;
		int score = 0;

		foreach (string file in byName[wanted[^1]]) {
			string[] parts = file.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
			int shared = 0;

			while (shared < wanted.Length && shared < parts.Length && string.Equals(wanted[^(shared + 1)], parts[^(shared + 1)], StringComparison.OrdinalIgnoreCase)) shared++;

			if (shared <= score) continue;

			score = shared;
			best = file;
		}

		return best is null ? null : Path.GetFullPath(Path.Combine(root, best));
	}

	private static (string? Path, int Line) FindMethod(in Frame frame, string root, ILookup<string, string> byName, Func<string, IEnumerable<string>> read) {
		string type = frame.Type[(frame.Type.LastIndexOfAny(['.', '+']) + 1)..].Split('`')[0];
		string name = frame.Method is ".ctor" or ".cctor" ? type : frame.Method;
		Regex declaration = new($@"^\s*(\[.*\]\s*)?((public|private|protected|internal|static|async|override|virtual|sealed|abstract|partial|unsafe|extern|new|readonly)\s+)*[\w<>\[\],.?\s()]*\b{Regex.Escape(name)}\s*(<[^>]*>)?\s*\((?!.*;\s*$)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

		foreach (string file in byName[type + ".cs"].Take(4)) {
			string path = Path.GetFullPath(Path.Combine(root, file));
			int line = 0;

			foreach (string text in read(path)) {
				line++;

				if (text.Length > 1000 || !text.Contains(name, StringComparison.Ordinal)) continue;

				try {
					if (declaration.IsMatch(text)) return (path, line);
				}
				catch (RegexMatchTimeoutException) {
				}
			}
		}

		return (null, 0);
	}

	[GeneratedRegex(@"(?<=:line \d+)[ \t]+(?=at )")]
	private static partial Regex JoinedFrame();

	[GeneratedRegex(@"\bin (?<path>.+?):line (?<line>\d+)")]
	private static partial Regex DotnetLocation();

	[GeneratedRegex(@"File ""(?<path>[^""]+)"", line (?<line>\d+)")]
	private static partial Regex PythonLocation();

	[GeneratedRegex(@"(?<path>(?:file:///)?(?:\b[A-Za-z]:[\\/])?[^\s:""'()<>|*?\[\]]+\.[A-Za-z]\w{0,9})(?::(?<line>\d+)(?::(?<column>\d+))?|\((?<line>\d+)(?:,(?<column>\d+))?\))")]
	private static partial Regex PlainLocation();

	[GeneratedRegex(@"^(?:at )?(?<type>[\w.+`]+?)(?:\[[^\]]*\])?\.(?:<(?<method>\w+)>[\w|]*(?:\.MoveNext)?|(?<method>\.c?ctor|\w+))(?:\[[^\]]*\])?\s*\(")]
	private static partial Regex DotnetMethod();

	[GeneratedRegex(@"\s*(?:\bin|\(|-|File "")\s*$")]
	private static partial Regex LocationLead();
}
