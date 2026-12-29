using Forge.Common.Commands;
using Forge.Common.Editor;
using Forge.Extensions.Dotnet.Layout;
using Forge.Extensions.Dotnet.Server;
using Forge.Extensions.Dotnet.Server.Features;
using Forge.Extensions.Dotnet.Solution;

namespace Forge.Extensions.Dotnet.Language;

public sealed class RoslynFeatures(RoslynLanguageClient server, DotnetSettings settings, CodeActionRunner actions, ICommandHost host, TypeLayoutFeature layout, AllocationHints allocations) : ILanguageFeatures
{
	public bool Handles(string path) => ProjectDiscovery.IsSource(path);

	public async Task<CompletionList> CompletionsAsync(string path, int line, int column, char trigger, CompletionTrigger kind) {
		ServerCompletionList list = await server.Completion.RequestAsync(path, line, column, trigger, (int)kind).ConfigureAwait(false);
		IReadOnlyList<ServerCompletion> items = list.Items;
		CompletionEntry[] entries = new CompletionEntry[items.Count];

		for (int i = 0; i < items.Count; i++) {
			ServerCompletion item = items[i];
			entries[i] = new CompletionEntry(item.Index, item.Label, item.LabelDetail, item.LabelDescription, item.InsertText, item.Detail, item.Kind, item.FilterText, item.Preselect, item.ReplaceLine, item.ReplaceStartColumn, item.ReplaceEndColumn);
		}

		return new CompletionList(entries, list.IsIncomplete);
	}

	public async Task<CompletionDetail?> ResolveCompletionAsync(int index) {
		if (await server.Completion.ResolveAsync(index).ConfigureAwait(false) is not { } detail) return null;

		HostTextEdit[] edits = new HostTextEdit[detail.AdditionalEdits.Count];

		for (int i = 0; i < edits.Length; i++) {
			ServerTextEdit edit = detail.AdditionalEdits[i];
			edits[i] = new HostTextEdit(edit.StartLine, edit.StartColumn, edit.EndLine, edit.EndColumn, edit.NewText);
		}

		return new CompletionDetail(detail.Detail, detail.Documentation, edits);
	}

	public async Task<SignatureHelp?> SignatureHelpAsync(string path, int line, int column, char trigger) {
		if (await server.Signatures.RequestAsync(path, line, column, trigger).ConfigureAwait(false) is not { } help) return null;

		ServerSignature active = help.Active;

		return new SignatureHelp(active.Label, active.Parameters, active.Documentation, help.ParameterIndex, help.ActiveIndex, help.Overloads.Count);
	}

	public async Task<int?> BreakpointLineAsync(string path, int line) {
		BreakableLine breakable = await server.Breakpoints.BreakableLineAsync(path, line).ConfigureAwait(false);

		return breakable.Valid ? breakable.Line : null;
	}

	public async Task<string?> HoverAsync(string path, int line, int column) {
		Task<string?> sizes = layout.HoverAsync(path, line, column);
		string? hover = await server.Hover.RequestAsync(path, line, column).ConfigureAwait(false);
		string? table = await sizes.ConfigureAwait(false);

		if (hover is not null && EnumValues.AppendToHover(hover, server.Documents.OpenPaths().Select(server.Documents.Text).OfType<string>()) is { } valued) hover = valued;

		return table is null ? hover : hover is { Length: > 0 } ? string.Concat(hover, Forge.Language.HoverMarkdown.RowSeparator, table) : table;
	}

	public Task<IReadOnlyList<WorkspaceSymbol>> WorkspaceSymbolsAsync(string query) => SymbolsAsync(server, query);

	public static async Task<IReadOnlyList<WorkspaceSymbol>> SymbolsAsync(RoslynLanguageClient server, string query) {
		IReadOnlyList<ServerWorkspaceSymbol> symbols = await server.Navigation.WorkspaceSymbolsAsync(query).ConfigureAwait(false);

		return [.. symbols.Select(static symbol => new WorkspaceSymbol(symbol.Name, symbol.Container, (SymbolKind)symbol.Kind, symbol.Path, symbol.Line, symbol.Column))];
	}

	public int LineHintsVersion => layout.Version + allocations.Version;

	private readonly EnumValues _enumValues = new();

	public IReadOnlyDictionary<int, LineHint>? LineHints(string path, int version) {
		IReadOnlyDictionary<int, LineHint>? sizes = layout.Hints(path, version);
		IReadOnlyDictionary<int, LineHint>? enums = _enumValues.Hints(path, version, () => host.GetDocumentText(path));
		IReadOnlyDictionary<int, LineHint>? hidden = allocations.Hints(path, version, () => host.GetDocumentText(path));

		if (ReferenceEquals(sizes, _mergedSizes) && ReferenceEquals(enums, _mergedEnums) && ReferenceEquals(hidden, _mergedHidden)) return _merged;

		(_mergedSizes, _mergedEnums, _mergedHidden) = (sizes, enums, hidden);
		_merged = Merge(Merge(sizes, enums), hidden);
		return _merged;
	}

