using System.Globalization;
using System.Text;

using Forge.Common.Editor;
using Forge.Extensions.Dotnet.Server.Features;
using Forge.Theming;

namespace Forge.Extensions.Dotnet.Language;

public sealed class AllocationHints(AllocationRequests requests, DotnetSettings settings, Action changed)
{
	private const int EditDelayMilliseconds = 400;
	private const float LoopAlpha = 0.65f;

	private readonly Lock _gate = new();

	private string? _path;
	private int _version = -1;
	private int _lines;
	private Dictionary<int, LineHint>? _hints;
	private CancellationTokenSource? _running;
	private (string Path, int Version, int Lines) _pending;

	public int Version { get; private set; }

	public void Refresh() {
		lock (_gate) {
			_version = -1;
			_pending = default;
		}

		Version++;
		changed();
	}

	public IReadOnlyDictionary<int, LineHint>? Hints(string path, int version, Func<string?> text) {
		if (!settings.AllocationHints) return null;

		lock (_gate) {
			bool same = string.Equals(_path, path, StringComparison.OrdinalIgnoreCase);

			if (same && _version == version) return _hints;

			if (_pending.Path != path || _pending.Version != version) {
				_running?.Cancel();
				_running = new CancellationTokenSource();
				_pending = (path, version, text().AsSpan().Count('\n'));
				_ = ComputeAsync(_pending, same && _version >= 0 ? EditDelayMilliseconds : 0, _running.Token);
			}

			return same && _lines == _pending.Lines ? _hints : null;
		}
	}

	private async Task ComputeAsync((string Path, int Version, int Lines) target, int delay, CancellationToken cancellation) {
		try {
			await Task.Delay(delay, cancellation).ConfigureAwait(false);

			if (await requests.RequestAsync(target.Path).ConfigureAwait(false) is not { } found) return;

			Dictionary<int, LineHint> hints = Build(found);

			lock (_gate) {
				if (_pending != target) return;

				(_path, _version, _lines) = target;
				_hints = hints;
			}

			Version++;
			changed();
		}
		catch (Exception exception) when (exception is OperationCanceledException or IOException or InvalidOperationException) {
		}
	}

	public static Dictionary<int, LineHint> Build(IReadOnlyList<HiddenAllocation> found) {
		Dictionary<int, LineHint> hints = [];

		foreach (IGrouping<int, HiddenAllocation> line in found.GroupBy(static allocation => allocation.Line)) {
			StringBuilder text = new("allocates ");
			int bytes = line.Sum(static allocation => allocation.Bytes ?? 0);

			if (bytes > 0) {
				if (line.Any(static allocation => allocation.Kind == "closure")) text.Append('~');

				text.Append(bytes.ToString("N0", CultureInfo.InvariantCulture));

				if (line.Any(static allocation => allocation.Bytes is null)) text.Append('+');

				text.Append(" B: ");
			}

			int start = text.Length;

			foreach (IGrouping<string, HiddenAllocation> kind in line.GroupBy(static allocation => allocation.Kind)) {
				if (text.Length > start) text.Append(", ");

				string details = string.Join(", ", kind.Select(static allocation => allocation.Detail).Where(static detail => detail is { Length: > 0 }).Distinct());
				text.Append(Describe(kind.Key, details));
			}

			bool loop = line.Any(static allocation => allocation.InLoop);

			if (loop) text.Append(", every loop");
			if (line.Any(static allocation => allocation.Fixable)) text.Append(" (Ctrl+. to fix)");

			hints[line.Key] = new LineHint(text.ToString(), false, loop ? Theme.WarningForeground.WithAlpha(LoopAlpha) : null);
		}

		return hints;
	}

	private static string Describe(string kind, string details) => kind switch {
		"boxing" => $"a box for {details}",
		"closure" => $"a closure over {details}",
		"delegate" => "a delegate",
		"enumerator" => "an enumerator",
		"params array" => "a params array",
		"string" => "a string (2 B/char)",
		"LINQ" => $"in LINQ {details}",
		_ => kind,
	};
}
