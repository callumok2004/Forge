using System.Text.Json;
using System.Text.Json.Nodes;
using Forge.Common.Commands;
using Forge.Common.Debug;
using Forge.Core;
using Forge.Extensions.Dotnet.Server;
using Forge.Extensions.Dotnet.Solution;

namespace Forge.Extensions.Dotnet.Debugger;

public sealed class HotReloadFeature(RoslynLanguageClient server, DotnetSettings settings, DotnetOutput output)
{
	private const string StatusId = "dotnet.hotReload";
	private const string StartMethod = "workspace/_roslyn_hotReloadStart";
	private const string EmitMethod = "workspace/_roslyn_hotReloadEmit";
	private const string CompleteMethod = "workspace/_roslyn_hotReloadComplete";
	private const string EndMethod = "workspace/_roslyn_hotReloadEnd";

	private static readonly TimeSpan StatusTime = TimeSpan.FromSeconds(4);

	private readonly SemaphoreSlim _gate = new(1);
	private ICommandHost _host = null!;
	private IDebug _debug = null!;
	private string? _sessionId;
	private string? _program;
	private string? _lastMessage;
	private bool _started;
	private int _pending;
	private int _status;

	public void Observe(ICommandHost host, IDebug debug) {
		_host = host;
		_debug = debug;

		debug.SessionStarted += id => Run(() => StartAsync(id));
		debug.SessionEnded += id => Run(() => EndAsync(id));
		server.ProjectsLoaded += () => Run(() => _sessionId is { } id && !_started ? BeginAsync(id) : Task.CompletedTask);

		host.ObserveDocuments((kind, path, text) => {
			if (kind != DocumentEvent.Saved || _sessionId is null || !ProjectDiscovery.IsSource(path)) return;

			if (text is not null) server.Documents.Change(path, text);
			if (Interlocked.Exchange(ref _pending, 1) == 0) Run(ApplyAsync);
		});
	}

	private void Run(Func<Task> action) => _ = Task.Run(async () => {
		await _gate.WaitAsync().ConfigureAwait(false);

		try {
			await action().ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or OperationCanceledException) {
			output.Log(_host, $"hot reload: {exception.Message}");
		}
		finally {
			_gate.Release();
		}
	});

	private Task StartAsync(string sessionId) {
		if (!settings.HotReload || _sessionId is not null || _debug.GetSessionConfiguration(sessionId) is not { Request: "launch", Raw: { } raw }) return Task.CompletedTask;
		if (raw["noDebug"] is JsonValue noDebug && noDebug.TryGetValue(out bool disabled) && disabled) return Task.CompletedTask;
		if (ProgramOf(raw) is not { } program) return Task.CompletedTask;

		_sessionId = sessionId;
		_program = program;
		_lastMessage = null;

		return BeginAsync(sessionId);
	}

	private async Task BeginAsync(string sessionId) {
		JsonArray capabilities = [];

		foreach (string capability in HotReloadCapabilities.For(_program!)) capabilities.Push(capability);

		JsonNode? result = await server.RequestAsync(StartMethod, new JsonObject { ["capabilities"] = capabilities, ["programs"] = new JsonArray(_program) }).ConfigureAwait(false);

		_started = result is JsonValue value && value.TryGetValue(out bool started) && started;

		if (_started && _sessionId != sessionId) await EndAsync(sessionId).ConfigureAwait(false);
	}

	private async Task EndAsync(string sessionId) {
		if (_sessionId != sessionId) return;

		_sessionId = null;
		_host.RemoveStatusItem(StatusId);

		if (!_started) return;

		_started = false;
		await server.RequestAsync(EndMethod, []).ConfigureAwait(false);
	}

	private async Task ApplyAsync() {
		Volatile.Write(ref _pending, 0);

		if (!_started || _sessionId is not { } sessionId) return;
		if (await server.RequestAsync(EmitMethod, []).ConfigureAwait(false) is not JsonObject result) return;

		string? status = result["status"]?.GetValue<string>();
		JsonArray updates = result["updates"] as JsonArray ?? [];
		JsonArray diagnostics = result["diagnostics"] as JsonArray ?? [];

		if (status == "blocked") {
			ShowStatus("Hot reload is waiting for errors to be fixed", "Warning", temporary: false);
			return;
		}

		if (updates.Count > 0) {
			string? error = await _debug.ApplyUpdatesAsync(sessionId, (JsonArray)updates.DeepClone()).ConfigureAwait(false);

			await server.RequestAsync(CompleteMethod, new JsonObject { ["applied"] = error is null }).ConfigureAwait(false);

			if (error is not null) {
				output.Log(_host, $"hot reload: {error}");
				OfferRestart(error);
				return;
			}
		}

		if (result["restartRequired"]?.GetValue<bool>() == true || Find(diagnostics, "restart") is not null) {
			OfferRestart(Find(diagnostics, "restart") ?? "The changes require restarting the application.");
			return;
		}

		_lastMessage = null;

		if (updates.Count > 0) ShowStatus("Hot reload applied", "Check", temporary: true);
		else if (Find(diagnostics, "warning") is { } warning) OfferRestart(warning);
		else _host.RemoveStatusItem(StatusId);
	}

	private void OfferRestart(string message) {
		ShowStatus("Restart to apply changes", "Refresh", temporary: false);

		if (_lastMessage == message) return;

		_lastMessage = message;
		_host.ShowMessage(MessageSeverity.Warning, message, ["Restart"], choice => {
			if (choice == 0) _debug.RestartSession();
		});
	}

	private void ShowStatus(string text, string icon, bool temporary) {
		int current = Interlocked.Increment(ref _status);

		_host.SetStatusItem(StatusId, icon, text, null);

		if (temporary) _ = HideAsync(current);
	}

	private async Task HideAsync(int status) {
		await Task.Delay(StatusTime).ConfigureAwait(false);

		if (Volatile.Read(ref _status) == status) _host.RemoveStatusItem(StatusId);
	}

	private static string? Find(JsonArray diagnostics, string severity) {
		foreach (JsonNode? diagnostic in diagnostics) {
			if (diagnostic?["severity"]?.GetValue<string>() == severity) return diagnostic["message"]?.GetValue<string>();
		}

		return null;
	}

	public static string? ProgramOf(JsonObject launch) {
		string? program = Text(launch["program"]);

		if (program is null) return null;

		if (Path.GetFileNameWithoutExtension(program.AsSpan()).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) {
			program = null;

			foreach (JsonNode? argument in launch["args"] as JsonArray ?? []) {
				if (Text(argument) is not { } candidate || !candidate.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;

				program = candidate;
				break;
			}
		}

		if (program is null) return null;

		return Path.IsPathFullyQualified(program) ? Path.GetFullPath(program) : Text(launch["cwd"]) is { } directory && Path.IsPathFullyQualified(directory) ? Path.GetFullPath(program, directory) : null;
	}

	private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) && text.Length > 0 ? text : null;
}
