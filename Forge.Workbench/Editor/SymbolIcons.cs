using Forge.Common.Commands;
using Forge.Common.Render;
using Forge.Theming;

namespace Forge.Workbench;

public static class SymbolIcons
{
	public static Codicon Icon(SymbolKind kind) => kind switch {
		SymbolKind.File => Codicon.SymbolFile,
		SymbolKind.Module or SymbolKind.Namespace or SymbolKind.Package or SymbolKind.Object => Codicon.SymbolNamespace,
		SymbolKind.Class => Codicon.SymbolClass,
		SymbolKind.Method or SymbolKind.Constructor or SymbolKind.Function => Codicon.SymbolMethod,
		SymbolKind.Property => Codicon.SymbolProperty,
		SymbolKind.Field => Codicon.SymbolField,
		SymbolKind.Enum => Codicon.SymbolEnum,
		SymbolKind.Interface => Codicon.SymbolInterface,
		SymbolKind.Variable => Codicon.SymbolVariable,
		SymbolKind.Constant => Codicon.SymbolConstant,
		SymbolKind.String => Codicon.SymbolText,
		SymbolKind.EnumMember => Codicon.SymbolEnumMember,
		SymbolKind.Struct => Codicon.SymbolStructure,
		SymbolKind.Event => Codicon.SymbolEvent,
		SymbolKind.Operator => Codicon.SymbolOperator,
		SymbolKind.TypeParameter => Codicon.SymbolParameter,
		_ => Codicon.SymbolMisc,
	};

	public static Color Foreground(SymbolKind kind) => kind switch {
		SymbolKind.Class or SymbolKind.Enum or SymbolKind.Event => Theme.SymbolIconClassForeground,
		SymbolKind.Method or SymbolKind.Constructor or SymbolKind.Function => Theme.SymbolIconMethodForeground,
		SymbolKind.Field or SymbolKind.Interface or SymbolKind.Variable or SymbolKind.EnumMember => Theme.SymbolIconFieldForeground,
		_ => Theme.Foreground,
	};
}
