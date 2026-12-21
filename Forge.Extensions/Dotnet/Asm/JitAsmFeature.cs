using Forge.Common.Commands;
using Forge.Common.UI;
using Forge.Extensions.Dotnet.Solution;

namespace Forge.Extensions.Dotnet.Asm;

public sealed class JitAsmFeature(JitDisassembler disassembler)
{
	private const string PaneId = "dotnet.jitAsm";
	private const int SaveDelayMilliseconds = 300;

	private IWorkbenchViews? _views;
	private ICommandHost? _host;
	private CancellationTokenSource? _running;
	private JitAsmPane? _pane;
	private string? _path;
	private int _line;
	private bool _lower;

	public void Attach(IWorkbenchViews views) => _views = views;

	public void Register(ICommandRegistry commands) {
		commands.Register(new Command("dotnet.showJitAssembly", "Show JIT Assembly", ".NET", host => Show(host, lower: false)));
		commands.Register(new Command("dotnet.showLoweredCSharp", "Show Lowered C#", ".NET", host => Show(host, lower: true)));
	}

	public void Observe(ICommandHost host) {
		host.ObserveDocuments((kind, path, _) => {
			if (kind != DocumentEvent.Saved || _pane is null || _path is null || !ProjectDiscovery.IsSource(path)) return;
			if (!string.Equals(ProjectDiscovery.ProjectOf(path), ProjectDiscovery.ProjectOf(_path), StringComparison.OrdinalIgnoreCase)) return;

			if (string.Equals(path, _path, StringComparison.OrdinalIgnoreCase) && string.Equals(host.GetActiveFilePath(), _path, StringComparison.OrdinalIgnoreCase)) _line = host.GetCaretLine();

			Start(SaveDelayMilliseconds);
		});
	}

	private void Show(ICommandHost host, bool lower) {
		if (host.GetActiveFilePath() is not { } path || !ProjectDiscovery.IsSource(path)) {
			host.ShowMessage(MessageSeverity.Info, "Put the caret in a C# method first.", []);
			return;
		}

		if (_views is null) return;

		_host = host;
		_path = path;
		_line = host.GetCaretLine();
		_lower = lower;
		_pane = _views.OpenEditor(PaneId, () => new JitAsmPane(line => host.GoTo(_path!, line, 1), Select, () => Start(0), Close), preserveFocus: true, beside: true);
		_pane.ShowLowered = lower;
		Start(0);
	}

	private void Select(bool lower) {
		if (_lower == lower) return;

		_lower = lower;
		Start(0);
	}

	private void Close() {
		_running?.Cancel();
		_pane = null;
	}

	private void Start(int delay) {
		if (_path is not { } path || _views is not { } views || _pane is not { } pane) return;

		_running?.Cancel();
		CancellationTokenSource running = _running = new CancellationTokenSource();
		int line = _line;
		bool lower = _lower;
		views.Post(() => pane.SetBusy(path));

		_ = Task.Run(async () => {
			try {
				await Task.Delay(delay, running.Token).ConfigureAwait(false);

				AsmResult result = ProjectDiscovery.ProjectOf(path) is { } project ? await disassembler.RunAsync(project, path, line, lower, running.Token).ConfigureAwait(false) : new AsmResult([], "This file is not part of a project.");
				string[] lines = result.Error is null ? await File.ReadAllLinesAsync(path, running.Token).ConfigureAwait(false) : [];

				if (running.IsCancellationRequested) return;

				views.Post(() => {
					pane.SetResult(result, number => (uint)(number - 1) < (uint)lines.Length ? lines[number - 1].Trim() : string.Empty);
					_host?.Refresh();
				});
			}
			catch (OperationCanceledException) {
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				views.Post(() => pane.SetResult(new AsmResult([], exception.Message), static _ => string.Empty));
			}
		});
	}
}