	private static IReadOnlyDictionary<int, LineHint>? Merge(IReadOnlyDictionary<int, LineHint>? first, IReadOnlyDictionary<int, LineHint>? second) {
		if (first is not { Count: > 0 }) return second;
		if (second is not { Count: > 0 }) return first;

		Dictionary<int, LineHint> merged = new(first);

		foreach ((int line, LineHint hint) in second) merged.TryAdd(line, hint);

		return merged;
	}

	private IReadOnlyDictionary<int, LineHint>? _mergedSizes;
	private IReadOnlyDictionary<int, LineHint>? _mergedEnums;
	private IReadOnlyDictionary<int, LineHint>? _mergedHidden;
	private IReadOnlyDictionary<int, LineHint>? _merged;

	public async Task<IReadOnlyList<DocumentHighlight>> DocumentHighlightsAsync(string path, int line, int column) {
		IReadOnlyList<ServerHighlight> highlights = await server.Highlights.RequestAsync(path, line, column).ConfigureAwait(false);

		return [.. highlights.Select(static highlight => new DocumentHighlight(highlight.Line, highlight.StartColumn, highlight.EndLine, highlight.EndColumn, (DocumentHighlightKind)Math.Clamp(highlight.Kind, 1, 3)))];
	}

	public Task<IReadOnlyList<(int Start, int End, string? Kind)>> FoldingRangesAsync(string path) => server.Navigation.FoldingRangesAsync(path);

	public async Task<IReadOnlyList<DocumentSymbol>> DocumentSymbolsAsync(string path) {
		IReadOnlyList<ServerSymbol> symbols = await server.Navigation.DocumentSymbolsAsync(path).ConfigureAwait(false);

		return [.. symbols.Select(static symbol => new DocumentSymbol(symbol.Name, (SymbolKind)symbol.Kind, symbol.Depth, symbol.Line, symbol.Column, symbol.StartLine, symbol.StartColumn, symbol.EndLine, symbol.EndColumn))];
	}

	public async Task<DefinitionResult?> DefinitionAsync(string path, int line, int column) {
		Task<IReadOnlyList<ServerLocation>> pendingImplementations = settings.PreferImplementation ? server.Navigation.ImplementationsAsync(path, line, column) : Task.FromResult<IReadOnlyList<ServerLocation>>([]);
		IReadOnlyList<ServerLocation> definitions = await server.Navigation.DefinitionsAsync(path, line, column).ConfigureAwait(false);
		IReadOnlyList<ServerLocation> implementations = await pendingImplementations.ConfigureAwait(false);
		IReadOnlyList<ServerLocation> chosen = implementations.Count == 1 && !definitions.Any(definition => string.Equals(definition.Path, implementations[0].Path, StringComparison.OrdinalIgnoreCase) && definition.Line == implementations[0].Line && definition.Column == implementations[0].Column) ? implementations : definitions;

		return chosen.Count == 0 ? null : new DefinitionResult(0, 0, 0, Locations(chosen));
	}

	public async Task<IReadOnlyList<HostLocation>> ImplementationsAsync(string path, int line, int column) => Locations(await server.Navigation.ImplementationsAsync(path, line, column).ConfigureAwait(false));

	public async Task<IReadOnlyList<HostLocation>> ReferencesAsync(string path, int line, int column) => Locations(await server.Navigation.ReferencesAsync(path, line, column).ConfigureAwait(false));

	private static HostLocation[] Locations(IReadOnlyList<ServerLocation> found) => [.. found.Select(static location => new HostLocation(location.Path, location.Line, location.Column, location.EndLine, location.EndColumn, location.Preview))];

	public async Task<IReadOnlyList<CodeActionEntry>> CodeActionsAsync(string path, int startLine, int startColumn, int endLine, int endColumn, bool automatic) {
		IReadOnlyList<ServerCodeAction> found = await server.CodeActions.RequestAsync(path, startLine, startColumn, endLine, endColumn, automatic).ConfigureAwait(false);

		return [.. found.Select(static action => new CodeActionEntry(action.Index, action.Title, action.Kind, action.IsPreferred, action.DisabledReason))];
	}

	public Task ExecuteCodeActionAsync(int index) => actions.ExecuteAsync(host, index);

	public EvaluatableExpression? EvaluatableExpressionAt(string path, int line, string lineText, int column) => Debugger.DebugExpressions.Evaluatable(lineText, line, column, server.SemanticTokens.Cached(path));

	public bool ProvidesInlineValues => true;

	public void InlineValues(string path, int firstLine, int lastLine, Func<int, string> lineText, List<InlineValueLookup> into) => Debugger.DebugExpressions.InlineValues(firstLine, lastLine, lineText, into);

