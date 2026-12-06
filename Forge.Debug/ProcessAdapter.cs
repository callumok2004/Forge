using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Forge.Terminal;

namespace Forge.Debug;

public sealed class ProcessAdapter
{
	public const string Type = "process";

	private readonly Stream _input;
	private readonly Stream _output;
	private readonly Lock _write = new();

	private const int Columns = 400;
	private const int Rows = 50;

	private ConPtyHost? _host;
	private IDisposable? _debugOutput;
	private SourceConsole? _source;
	private int? _processId;
	private int _seq;
	private int _terminated;

	private ProcessAdapter(Stream input, Stream output) {
		_input = input;
		_output = output;
	}

	public static bool Handles(string type) => type.Equals(Type, StringComparison.OrdinalIgnoreCase);

	public static DapConnection Connect() {
		AnonymousPipeServerStream toAdapter = new(PipeDirection.Out);
		AnonymousPipeClientStream adapterInput = new(PipeDirection.In, toAdapter.ClientSafePipeHandle);
		AnonymousPipeServerStream toClient = new(PipeDirection.Out);
		AnonymousPipeClientStream clientInput = new(PipeDirection.In, toClient.ClientSafePipeHandle);

		ProcessAdapter adapter = new(adapterInput, toClient);

		new Thread(adapter.ReadLoop) { IsBackground = true, Name = "Forge process adapter" }.Start();

		return new DapConnection(clientInput, toAdapter);
	}

	private void ReadLoop() {
		try {
			while (ReadMessage() is { } message) Handle(message);
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException) {
		}

		Kill();
	}

	private JsonObject? ReadMessage() {
		int length = -1;
		StringBuilder line = new();

		while (true) {
			int value = _input.ReadByte();

			if (value < 0) return null;

			if (value != '\n') {
				if (value != '\r') line.Append((char)value);

				continue;
			}

			if (line.Length == 0) break;

			const string header = "Content-Length:";

			if (line.ToString() is { } text && text.StartsWith(header, StringComparison.OrdinalIgnoreCase) && int.TryParse(text.AsSpan(header.Length).Trim(), out int parsed)) length = parsed;

			line.Clear();
		}

		if (length < 0) return null;

		byte[] body = new byte[length];

		_input.ReadExactly(body);

		try {
			return JsonNode.Parse(body) as JsonObject;
		}
		catch (JsonException) {
			return [];
		}
	}

	private void Handle(JsonObject request) {
		if (request["type"]?.GetValue<string>() != "request") return;

		JsonObject? arguments = request["arguments"] as JsonObject;

		switch (request["command"]?.GetValue<string>()) {
			case "initialize":
				Respond(request, new JsonObject { ["supportsConfigurationDoneRequest"] = true, ["supportsTerminateRequest"] = true });
				Event("initialized", null);
				break;

			case "launch":
				if (Launch(arguments) is { } error) {
					Respond(request, null, error);
					Terminated();
				}
				else {
					Respond(request, null);
				}

				break;

			case "attach":
				Respond(request, null, "Attaching is not supported for process launch configurations.");
				break;

			case "threads":
				Respond(request, new JsonObject { ["threads"] = new JsonArray() });
				break;

			case "evaluate":
				if (Send(arguments) is { } failure) Respond(request, null, failure);
				else Respond(request, new JsonObject { ["result"] = string.Empty, ["variablesReference"] = 0 });

				break;

			case "disconnect":
			case "terminate":
				Kill();
				Respond(request, null);
				Terminated();
				break;

			default:
				Respond(request, null);
				break;
		}
	}

	private string? Launch(JsonObject? arguments) {
		if (arguments?["program"]?.GetValue<string>() is not { Length: > 0 } program) return "The launch configuration has no \"program\".";

		string? cwd = arguments["cwd"]?.GetValue<string>();
		string directory = cwd is { Length: > 0 } ? Path.GetFullPath(cwd) : Path.GetDirectoryName(Path.GetFullPath(program)) ?? Environment.CurrentDirectory;

		StringBuilder command = new(Quote(Path.GetFullPath(program)));

		if (arguments["args"] is JsonArray args) {
			foreach (JsonNode? arg in args)
				if (arg?.GetValue<string>() is { } value) command.Append(' ').Append(Quote(value));
		}

		ConPtyHost host = new();
		string name = Path.GetFileName(program);
		string? follow = arguments["followProcess"]?.GetValue<string>();
		bool debugOutput = arguments["debugOutput"]?.GetValue<bool>() ?? false;
		bool sourceConsole = arguments["sourceConsole"]?.GetValue<bool>() ?? false;
		DateTime started = DateTime.Now.AddSeconds(-1);

		host.Output += text => Output("stdout", text);

		host.Exited += () => {
			if (Interlocked.CompareExchange(ref _host, null, host) == host) ThreadPool.QueueUserWorkItem(_ => host.Dispose());

			if (follow is { Length: > 0 }) return;

			Exited(name, host.ExitCode);
		};

		if (!host.Start(command.ToString(), directory, Columns, Rows)) {
			host.Dispose();
			return $"Could not start {program}: {new Win32Exception().Message}";
		}

		_host = host;

		if (follow is { Length: > 0 }) {
			Output("console", $"Waiting for {follow} to start...\n");
			_ = Task.Run(() => FollowAsync(follow, started, debugOutput, sourceConsole));
		}
		else {
			Attach(host.ProcessId, name, null, debugOutput, sourceConsole);
		}

		return null;
	}

