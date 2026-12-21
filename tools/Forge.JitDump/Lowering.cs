using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.DebugInfo;

namespace Forge.JitDump;

internal static class Lowering
{
	public static void Write(string target, IReadOnlyList<int> tokens, MetadataReader metadata, MetadataReader symbols, TextWriter output) {
		DecompilerSettings settings = new(LanguageVersion.CSharp1) {
			ThrowOnAssemblyResolveErrors = false,
			ShowXmlDocumentation = false,
			ForEachStatement = false,
			UsingStatement = false,
			LockStatement = false,
			SwitchStatementOnString = false,
			AlwaysUseBraces = true,
			CSharpFormattingOptions = FormattingOptionsFactory.CreateKRStyle(),
		};

		settings.CSharpFormattingOptions.IndentationString = "\t";
		CSharpDecompiler decompiler = new(target, settings) { DebugInfoProvider = new LocalNames(symbols) };
		HashSet<EntityHandle> seen = [];
		bool first = true;

		foreach (EntityHandle handle in tokens.SelectMany(token => Expand(MetadataTokens.MethodDefinitionHandle(token), metadata, symbols))) {
			if (!seen.Add(handle)) continue;

			SyntaxTree tree = decompiler.Decompile(handle);
			Strip(tree);
			StringWriter text = new();
			tree.AcceptVisitor(new CSharpOutputVisitor(text, settings.CSharpFormattingOptions));

			if (!first) output.WriteLine();

			first = false;
			output.WriteLine(text.ToString().Trim());
		}
	}

	private static IEnumerable<EntityHandle> Expand(MethodDefinitionHandle method, MetadataReader metadata, MetadataReader symbols) {
		MethodDefinitionHandle kickoff = symbols.GetMethodDebugInformation(method).GetStateMachineKickoffMethod();

		if (!kickoff.IsNil) yield return kickoff;

		TypeDefinitionHandle type = metadata.GetMethodDefinition(method).GetDeclaringType();
		string name = metadata.GetString(metadata.GetTypeDefinition(type).Name);
		yield return !kickoff.IsNil || name.Contains("DisplayClass", StringComparison.Ordinal) ? type : method;
	}

	private static void Strip(SyntaxTree tree) {
		foreach (AstNode node in tree.Descendants.ToArray()) {
			if (node is UsingDeclaration or AttributeSection) node.Remove();
			else if (node is MethodDeclaration { Name: "SetStateMachine" } or MethodDeclaration { Name: "MoveNext", PrivateImplementationType.IsNull: false }) node.Remove();
			else if (node is Comment { Content: var content } && content.StartsWith("ILSpy", StringComparison.Ordinal)) node.Remove();
		}
	}

	private sealed class LocalNames(MetadataReader symbols) : IDebugInfoProvider
	{
		public string Description => string.Empty;

		public string SourceFileName => string.Empty;

		public IList<ICSharpCode.Decompiler.DebugInfo.SequencePoint> GetSequencePoints(MethodDefinitionHandle method) => [];

		public IList<Variable> GetVariables(MethodDefinitionHandle method) => [.. Locals(method).Select(static local => new Variable(local.Index, local.Name))];

		public bool TryGetName(MethodDefinitionHandle method, int index, out string name) {
			name = Locals(method).FirstOrDefault(local => local.Index == index).Name;
			return name is not null;
		}

		public bool TryGetExtraTypeInfo(MethodDefinitionHandle method, int index, out PdbExtraTypeInfo info) {
			info = default;
			return false;
		}

		private IEnumerable<(int Index, string Name)> Locals(MethodDefinitionHandle method) {
			foreach (LocalScopeHandle scope in symbols.GetLocalScopes(method.ToDebugInformationHandle()))
				foreach (LocalVariableHandle handle in symbols.GetLocalScope(scope).GetLocalVariables()) {
					LocalVariable local = symbols.GetLocalVariable(handle);

					if ((local.Attributes & LocalVariableAttributes.DebuggerHidden) == 0) yield return (local.Index, symbols.GetString(local.Name));
				}
		}
	}
}
