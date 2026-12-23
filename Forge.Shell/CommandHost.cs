using Forge.Core;
using Forge.Common.Editor;
using Forge.Common.Commands;
using Forge.Common.Render;
using Forge.Editor;
using Forge.Language;
using Forge.Syntax;
using Forge.Workspace;

namespace Forge.Shell;

public sealed class CommandHost(Workbench workbench, Action refresh) : ICommandHost
{
	public string? GetWorkspacePath() => workbench.RootPath;

	public string? GetActiveFilePath() => workbench.ActiveDocument?.Path;

	public int GetCaretLine() => (workbench.ActiveView?.CaretLine ?? 0) + 1;

	public int GetCaretColumn() => workbench.ActiveView is { } view ? view.VisualColumnAt(view.CaretLine, view.CaretOffset) + 1 : 0;

	public int GetLineCount() => workbench.ActiveView?.Snapshot.LineCount ?? 0;

	public int GetErrorCount() => workbench.StatusBar.Errors;

	public string? GetBranchName() => workbench.BranchName;

	public string? GetRemoteUrl() => workbench.TitleBar.RemoteOwner is { } owner && workbench.TitleBar.RemoteRepository is { } repository
		? $"https://github.com/{owner}/{repository}"
		: null;

	public void Log(string line) => workbench.Panel.Output.Append(line);

	public IOutputChannel Channel(string name) => workbench.Panel.Channel(name);

	public void ShowOutput(IOutputChannel channel) {
		workbench.Panel.Show(PanelView.Output);
		workbench.Panel.ActivateChannel(Channels.All().ToList().IndexOf(channel));
	}

	public void Refresh() => refresh();

	public void OpenFile(string path) => workbench.OpenFile(path);

	public void GoTo(string path, int line, int column) => workbench.GoTo(path, line, column);

	public void SetSemanticTokens(string path, IReadOnlyList<SemanticToken> tokens) => workbench.SetSemanticTokens(path, tokens);

	public void ShowReferences(string title, IReadOnlyList<HostLocation> locations) => workbench.Panel.SetReferences(title, locations);

	public bool EditActiveDocument(Func<string, string?> transform) => workbench.EditActiveDocument(transform);

	public string? GetDocumentText(string path) => workbench.FindDocument(PathKey.Normalize(path))?.Buffer.GetText();

	public (int TabSize, bool InsertSpaces)? GetIndentation(string path) => workbench.FindDocument(PathKey.Normalize(path)) is { } document && workbench.ViewsOf(document).FirstOrDefault() is { } view ? (view.TabWidth, view.InsertSpaces) : null;

	public Task<bool> ApplyWorkspaceEditAsync(WorkspaceEdit edit) {
		TaskCompletionSource<bool> applied = new(TaskCreationOptions.RunContinuationsAsynchronously);

		workbench.Post(() => {
			applied.TrySetResult(workbench.ApplyWorkspaceEdit(edit));
			refresh();
		});

		return applied.Task;
	}

	public void RunInTerminal(string name, string commandLine, string? workingDirectory,
		Action<string>? lines, Action<int>? finished) =>
		workbench.Panel.RunTask(name, commandLine, workingDirectory, lines, finished);

	public void ReportProblems(string owner, bool build, IReadOnlyList<Diagnostic> problems) =>
		workbench.Post(() => {
			workbench.Panel.SetProblems(owner, build, problems);
			refresh();
		});

	public void SetExplorerGroups(IReadOnlyList<Forge.Common.Workspace.ExplorerGroup>? groups) =>
		workbench.Post(() => workbench.Sidebar.Explorer.SetGroups(groups));

	public void SetStatusItem(string id, string icon, string text, string? commandId, bool rightAligned, int priority) =>
		workbench.Post(() => {
			workbench.StatusBar.SetItem(new StatusBar.Item(id, Enum.TryParse(icon, ignoreCase: true, out Codicon parsedIcon) ? parsedIcon : Codicon.Run, text, commandId, rightAligned, priority));
			refresh();
		});

	public void RemoveStatusItem(string id) => workbench.Post(() => {
		workbench.StatusBar.RemoveItem(id);
		refresh();
	});

	public void ObserveDocuments(Action<DocumentEvent, string, string?> observer) => workbench.ObserveDocuments(observer);

	public ILanguageFeatures? GetLanguageFeatures() => workbench.IntelliSense?.Features;

	public void SetLineHints(string owner, IReadOnlyDictionary<string, IReadOnlyDictionary<int, LineHint>>? byPath) => workbench.Post(() => {
		workbench.SetLineHints(owner, byPath);
		refresh();
	});

	public void ProvideLanguageFeatures(ILanguageFeatures features) => workbench.Post(() => {
		if (workbench.IntelliSense is { } intelliSense) intelliSense.Features = features;

		refresh();
	});

	public void ShowPanel(string view) {
		if (Enum.TryParse(view.Replace(" ", string.Empty), ignoreCase: true, out PanelView parsed))
			workbench.Panel.Show(parsed);
	}

	public void ShowCommandPalette() => workbench.QuickInput.Show(workbench.Palette);

	public void ShowQuickPick(string placeholder, IReadOnlyList<QuickPickItem> items, Action<int> picked) => workbench.Post(() => workbench.QuickInput.Show(new Commands.ListQuickPick(placeholder, items, picked)));

	public void ShowMessage(MessageSeverity severity, string message, IReadOnlyList<string> actions, Action<int>? chosen) => workbench.Post(() => workbench.Notifications.Show(severity, message, actions, chosen));
}
