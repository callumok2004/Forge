using Forge.Common.Commands;
using Forge.Text;

namespace Forge.Shell;

public sealed class SymbolRequests
{
	private const int DelayMilliseconds = 350;
	private const int RetryMilliseconds = 2000;
	private const int MaximumRetries = 15;

	private sealed record Result(object Owner, int Version, IReadOnlyList<DocumentSymbol> Symbols);

	private volatile Result? _result;
	private object? _owner;
	private ILanguageFeatures? _provider;
	private int _version = -1;
	private int _retries;
	private long _retryAt;

	public IReadOnlyList<DocumentSymbol> Tick(TextBuffer buffer, string? path, ILanguageFeatures? features, Action refresh) {
		ILanguageFeatures? provider = path is not null && features?.Handles(path) == true ? features : null;

		if (!ReferenceEquals(_owner, buffer) || !ReferenceEquals(_provider, provider)) {
			_owner = buffer;
			_provider = provider;
			_version = -1;
			_retries = 0;
			_result = null;
		}

		if (provider is null) return [];

		Result? result = _result;
		bool waiting = result is { Symbols.Count: 0 } && _retries < MaximumRetries && buffer.Length > 0;

		if (buffer.Version != _version || (waiting && Environment.TickCount64 >= _retryAt)) {
			bool first = _version < 0;
			int version = buffer.Version;

			if (version == _version) _retries++;

			_version = version;
			_retryAt = long.MaxValue;

			_ = Task.Run(async () => {
				if (!first) await Task.Delay(DelayMilliseconds).ConfigureAwait(false);
				if (_version != version || !ReferenceEquals(_owner, buffer)) return;

				IReadOnlyList<DocumentSymbol> symbols = [];

				try {
					symbols = await provider.DocumentSymbolsAsync(path!).ConfigureAwait(false);
				}
				catch (Exception exception) when (exception is InvalidOperationException or IOException or OperationCanceledException) {
				}

				if (_version != version || !ReferenceEquals(_owner, buffer)) return;

				_result = new Result(buffer, version, symbols);
				_retryAt = Environment.TickCount64 + RetryMilliseconds;
				refresh();
			});
		}

		return result is not null && ReferenceEquals(result.Owner, buffer) ? result.Symbols : [];
	}
}
