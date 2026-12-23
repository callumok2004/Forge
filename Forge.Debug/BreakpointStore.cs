using System.Text.Json;
using System.Text.Json.Nodes;

using Forge.Common.Debug;
using Forge.Core;

namespace Forge.Debug;

public sealed class BreakpointStore
{
	private readonly List<SourceBreakpoint> _source = [];
	private readonly List<FunctionBreakpoint> _functions = [];
	private readonly List<ExceptionBreakpoint> _exceptions = [];
	private readonly Lock _sync = new();

	private readonly HashSet<string> _moved = new(StringComparer.OrdinalIgnoreCase);

	private string? _path;

	public bool Activated { get; private set; } = true;

	public event Action? Changed;

	public event Action? Moved;

	public IReadOnlyList<SourceBreakpoint> Source {
		get { lock (_sync) return [.. _source]; }
	}

	public IReadOnlyList<FunctionBreakpoint> Functions {
		get { lock (_sync) return [.. _functions]; }
	}

	public IReadOnlyList<ExceptionBreakpoint> Exceptions {
		get { lock (_sync) return [.. _exceptions]; }
	}

	public SourceBreakpoint? Find(string path, int line) {
		path = Forge.Core.PathKey.Normalize(path);

		lock (_sync) {
			foreach (SourceBreakpoint breakpoint in _source)
				if (breakpoint.EffectiveLine == line && Same(breakpoint.Path, path)) return breakpoint;

			return null;
		}
	}

	public IReadOnlyList<SourceBreakpoint> For(string path) {
		path = Forge.Core.PathKey.Normalize(path);

		lock (_sync) {
			List<SourceBreakpoint> matches = [];

			foreach (SourceBreakpoint breakpoint in _source) {
				if (Same(breakpoint.Path, path)) matches.Add(breakpoint);
			}

			matches.Sort(static (left, right) => left.Line.CompareTo(right.Line));
			return matches;
		}
	}

