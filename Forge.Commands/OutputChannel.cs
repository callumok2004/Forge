using System.Globalization;

using Forge.Common.Commands;

namespace Forge.Commands;

public sealed class OutputChannel(string name) : IOutputChannel
{
	private const int MaxLines = 10000;

	private readonly Lock _sync = new();

	private string[] _lines = new string[64];
	private int _head;
	private int _count;
	private long _start;

	private Action<IOutputChannel>? _appended;

	public string GetName() => name;

	public int GetCount() {
		lock (_sync) return _count;
	}

	public long GetStart() {
		lock (_sync) return _start;
	}

	public void OnAppended(Action<IOutputChannel> handler) {
		_appended -= handler;
		_appended += handler;
	}

	public void Append(string line) => Append(line, OutputLevel.Info);

	public void Append(string line, OutputLevel level) {
		string label = level switch {
			OutputLevel.Trace => "trace",
			OutputLevel.Debug => "debug",
			OutputLevel.Warning => "warning",
			OutputLevel.Error => "error",
			_ => "info",
		};

		Add(string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{label}] {line}"));
	}

	public void AppendRaw(string line) => Add(line);

	private void Add(string text) {
		lock (_sync) {
			if (!text.AsSpan().ContainsAny('\r', '\n')) Push(text);
			else foreach (ReadOnlySpan<char> part in text.AsSpan().EnumerateLines()) Push(new string(part));
		}

		_appended?.Invoke(this);
	}

	private void Push(string line) {
		if (_count == MaxLines) {
			_lines[_head] = line;
			_head = (_head + 1) % _lines.Length;
			_start++;
			return;
		}

		if (_count == _lines.Length) Array.Resize(ref _lines, Math.Min(MaxLines, _lines.Length * 2));

		_lines[_count++] = line;
	}

	public void Clear() {
		lock (_sync) {
			_start += _count;
			_lines = new string[64];
			_head = 0;
			_count = 0;
		}

		_appended?.Invoke(this);
	}

	public long Read(long from, List<string> into) {
		lock (_sync) {
			for (int i = (int)Math.Clamp(from - _start, 0, _count); i < _count; i++) into.Add(_lines[(_head + i) % _lines.Length]);

			return _start;
		}
	}

	public string ReadAll() {
		List<string> lines = [];
		Read(0, lines);
		return string.Join(Environment.NewLine, lines);
	}
}

public sealed class OutputChannels : IOutputChannels
{
	private readonly Lock _sync = new();

	private OutputChannel[] _channels = [];
	private Action? _added;

	public IReadOnlyList<IOutputChannel> All() => _channels;

	public void OnAdded(Action handler) => _added += handler;

	public IOutputChannel Get(string name) {
		foreach (OutputChannel existing in _channels) {
			if (existing.GetName() == name) return existing;
		}

		OutputChannel created;

		lock (_sync) {
			foreach (OutputChannel existing in _channels) {
				if (existing.GetName() == name) return existing;
			}

			created = new OutputChannel(name);
			_channels = [.. _channels, created];
		}

		_added?.Invoke();
		return created;
	}
}
