using System.Globalization;

using Forge.Common.Debug;
using Forge.Common.Editor;
using Forge.Text;

namespace Forge.Shell;

public sealed class CaughtExceptionHints(Action<IReadOnlyDictionary<string, IReadOnlyDictionary<int, LineHint>>?> show)
{
	public const int MinimumCount = 5;

	private readonly Dictionary<string, Dictionary<(string Path, int Line), Entry>> _sessions = [];
	private readonly HashSet<string> _ended = [];

	private sealed class Entry
	{
		public required string Path;
		public int Line;
		public int Count;
		public string? Type;
	}

	public void Start(string session) {
		if (_ended.Count > 0) {
			foreach (string ended in _ended) _sessions.Remove(ended);

			_ended.Clear();
			Publish();
		}

		_sessions[session] = [];
	}

	public void End(string session) => _ended.Add(session);

	public void Update(string session, IReadOnlyList<CaughtExceptions> lines) {
		if (!_sessions.TryGetValue(session, out Dictionary<(string Path, int Line), Entry>? entries)) return;

		bool changed = false;

		foreach (CaughtExceptions caught in lines) {
			(string, int) key = (caught.Path.ToUpperInvariant(), caught.Line);

			if (!entries.TryGetValue(key, out Entry? entry)) entries[key] = entry = new Entry { Path = caught.Path, Line = caught.Line - 1 };

			entry.Count = caught.Count;
			entry.Type = caught.Type;
			changed |= entry.Line >= 0 && entry.Count >= MinimumCount;
		}

		if (changed) Publish();
	}

	public void Edited(string path, TextSnapshot before, TextSnapshot after, in TextChange change) {
		bool changed = false;

		foreach (Dictionary<(string Path, int Line), Entry> entries in _sessions.Values) {
			foreach (Entry entry in entries.Values) {
				if (entry.Line < 0 || entry.Line >= before.LineCount || !string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)) continue;

				int line = LineTracking.Map(before, after, change, entry.Line);

				if (!before.GetText(before.GetLineSpan(entry.Line)).AsSpan().Trim().SequenceEqual(after.GetText(after.GetLineSpan(line)).AsSpan().Trim())) line = -1;

				if (line == entry.Line) continue;

				entry.Line = line;
				changed |= entry.Count >= MinimumCount;
			}
		}

		if (changed) Publish();
	}

	private void Publish() {
		Dictionary<string, Dictionary<int, (int Count, string? Type)>> totals = new(StringComparer.OrdinalIgnoreCase);

		foreach (Dictionary<(string Path, int Line), Entry> entries in _sessions.Values) {
			foreach (Entry entry in entries.Values) {
				if (entry.Line < 0) continue;

				if (!totals.TryGetValue(entry.Path, out Dictionary<int, (int Count, string? Type)>? lines)) totals[entry.Path] = lines = [];

				lines[entry.Line] = lines.TryGetValue(entry.Line, out (int Count, string? Type) other) ? (other.Count + entry.Count, other.Type == entry.Type ? entry.Type : null) : (entry.Count, entry.Type);
			}
		}

		Dictionary<string, IReadOnlyDictionary<int, LineHint>> hints = new(StringComparer.OrdinalIgnoreCase);

		foreach ((string path, Dictionary<int, (int Count, string? Type)> lines) in totals) {
			Dictionary<int, LineHint> shown = [];

			foreach ((int line, (int count, string? type)) in lines)
				if (count >= MinimumCount) shown[line] = new LineHint(Describe(count, type), true);

			if (shown.Count > 0) hints[path] = shown;
		}

		show(hints.Count > 0 ? hints : null);
	}

	public static string Describe(int count, ReadOnlySpan<char> type) {
		type = type[(type.LastIndexOfAny('.', '+') + 1)..];
		return string.Create(CultureInfo.InvariantCulture, $"threw {type}{(type.IsEmpty ? "" : " ")}{count:N0} times, caught");
	}
}
