using System.Collections.Concurrent;

namespace Forge.Extensions.Cpp;

internal enum CppTokenKind : byte
{
	Punctuation,
	Identifier,
	Number,
	String,
	Scope,
	Arrow,
}

internal readonly record struct CppToken(int Start, int Length, int Line, int Column, CppTokenKind Kind, char Character)
{
	public bool Is(char character) => Kind == CppTokenKind.Punctuation && Character == character;

	public ReadOnlySpan<char> Text(ReadOnlySpan<char> source) => source.Slice(Start, Length);
}

internal enum CppKind : byte
{
	Namespace,
	Class,
	Struct,
	Union,
	Enum,
	Enumerator,
	Typedef,
	Function,
	Field,
	Variable,
	Macro,
}

internal struct CppSymbol
{
	public const byte Variadic = byte.MaxValue;

	public string Name;
	public string Scope;
	public string? Type;
	public int Line;
	public int Column;
	public int StartLine;
	public int EndLine;
	public int EndColumn;
	public CppKind Kind;
	public bool IsDefinition;
	public byte MinimumArguments;
	public byte MaximumArguments;

	public readonly bool IsType => Kind is CppKind.Class or CppKind.Struct or CppKind.Union or CppKind.Enum;

	public readonly bool HasMembers => Kind is CppKind.Class or CppKind.Struct or CppKind.Union;

	public readonly bool Accepts(int arguments) => arguments >= MinimumArguments && (MaximumArguments == Variadic || arguments <= MaximumArguments);

	public readonly ReadOnlySpan<char> Container => CppNames.Last(Scope);
}

internal sealed class CppFile(string path, CppSymbol[] symbols, string[] includes)
{
	public string Path { get; } = path;

	public CppSymbol[] Symbols { get; } = symbols;

	public string[] Includes { get; } = includes;

	public bool IsSystem { get; init; }

	public CppNode Node { get; set; } = null!;

	public (int Generation, CppNode[][] Nodes)? Targets { get; set; }
}

internal sealed class CppNode(int id, string path)
{
	public int Id { get; } = id;

	public string Path { get; } = path;

	public CppFile? File { get; set; }
}

internal sealed class CppClosure(ulong[] bits)
{
	public bool Contains(CppFile file) => (uint)(file.Node.Id >> 6) < (uint)bits.Length && (bits[file.Node.Id >> 6] & (1ul << (file.Node.Id & 63))) != 0;
}

internal readonly record struct CppHit(CppFile File, int Index)
{
	public ref readonly CppSymbol Symbol => ref File.Symbols[Index];
}

internal sealed class CppNames
{
	private readonly ConcurrentDictionary<string, string> _names = new(StringComparer.Ordinal);

	public string Get(ReadOnlySpan<char> name) {
		if (name.IsEmpty) return string.Empty;

		ConcurrentDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> lookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();

		if (lookup.TryGetValue(name, out string? known)) return known;

		string text = name.ToString();
		return _names.GetOrAdd(text, text);
	}

	public string Join(ReadOnlySpan<char> scope, ReadOnlySpan<char> name) {
		if (scope.IsEmpty) return Get(name);

		if (name.IsEmpty) return Get(scope);

		int length = scope.Length + 2 + name.Length;

		if (length > 1024) return Get(name);

		Span<char> joined = stackalloc char[length];
		scope.CopyTo(joined);
		"::".CopyTo(joined[scope.Length..]);
		name.CopyTo(joined[(scope.Length + 2)..]);
		return Get(joined);
	}

	public static ReadOnlySpan<char> Last(ReadOnlySpan<char> qualified) {
		int separator = qualified.LastIndexOf("::");
		return separator < 0 ? qualified : qualified[(separator + 2)..];
	}
}