	public IReadOnlyList<string> Paths {
		get {
			lock (_sync) {
				HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);

				foreach (SourceBreakpoint breakpoint in _source) paths.Add(breakpoint.Path);

				return [.. paths];
			}
		}
	}

	public bool Toggle(string path, int line) {
		path = Forge.Core.PathKey.Normalize(path);

		bool added;

		lock (_sync) {
			int index = IndexOf(path, line);

			if (index >= 0) {
				_source.RemoveAt(index);
				added = false;
			}
			else {
				_source.Add(new SourceBreakpoint(path, line));
				added = true;
			}
		}

		Notify();
		return added;
	}

	public void Add(SourceBreakpoint breakpoint) {
		breakpoint = breakpoint with { Path = Forge.Core.PathKey.Normalize(breakpoint.Path) };

		lock (_sync) {
			int index = IndexOf(breakpoint.Path, breakpoint.Line);

			if (index >= 0) _source[index] = breakpoint;
			else _source.Add(breakpoint);
		}

		Notify();
	}

	public void Update(string path, int line, string? condition, string? hitCondition, string? logMessage) {
		path = Forge.Core.PathKey.Normalize(path);

		lock (_sync) {
			int index = IndexOf(path, line);

			if (index < 0) {
				_source.Add(new SourceBreakpoint(path, line, condition, hitCondition, logMessage));
			}
			else {
				_source[index] = _source[index] with {
					Condition = condition,
					HitCondition = hitCondition,
					LogMessage = logMessage,
				};
			}
		}

		Notify();
	}

	public void Remove(string path, int line) {
		path = Forge.Core.PathKey.Normalize(path);

		lock (_sync) {
			int index = IndexOf(path, line);

			if (index < 0) return;

			_source.RemoveAt(index);
		}

		Notify();
	}

	public bool Move(string path, Func<int, int> map) {
		path = Forge.Core.PathKey.Normalize(path);
		bool moved = false;

		lock (_sync) {
			for (int i = 0; i < _source.Count; i++) {
				SourceBreakpoint breakpoint = _source[i];

				if (!Same(breakpoint.Path, path)) continue;

				int line = map(breakpoint.EffectiveLine);

				if (line == breakpoint.EffectiveLine) continue;

				_source[i] = breakpoint with { Line = line, VerifiedLine = breakpoint.VerifiedLine is null ? null : line };
				moved = true;
			}

			if (!moved) return false;

			HashSet<int> lines = [];
			_source.RemoveAll(breakpoint => Same(breakpoint.Path, path) && !lines.Add(breakpoint.EffectiveLine));
			_moved.Add(path);
		}

		Moved?.Invoke();
		return true;
	}

	public void CommitMoves(string path) {
		lock (_sync) {
			if (!_moved.Remove(Forge.Core.PathKey.Normalize(path))) return;
		}

		Notify();
	}

	public void RemoveAll() {
		lock (_sync) {
			_source.Clear();
			_functions.Clear();
		}

		Notify();
	}

	public void SetEnabled(bool enabled, string? path, int line) {
		if (path is not null) path = Forge.Core.PathKey.Normalize(path);

		lock (_sync) {
			if (path is null) {
				for (int i = 0; i < _source.Count; i++) _source[i] = _source[i] with { Enabled = enabled };
			}
			else {
				int index = IndexOf(path, line);

				if (index < 0) return;

				_source[index] = _source[index] with { Enabled = enabled };
			}
		}

		Notify();
	}

	public void SetActivated(bool activated) {
		if (Activated == activated) return;

		Activated = activated;
		Notify();
	}

	public void Verify(string path, IReadOnlyList<(int Line, bool Verified, int? ActualLine, string? Message)> results) {
		path = Forge.Core.PathKey.Normalize(path);

		lock (_sync) {
			foreach ((int line, bool verified, int? actual, string? message) in results) {
				int index = IndexOf(path, line);

				if (index < 0) continue;

				_source[index] = _source[index] with {
					Verified = verified,
					VerifiedLine = actual,
					Message = message,
				};
			}
		}

		Notify();
	}

	public void AddFunction(string name) {
		lock (_sync) {
			foreach (FunctionBreakpoint existing in _functions) {
				if (string.Equals(existing.Name, name, StringComparison.Ordinal)) return;
			}

			_functions.Add(new FunctionBreakpoint(name));
		}

		Notify();
	}

	public void RemoveFunction(string name) {
		lock (_sync) {
			_functions.RemoveAll(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
		}

		Notify();
	}

	public void SetExceptionFilters(IReadOnlyList<ExceptionBreakpoint> filters) {
		lock (_sync) {
			List<ExceptionBreakpoint> merged = [];

			foreach (ExceptionBreakpoint filter in filters) {
				ExceptionBreakpoint? previous = null;

				foreach (ExceptionBreakpoint existing in _exceptions) {
					if (string.Equals(existing.Filter, filter.Filter, StringComparison.Ordinal)) {
						previous = existing;
						break;
					}
				}

				merged.Add(previous is null ? filter : filter with {
					Enabled = previous.Enabled,
					Condition = previous.Condition,
				});
			}

			_exceptions.Clear();
			_exceptions.AddRange(merged);
		}

		Notify();
	}

	public void SetException(string filter, bool enabled, string? condition) {
		lock (_sync) {
			for (int i = 0; i < _exceptions.Count; i++) {
				if (!string.Equals(_exceptions[i].Filter, filter, StringComparison.Ordinal)) continue;

				_exceptions[i] = _exceptions[i] with { Enabled = enabled, Condition = condition };
				break;
			}
		}

		Notify();
	}

	public void Load(string path, string? legacyPath = null, string? workspaceFolder = null) {
		_path = path;

		bool migrate = !File.Exists(path) && legacyPath is not null && File.Exists(legacyPath);
		string source = migrate ? legacyPath! : path;

		if (!File.Exists(source)) return;

		Read(source, migrate ? workspaceFolder : null);

		if (migrate) Save();
	}

	private void Read(string path, string? within) {
		try {
			if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root) return;

			lock (_sync) {
				_source.Clear();
				_functions.Clear();

				Activated = root["activated"]?.GetValue<bool>() ?? true;

				if (root["source"] is JsonArray source) {
					foreach (JsonNode? entry in source) {
						if (entry?["path"]?.GetValue<string>() is not { } file) continue;

						file = Forge.Core.PathKey.Normalize(file);

						if (within is { Length: > 0 } && !file.StartsWith(within.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;

						int line = entry["line"]?.GetValue<int>() ?? 1;

						if (_source.Exists(existing => existing.Line == line && Same(existing.Path, file))) continue;

						_source.Add(new SourceBreakpoint(file,
							line,
							entry["condition"]?.GetValue<string>(),
							entry["hitCondition"]?.GetValue<string>(),
							entry["logMessage"]?.GetValue<string>(),
							entry["enabled"]?.GetValue<bool>() ?? true,
							Enum.TryParse(entry["profile"]?.GetValue<string>(), true, out ProfilePoint profile) ? profile : ProfilePoint.None));
					}
				}

				if (root["functions"] is JsonArray functions) {
					foreach (JsonNode? entry in functions) {
						if (entry?["name"]?.GetValue<string>() is not { } name) continue;

						_functions.Add(new FunctionBreakpoint(name,
							entry["condition"]?.GetValue<string>(),
							entry["hitCondition"]?.GetValue<string>(),
							entry["enabled"]?.GetValue<bool>() ?? true));
					}
				}
			}
		}
		catch (Exception exception) when (exception is JsonException or IOException
			or UnauthorizedAccessException) {
		}
	}

	public void Save() {
		if (_path is not { Length: > 0 } path) return;

		JsonArray source = [];
		JsonArray functions = [];

		lock (_sync) {
			foreach (SourceBreakpoint breakpoint in _source) {
				source.Push(new JsonObject {
					["path"] = breakpoint.Path,
					["line"] = breakpoint.Line,
					["condition"] = breakpoint.Condition,
					["hitCondition"] = breakpoint.HitCondition,
					["logMessage"] = breakpoint.LogMessage,
					["enabled"] = breakpoint.Enabled,
					["profile"] = breakpoint.Profile == ProfilePoint.None ? null : breakpoint.Profile.ToString().ToLowerInvariant(),
				});
			}

			foreach (FunctionBreakpoint breakpoint in _functions) {
				functions.Push(new JsonObject {
					["name"] = breakpoint.Name,
					["condition"] = breakpoint.Condition,
					["hitCondition"] = breakpoint.HitCondition,
					["enabled"] = breakpoint.Enabled,
				});
			}
		}

		JsonObject root = new() {
			["activated"] = Activated,
			["source"] = source,
			["functions"] = functions,
		};

		try {
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
		}
	}

	private int IndexOf(string path, int line) {
		for (int i = 0; i < _source.Count; i++) {
			if (!Same(_source[i].Path, path)) continue;

			if (_source[i].Line == line || _source[i].EffectiveLine == line) return i;
		}

		return -1;
	}

	private static bool Same(string left, string right) =>
		string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

	private void Notify() {
		Save();
		Changed?.Invoke();
	}
}
