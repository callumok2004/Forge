using System.Text.Json.Nodes;

using Forge.Common.Commands;
using Forge.Core;

namespace Forge.Extensions.Dotnet.Server.Features;

public sealed class DiagnosticRequests(RoslynLanguageClient client)
{
	private const string CompilerErrors = "DocumentCompilerSemantic";

	private static readonly string[] Categories = ["syntax", CompilerErrors, "DocumentAnalyzerSyntax", "DocumentAnalyzerSemantic", "NonLocal", "enc"];

	private sealed record Report(string? ResultId, List<ServerDiagnostic> Items, string? Text);

	private readonly Dictionary<string, Dictionary<(string Context, string Category), Report>> _reports = [with(StringComparer.OrdinalIgnoreCase)];
	private readonly Dictionary<string, Report> _published = [with(StringComparer.OrdinalIgnoreCase)];
	private readonly Dictionary<string, CancellationTokenSource> _inflight = [with(StringComparer.OrdinalIgnoreCase)];
	private readonly Dictionary<string, (string Uri, JsonNode? Context, string ResultId)> _workspaceResultIds = [with(StringComparer.Ordinal)];
	private readonly Dictionary<string, Dictionary<string, List<ServerDiagnostic>>> _workspaceItems = [with(StringComparer.Ordinal)];
	private readonly Lock _sync = new();

	private CancellationTokenSource? _workspace;
	private string? _workspaceToken;
	private int _workspaceRequests;

	public event Action<string, IReadOnlyList<ServerDiagnostic>>? Published;

	public event Action<string, IReadOnlyList<ServerDiagnostic>>? WorkspacePublished;

	public event Action? WorkspaceReset;

	public void StartWorkspace() {
		CancellationTokenSource next = new();
		CancellationTokenSource? previous;

		lock (_sync) {
			previous = _workspace;
			_workspace = next;
			_workspaceResultIds.Clear();
			_workspaceItems.Clear();
		}

		previous?.Cancel();
		WorkspaceReset?.Invoke();
		_ = Task.Run(() => WorkspaceLoopAsync(next.Token));
	}

	public void StopWorkspace() {
		lock (_sync) {
			_workspace?.Cancel();
			_workspace = null;
			_workspaceResultIds.Clear();
			_workspaceItems.Clear();
		}

		WorkspaceReset?.Invoke();
	}

	internal bool OnProgress(JsonNode? parameters) {
		if (parameters?["token"]?.GetValue<string>() is not { } token) return false;

		lock (_sync) {
			if (token != _workspaceToken) return token.StartsWith("forge/workspaceDiagnostic/", StringComparison.Ordinal);
		}

		if (parameters["value"]?["items"] is JsonArray reports) Apply(reports);

		return true;
	}

	private void Apply(JsonArray reports) {
		foreach (JsonNode? report in reports) {
			if (report?["uri"]?.GetValue<string>() is not { } uri || SourceGeneratedDocuments.IsGenerated(uri)) continue;

			string? resultId = report["resultId"]?.GetValue<string>();
			JsonNode? context = report["_vs_projectContext"];
			string contextId = context?["_vs_id"]?.GetValue<string>() ?? string.Empty;
			string key = $"{uri}|{contextId}";

			lock (_sync) {
				if (resultId is null) _workspaceResultIds.Remove(key);
				else _workspaceResultIds[key] = (uri, context?.DeepClone(), resultId);
			}

			if (report["kind"]?.GetValue<string>() == "unchanged") continue;

			string path = RoslynLanguageClient.FromUri(uri);
			List<ServerDiagnostic> items = report["items"] is JsonArray array ? Read(path, array) : [];
			List<ServerDiagnostic> merged;

			lock (_sync) {
				if (!_workspaceItems.TryGetValue(uri, out Dictionary<string, List<ServerDiagnostic>>? byContext)) _workspaceItems[uri] = byContext = [with(StringComparer.Ordinal)];

				if (resultId is null && items.Count == 0) byContext.Remove(contextId);
				else byContext[contextId] = items;

				if (byContext.Count == 0) _workspaceItems.Remove(uri);

				merged = Union(byContext.Values);
			}

			WorkspacePublished?.Invoke(path, merged);
		}
	}

