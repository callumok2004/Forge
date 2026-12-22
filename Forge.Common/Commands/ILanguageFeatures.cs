using Forge.Common.Editor;

namespace Forge.Common.Commands;

public interface ILanguageFeatures
{
	bool Handles(string path);

	LanguageTriggers GetTriggers() => LanguageTriggers.Default;

	Task<CompletionList> CompletionsAsync(string path, int line, int column, char trigger, CompletionTrigger kind);

	Task<CompletionDetail?> ResolveCompletionAsync(int index);

	Task<SignatureHelp?> SignatureHelpAsync(string path, int line, int column, char trigger);

	Task<string?> HoverAsync(string path, int line, int column);

	Task<DefinitionResult?> DefinitionAsync(string path, int line, int column) => Task.FromResult<DefinitionResult?>(null);

	Task<IReadOnlyList<HostLocation>> ImplementationsAsync(string path, int line, int column) => Task.FromResult<IReadOnlyList<HostLocation>>([]);

	Task<IReadOnlyList<HostLocation>> ReferencesAsync(string path, int line, int column) => Task.FromResult<IReadOnlyList<HostLocation>>([]);

	Task<IReadOnlyList<HostTextEdit>> OnTypeFormattingAsync(string path, int line, int column, char character) => Task.FromResult<IReadOnlyList<HostTextEdit>>([]);

	bool FormatsDocuments => false;

	bool FormatsRanges => false;

	Task<IReadOnlyList<HostTextEdit>> FormatDocumentAsync(string path) => Task.FromResult<IReadOnlyList<HostTextEdit>>([]);

	Task<IReadOnlyList<HostTextEdit>> FormatRangeAsync(string path, int startLine, int startColumn, int endLine, int endColumn) => Task.FromResult<IReadOnlyList<HostTextEdit>>([]);

	Task<IReadOnlyList<DocumentHighlight>> DocumentHighlightsAsync(string path, int line, int column) => Task.FromResult<IReadOnlyList<DocumentHighlight>>([]);

	Task<IReadOnlyList<(int Start, int End, string? Kind)>> FoldingRangesAsync(string path) => Task.FromResult<IReadOnlyList<(int Start, int End, string? Kind)>>([]);

	Task<IReadOnlyList<DocumentSymbol>> DocumentSymbolsAsync(string path) => Task.FromResult<IReadOnlyList<DocumentSymbol>>([]);

	Task<IReadOnlyList<CodeActionEntry>> CodeActionsAsync(string path, int startLine, int startColumn, int endLine, int endColumn, bool automatic) => Task.FromResult<IReadOnlyList<CodeActionEntry>>([]);

	Task ExecuteCodeActionAsync(int index) => Task.CompletedTask;

	Task<RenameTarget?> PrepareRenameAsync(string path, int line, int column) => Task.FromResult<RenameTarget?>(null);

	Task<WorkspaceEdit?> RenameAsync(string path, int line, int column, string newName) => Task.FromResult<WorkspaceEdit?>(null);

	EvaluatableExpression? EvaluatableExpressionAt(string path, int line, string lineText, int column) => null;

	bool ProvidesInlineValues => false;

	void InlineValues(string path, int firstLine, int lastLine, Func<int, string> lineText, List<InlineValueLookup> into) { }

	Task<ConditionNode?> ConditionAsync(string path, int line, int column) => Task.FromResult<ConditionNode?>(null);

	int CodeLensVersion => 0;

	Task<IReadOnlyList<CodeLensEntry>> CodeLensesAsync(string path) => Task.FromResult<IReadOnlyList<CodeLensEntry>>([]);

	Task<int?> BreakpointLineAsync(string path, int line) => Task.FromResult<int?>(line);

	Task<CodeLensTitle?> ResolveCodeLensAsync(string path, int index) => Task.FromResult<CodeLensTitle?>(null);

	Task<CodeLensReferences?> ExecuteCodeLensAsync(string path, int index) => Task.FromResult<CodeLensReferences?>(null);

	Task<IReadOnlyList<WorkspaceSymbol>> WorkspaceSymbolsAsync(string query) => Task.FromResult<IReadOnlyList<WorkspaceSymbol>>([]);

	int LineHintsVersion => 0;

	IReadOnlyDictionary<int, LineHint>? LineHints(string path, int version) => null;

	IReadOnlyDictionary<int, Forge.Theming.Color>? LineBackgrounds(string path) => null;

	Task<AutoInsertEdit?> AutoInsertAsync(string path, int line, int column, char character) => Task.FromResult<AutoInsertEdit?>(null);
}
