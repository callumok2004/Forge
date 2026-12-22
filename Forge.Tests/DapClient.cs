using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Forge.Tests;

internal sealed class DapClient : IAsyncDisposable
{
	private readonly Process _process;
	private readonly Stream _input;
	private readonly Stream _output;
	private readonly Dictionary<int, int> _breakpointLines = [];
	private readonly Queue<JsonNode> _pending = [];
	private int _seq;

	public DapClient(string adapter) {
		_process = Process.Start(new ProcessStartInfo(adapter, "--interpreter=vscode") { RedirectStandardInput = true, RedirectStandardOutput = true })!;
		_input = _process.StandardInput.BaseStream;
		_output = _process.StandardOutput.BaseStream;
	}

	public int LastBreakpointLine(int id) => _breakpointLines.GetValueOrDefault(id);

	public async Task<int> SendAsync(string command, JsonObject arguments) {
		int seq = ++_seq;
		byte[] body = Encoding.UTF8.GetBytes(new JsonObject { ["seq"] = seq, ["type"] = "request", ["command"] = command, ["arguments"] = arguments }.ToJsonString());
		await _input.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
		await _input.WriteAsync(body);
		await _input.FlushAsync();
		return seq;
	}

	public async Task<JsonNode> RequestAsync(string command, JsonObject arguments) {
		int seq = await SendAsync(command, arguments);

		while (true) {
			JsonNode message = await ReadAsync();

			if (message["type"]!.GetValue<string>() == "response" && message["request_seq"]!.GetValue<int>() == seq) return message;

			_pending.Enqueue(message);
		}
	}

	public async Task<JsonNode?> EventAsync(params string[] names) {
		using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));

		while (true) {
			JsonNode message = _pending.Count > 0 ? _pending.Dequeue() : await ReadAsync().WaitAsync(timeout.Token);

			if (message["type"]!.GetValue<string>() == "event" && names.Contains(message["event"]!.GetValue<string>())) return message;
		}
	}

	private async Task<JsonNode> ReadAsync() {
		StringBuilder header = new();

		while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
			int value = _output.ReadByte();

			if (value < 0) throw new EndOfStreamException();

			header.Append((char)value);
		}

		int length = int.Parse(header.ToString().Split("Content-Length:")[1].Split("\r\n")[0].Trim());
		byte[] body = new byte[length];
		await _output.ReadExactlyAsync(body);
		JsonNode message = JsonNode.Parse(body)!;

		if (message["event"]?.GetValue<string>() == "breakpoint" && message["body"]!["breakpoint"] is { } breakpoint && breakpoint["line"] is { } line) _breakpointLines[breakpoint["id"]!.GetValue<int>()] = line.GetValue<int>();

		return message;
	}

	public async ValueTask DisposeAsync() {
		try {
			_process.Kill(true);
			await _process.WaitForExitAsync();
		}
		catch (InvalidOperationException) {
		}

		_process.Dispose();
	}
}