	private async Task FollowAsync(string follow, DateTime started, bool debugOutput, bool sourceConsole) {
		string processName = Path.GetFileNameWithoutExtension(follow);

		for (int attempt = 0; attempt < 240 && Volatile.Read(ref _terminated) == 0; attempt++) {
			Process? found = null;

			foreach (Process candidate in Process.GetProcessesByName(processName)) {
				try {
					if (candidate.StartTime >= started && (found is null || candidate.StartTime < found.StartTime)) {
						found?.Dispose();
						found = candidate;
						continue;
					}
				}
				catch (Exception exception) when (exception is InvalidOperationException or Win32Exception) {
				}

				candidate.Dispose();
			}

			if (found is not null) {
				Attach(found.Id, follow, found, debugOutput, sourceConsole);
				return;
			}

			await Task.Delay(250).ConfigureAwait(false);
		}

		if (Volatile.Read(ref _terminated) != 0) return;

		Output("console", $"{follow} did not start within 60 seconds.\n");
		Terminated();
	}

	private void Attach(int processId, string name, Process? target, bool debugOutput, bool sourceConsole) {
		_processId = processId;

		Event("process", new JsonObject { ["name"] = name, ["systemProcessId"] = processId, ["isLocalProcess"] = true, ["startMethod"] = "launch" });

		if (debugOutput) _debugOutput = DebugOutputListener.Subscribe(processId, text => Output("console", text));

		if (sourceConsole) _source = new SourceConsole(processId, Output);

		if (target is null) return;

		Output("console", $"Following {name} (pid {processId}).\n");

		target.EnableRaisingEvents = true;
		target.Exited += (_, _) => {
			Exited(name, target.ExitCode);
			target.Dispose();
		};

		if (target.HasExited) Exited(name, target.ExitCode);
	}

	private void Exited(string name, int code) {
		if (Volatile.Read(ref _terminated) != 0) return;

		Output("console", $"{name} exited with code {code}.\n");
		Event("exited", new JsonObject { ["exitCode"] = code });
		Detach();
		Terminated();
	}

	private void Output(string category, string text) =>
		Event("output", new JsonObject { ["category"] = category, ["output"] = text });

	private void Detach() {
		Interlocked.Exchange(ref _debugOutput, null)?.Dispose();
		Interlocked.Exchange(ref _source, null)?.Dispose();
	}

	private static string Quote(string value) {
		if (value.Length > 0 && value.AsSpan().IndexOfAny(" \t\"") < 0) return value;

		StringBuilder quoted = new("\"");
		int slashes = 0;

		foreach (char c in value) {
			if (c == '\\') {
				slashes++;
				continue;
			}

			quoted.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
			slashes = 0;
		}

		return quoted.Append('\\', slashes * 2).Append('"').ToString();
	}

	private string? Send(JsonObject? arguments) {
		if (arguments?["context"]?.GetValue<string>() is not "repl") return "Expressions are not available for process launch configurations.";

		string expression = arguments["expression"]?.GetValue<string>() ?? string.Empty;

		if (_source is { } source) return source.Send(expression) ? null : "The game window was not found.";

		if (_host is not { IsRunning: true } host) return "The process is not running.";

		host.Write(expression);
		host.Write("\r");
		return null;
	}

	private void Kill() {
		Detach();

		if (_processId is int processId) {
			try {
				using Process process = Process.GetProcessById(processId);

				process.Kill(entireProcessTree: true);
			}
			catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception) {
			}
		}

		Interlocked.Exchange(ref _host, null)?.Dispose();
	}

	private void Terminated() {
		if (Interlocked.Exchange(ref _terminated, 1) == 0) Event("terminated", null);
	}

	private void Respond(JsonObject request, JsonNode? body, string? error = null) {
		JsonObject message = new() {
			["type"] = "response",
			["request_seq"] = request["seq"]?.GetValue<int>() ?? 0,
			["command"] = request["command"]?.GetValue<string>(),
			["success"] = error is null,
		};

		if (error is not null) message["message"] = error;

		if (body is not null) message["body"] = body;

		Write(message);
	}

	private void Event(string name, JsonNode? body) {
		JsonObject message = new() { ["type"] = "event", ["event"] = name };

		if (body is not null) message["body"] = body;

		Write(message);
	}

	private void Write(JsonObject message) {
		lock (_write) {
			message["seq"] = ++_seq;

			byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());

			try {
				_output.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
				_output.Write(body);
				_output.Flush();
			}
			catch (Exception exception) when (exception is IOException or ObjectDisposedException) {
			}
		}
	}
}