	internal static List<ServerDiagnostic> Union(IEnumerable<IReadOnlyList<ServerDiagnostic>> reports) {
		List<ServerDiagnostic> merged = [];
		HashSet<(int, int, int, int, string?, string, DiagnosticSeverity)> seen = [];

		foreach (IReadOnlyList<ServerDiagnostic> report in reports) {
			foreach (ServerDiagnostic diagnostic in report) {
				if (seen.Add((diagnostic.Line, diagnostic.Column, diagnostic.EndLine, diagnostic.EndColumn, diagnostic.Code, diagnostic.Message, diagnostic.Severity))) merged.Add(diagnostic);
			}
		}

		return merged;
	}

	public async Task<IReadOnlySet<string>> BuildOnlyIdsAsync() {
		JsonNode? result = await client.RequestAsync("workspace/buildOnlyDiagnosticIds", new JsonObject(), CancellationToken.None).ConfigureAwait(false);
		HashSet<string> ids = [with(StringComparer.OrdinalIgnoreCase)];

		foreach (JsonNode? id in result?["ids"] as JsonArray ?? []) {
			if (id?.GetValue<string>() is { } value) ids.Add(value);
		}

		return ids;
	}

	private async Task WorkspaceLoopAsync(CancellationToken cancellation) {
		while (!cancellation.IsCancellationRequested) {
			JsonArray previous = [];

			lock (_sync) {
				foreach ((string uri, JsonNode? context, string id) in _workspaceResultIds.Values) {
					JsonObject entry = new() { ["uri"] = uri, ["value"] = id };

					if (context is not null) entry["_vs_projectContext"] = context.DeepClone();

					previous.Push(entry);
				}
			}

			string token = $"forge/workspaceDiagnostic/{Interlocked.Increment(ref _workspaceRequests)}";

			lock (_sync) _workspaceToken = token;

			JsonNode? result = await client.RequestAsync("workspace/diagnostic", new JsonObject { ["previousResultIds"] = previous, ["partialResultToken"] = token }, cancellation).ConfigureAwait(false);

			if (cancellation.IsCancellationRequested) return;

			if (result?["items"] is not JsonArray reports) {
				try {
					await Task.Delay(2000, cancellation).ConfigureAwait(false);
				}
				catch (OperationCanceledException) {
					return;
				}

				continue;
			}

			Apply(reports);
		}
	}

	public Func<ProjectContext, Task<IReadOnlySet<string>>>? DefinesFor { get; set; }

	private readonly record struct Target(ProjectContext? Context, IReadOnlySet<string>? Defines)
	{
		public string Id => Context?.Id ?? string.Empty;
	}

	public async Task PullAsync(string path) {
		if (!client.Documents.IsOpen(path)) return;

		CancellationTokenSource current = new();

		lock (_sync) {
			if (_inflight.Remove(path, out CancellationTokenSource? superseded)) superseded.Cancel();

			_inflight[path] = current;
		}

		try {
			Target[] targets = await TargetsAsync(path).ConfigureAwait(false);

			await Task.WhenAll(targets.SelectMany(target => Categories.Select(category => PullAsync(path, targets, target, category, current.Token)))).ConfigureAwait(false);
		}
		finally {
			lock (_sync) {
				if (_inflight.TryGetValue(path, out CancellationTokenSource? active) && active == current) _inflight.Remove(path);
			}

			current.Dispose();
		}
	}

	private async Task<Target[]> TargetsAsync(string path) {
		if (DefinesFor is not { } definesFor || client.Contexts.For(path) is not { } contexts) return [default];

		ProjectContext[] loaded = [.. contexts.All.Where(static context => !context.IsMiscellaneous)];

		return loaded.Length < 2 ? [default] : await Task.WhenAll(loaded.Select(async context => new Target(context, await definesFor(context).ConfigureAwait(false)))).ConfigureAwait(false);
	}

