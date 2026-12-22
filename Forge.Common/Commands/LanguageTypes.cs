namespace Forge.Common.Commands;

public sealed record LanguageTriggers(string Suggest, string Signature, string SignatureRetrigger, string OnTypeFormatting, string AutoInsert)
{
	public static LanguageTriggers Default { get; } = new(".:>", "(,<", ")", string.Empty, string.Empty);
}

public readonly record struct AutoInsertEdit(HostTextEdit Edit, bool IsSnippet);

public enum DocumentHighlightKind
{
	Text = 1,
	Read = 2,
	Write = 3,
}

public enum WorkspaceOperationKind
{
	Edit,
	Create,
	Rename,
	Delete,
}

public sealed record WorkspaceOperation(WorkspaceOperationKind Kind, string Path, IReadOnlyList<HostTextEdit> Edits, string? NewPath = null, bool Overwrite = false, bool IgnoreIfExists = false, bool IgnoreIfNotExists = false, bool Recursive = false);

public sealed record WorkspaceEdit(IReadOnlyList<WorkspaceOperation> Operations)
{
	public bool IsRefactoring { get; init; } = true;

	public bool IsEmpty => Operations.Count == 0;
}

public sealed record DefinitionResult(int OriginLine, int OriginStartColumn, int OriginEndColumn, IReadOnlyList<HostLocation> Locations)
{
	public bool HasOrigin => OriginLine > 0;
}

public readonly record struct EvaluatableExpression(int StartColumn, int EndColumn, string Expression);

public readonly record struct InlineValueLookup(int Line, int StartColumn, int EndColumn, string Name);

public enum ConditionKind
{
	Leaf,
	And,
	Or,
	Not,
}

public sealed record ConditionNode(ConditionKind Kind, IReadOnlyList<ConditionNode> Parts, string Text, int Line, int StartColumn, int EndColumn, string? Evaluate, IReadOnlyList<string> Values, string? Expected = null, bool Negated = false);

public readonly record struct CodeLensEntry(int Index, int Line, int Column, string? Title);

public readonly record struct CodeLensTitle(string Text, bool IsCommand);

public sealed record CodeLensReferences(string Title, int Line, int Column, IReadOnlyList<HostLocation> Locations);

public readonly record struct CodeActionEntry(int Index, string Title, string Kind, bool IsPreferred, string? DisabledReason);

public readonly record struct RenameTarget(int Line, int StartColumn, int EndColumn, string Placeholder);

public readonly record struct DocumentHighlight(int Line, int StartColumn, int EndLine, int EndColumn, DocumentHighlightKind Kind);

public readonly record struct WorkspaceSymbol(string Name, string? Container, SymbolKind Kind, string Path, int Line, int Column);

public enum SymbolKind
{
	Unknown = 0,
	File = 1,
	Module = 2,
	Namespace = 3,
	Package = 4,
	Class = 5,
	Method = 6,
	Property = 7,
	Field = 8,
	Constructor = 9,
	Enum = 10,
	Interface = 11,
	Function = 12,
	Variable = 13,
	Constant = 14,
	String = 15,
	Number = 16,
	Boolean = 17,
	Array = 18,
	Object = 19,
	Key = 20,
	Null = 21,
	EnumMember = 22,
	Struct = 23,
	Event = 24,
	Operator = 25,
	TypeParameter = 26,
}

public sealed record DocumentSymbol(string Name, SymbolKind Kind, int Depth, int Line, int Column, int StartLine, int StartColumn, int EndLine, int EndColumn)
{
	public bool Contains(int line, int column) => (line > StartLine || (line == StartLine && column >= StartColumn)) && (line < EndLine || (line == EndLine && column <= EndColumn));
}