	public Task<ConditionNode?> ConditionAsync(string path, int line, int column) => server.Conditions.RequestAsync(path, line, column);

	public int CodeLensVersion => server.CodeLenses.Version;

	public async Task<IReadOnlyList<CodeLensEntry>> CodeLensesAsync(string path) {
		IReadOnlyList<ServerCodeLens> lenses = await server.CodeLenses.RequestAsync(path).ConfigureAwait(false);

		return [.. lenses.Select(static lens => new CodeLensEntry(lens.Index, lens.Line, lens.Column, lens.Title))];
	}

	public async Task<CodeLensTitle?> ResolveCodeLensAsync(string path, int index) => await server.CodeLenses.ResolveAsync(path, index).ConfigureAwait(false) is { } command ? new CodeLensTitle(command.Title, command.Command is { Length: > 0 }) : null;

	public async Task<CodeLensReferences?> ExecuteCodeLensAsync(string path, int index) {
		if (await server.CodeLenses.ResolveAsync(path, index).ConfigureAwait(false) is not { Command: { Length: > 0 } id } command) return null;

		if (id == PeekReferencesCommand) {
			if (command.Arguments is not [_, { } position, ..]) return null;

			int line = LspJson.Line(position);
			int column = LspJson.Column(position);

			return new CodeLensReferences(command.Title, line, column, await ReferencesAsync(path, line, column).ConfigureAwait(false));
		}

		await server.Workspace.ExecuteAsync(new ServerCommand(command.Title, id, command.Arguments)).ConfigureAwait(false);
		return null;
	}

	private const string PeekReferencesCommand = "roslyn.client.peekReferences";

	public Task<RenameTarget?> PrepareRenameAsync(string path, int line, int column) => server.Rename.PrepareAsync(path, line, column);

	public Task<WorkspaceEdit?> RenameAsync(string path, int line, int column, string newName) => server.Rename.RenameAsync(path, line, column, newName);

	public LanguageTriggers GetTriggers() {
		ServerTriggers triggers = server.Typing.Triggers;

		return new LanguageTriggers(triggers.Suggest, triggers.Signature, triggers.SignatureRetrigger, settings.FormatOnType ? triggers.OnTypeFormatting : string.Empty, triggers.AutoInsert);
	}

	public bool FormatsDocuments => true;

	public bool FormatsRanges => true;

	private (int TabSize, bool InsertSpaces) Indentation(string path) => host.GetIndentation(path) ?? (settings.TabSize, settings.InsertSpaces);

	public async Task<IReadOnlyList<HostTextEdit>> FormatDocumentAsync(string path) {
		(int tabSize, bool spaces) = Indentation(path);
		return Host(path, await server.Formatting.DocumentAsync(path, tabSize, spaces).ConfigureAwait(false));
	}

	public async Task<IReadOnlyList<HostTextEdit>> FormatRangeAsync(string path, int startLine, int startColumn, int endLine, int endColumn) {
		(int tabSize, bool spaces) = Indentation(path);
		return Host(path, await server.Formatting.RangeAsync(path, startLine, startColumn, endLine, endColumn, tabSize, spaces).ConfigureAwait(false));
	}

	private IReadOnlyList<HostTextEdit> Host(string path, IReadOnlyList<ServerTextEdit> edits) {
		if (edits.Count > 0 && settings.PreserveCommentIndentation && host.GetDocumentText(path) is { } text) edits = CommentIndentFilter.Apply(text, edits);

		return [.. edits.Select(static edit => new HostTextEdit(edit.StartLine, edit.StartColumn, edit.EndLine, edit.EndColumn, edit.NewText))];
	}

	public async Task<IReadOnlyList<HostTextEdit>> OnTypeFormattingAsync(string path, int line, int column, char character) {
		(int tabSize, bool spaces) = Indentation(path);
		IReadOnlyList<ServerTextEdit> edits = await server.Typing.OnTypeFormattingAsync(path, line, column, character, tabSize, spaces).ConfigureAwait(false);

		return [.. edits.Select(static edit => new HostTextEdit(edit.StartLine, edit.StartColumn, edit.EndLine, edit.EndColumn, edit.NewText))];
	}

	public async Task<AutoInsertEdit?> AutoInsertAsync(string path, int line, int column, char character) {
		(int tabSize, bool spaces) = Indentation(path);

		if (await server.Typing.AutoInsertAsync(path, line, column, character, tabSize, spaces).ConfigureAwait(false) is not { } insert) return null;

		ServerTextEdit edit = insert.Edit;

		return new AutoInsertEdit(new HostTextEdit(edit.StartLine, edit.StartColumn, edit.EndLine, edit.EndColumn, edit.NewText), insert.IsSnippet);
	}
}