	private async Task PullAsync(string path, Target[] targets, Target target, string category, CancellationToken cancellation) {
		(string, string) key = (target.Id, category);
		string? text = client.Documents.Text(path);
		Report? previous;

		lock (_sync) previous = _reports.GetValueOrDefault(path)?.GetValueOrDefault(key);

		JsonObject parameters = new() {
			["textDocument"] = target.Context is { } context ? client.Contexts.Identifier(path, context) : client.Contexts.Identifier(path),
			["identifier"] = category,
		};

		if (previous?.ResultId is { } resultId) parameters["previousResultId"] = resultId;

		JsonNode? result = await client.RequestAsync("textDocument/diagnostic", parameters, cancellation).ConfigureAwait(false);

		if (result is null) return;

		bool unchanged = result["kind"]?.GetValue<string>() == "unchanged";

		if (unchanged ? previous is null : result["items"] is not JsonArray) return;

		Report report = unchanged ? previous! with { Text = text } : new Report(result["resultId"]?.GetValue<string>(), Read(path, result["items"]!.AsArray()), text);

		lock (_sync) {
			if (cancellation.IsCancellationRequested) return;

			if (!_reports.TryGetValue(path, out Dictionary<(string, string), Report>? reports)) _reports[path] = reports = [];

			reports[key] = report;
		}

		Publish(path, targets);
	}

	private void Publish(string path, Target[] targets) {
		string? text = client.Documents.Text(path);

		if (text is null) return;

		lock (_sync) {
			if (!_reports.TryGetValue(path, out Dictionary<(string, string), Report>? reports) || !targets.All(target => reports.ContainsKey((target.Id, CompilerErrors)))) return;

			List<ServerDiagnostic> merged = Merge(targets, reports, text, client.Contexts.For(path)?.Current?.Id);

			if (_published.TryGetValue(path, out Report? last) && last.Text == text && last.Items.SequenceEqual(merged)) return;

			_published[path] = new Report(null, merged, text);
			Published?.Invoke(path, merged);
		}
	}

	private static List<ServerDiagnostic> Merge(Target[] targets, Dictionary<(string, string), Report> reports, string text, string? selected) {
		List<ServerDiagnostic> merged = [];
		HashSet<ServerDiagnostic> seen = [];

		foreach (Target target in targets) {
			bool[]? active = target.Defines is { Count: > 0 } defines ? Language.Preprocessor.ActiveLines(text, defines) : null;

			foreach (string category in Categories) {
				if (!reports.TryGetValue((target.Id, category), out Report? report)) continue;

				foreach (ServerDiagnostic item in TextShift.Apply(report.Items, report.Text, text)) {
					bool compiled = targets.Length == 1 || (active is null ? target.Id == selected : (uint)(item.Line - 1) >= (uint)active.Length || active[item.Line - 1]);

					if (compiled && (targets.Length == 1 || seen.Add(item))) merged.Add(item);
				}
			}
		}

		return merged;
	}

	internal void Forget(string path) {
		lock (_sync) {
			_reports.Remove(path);
			_published.Remove(path);

			if (_inflight.Remove(path, out CancellationTokenSource? pending)) pending.Cancel();
		}
	}

	internal void OnPublished(JsonNode? parameters) {
		if (parameters?["uri"]?.GetValue<string>() is not { } uri || SourceGeneratedDocuments.IsGenerated(uri) || parameters["diagnostics"] is not JsonArray diagnostics) return;

		string path = RoslynLanguageClient.FromUri(uri);
		Published?.Invoke(path, Read(path, diagnostics));
	}

	private static List<ServerDiagnostic> Read(string path, JsonArray diagnostics) {
		List<ServerDiagnostic> results = [with(diagnostics.Count)];

		foreach (JsonNode? entry in diagnostics) {
			if (entry?["range"]?["start"] is not { } start) continue;

			int severity = entry["severity"]?.GetValue<int>() ?? 1;

			if (severity > 3) continue;

			string message = entry["message"]?.GetValue<string>() ?? string.Empty;
			string? code = entry["code"]?.ToString();

			results.Add(new ServerDiagnostic(path, LspJson.Line(start), LspJson.Column(start), message, severity switch { 1 => DiagnosticSeverity.Error, 2 => DiagnosticSeverity.Warning, _ => DiagnosticSeverity.Info }, code is { Length: > 0 } ? code : null, LspJson.Line(entry["range"]?["end"]), LspJson.Column(entry["range"]?["end"]), entry["codeDescription"]?["href"]?.GetValue<string>()));
		}

		return results;
	}
}
