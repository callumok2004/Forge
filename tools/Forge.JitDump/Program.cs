using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

using Forge.JitDump;

string target = args[0];
string document = args[1];
int line = int.Parse(args[2]);
using StreamWriter output = new(args[3]);

using PEReader image = new(File.OpenRead(target));

if (!image.TryOpenAssociatedPortablePdb(target, static path => File.Exists(path) ? File.OpenRead(path) : null, out MetadataReaderProvider? provider, out _) || provider is null) return 2;

MetadataReader symbols = provider.GetMetadataReader();
MetadataReader metadata = image.GetMetadataReader();
List<Body> bodies = [];

foreach (MethodDebugInformationHandle handle in symbols.MethodDebugInformation) {
	List<(int Offset, int Line)> points = [];

	foreach (SequencePoint point in symbols.GetMethodDebugInformation(handle).GetSequencePoints()) {
		if (point.IsHidden || !SameFile(symbols.GetString(symbols.GetDocument(point.Document).Name), document)) continue;

		points.Add((point.Offset, point.StartLine));
	}

	if (points.Count == 0) continue;

	MethodDefinitionHandle definition = handle.ToDefinitionHandle();
	string name = metadata.GetString(metadata.GetMethodDefinition(definition).Name);
	bodies.Add(new Body(MetadataTokens.GetToken(definition), name is ".ctor" or ".cctor", points.Min(static point => point.Line), points.Max(static point => point.Line), points));
}

Body? main = bodies.Where(body => !body.Constructor && body.First <= line && body.Last >= line).MaxBy(static body => body.Last - body.First)
	?? bodies.Where(body => body.Points.Exists(point => point.Line == line)).MinBy(static body => body.Last - body.First)
	?? bodies.Where(body => body.First > line && body.First - line <= 3).MinBy(static body => body.First)
	?? bodies.Where(body => body.First <= line && body.Last >= line).MinBy(static body => body.Last - body.First);

if (main is null) return 3;

Body[] selected = [.. bodies.Where(body => body == main || (!body.Constructor && body.First >= main.First && body.Last <= main.Last)).OrderBy(body => body == main ? 0 : 1).ThenBy(static body => body.First)];

if (args is [.., "lower"]) {
	Lowering.Write(target, [.. selected.Select(static body => body.Token)], metadata, symbols, output);
	return 0;
}

Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(target);

foreach (Body body in selected) {
	MethodBase method = assembly.ManifestModule.ResolveMethod(body.Token)!;
	string error = string.Empty;

	try {
		Type[] types = method.DeclaringType!.GetGenericArguments();
		Type[] own = method.IsGenericMethodDefinition ? method.GetGenericArguments() : [];
		RuntimeTypeHandle[] instantiation = [.. types.Concat(own).Select(static type => Instantiate(type).TypeHandle)];

		if (instantiation.Length > 0) RuntimeHelpers.PrepareMethod(method.MethodHandle, instantiation);
		else RuntimeHelpers.PrepareMethod(method.MethodHandle);
	}
	catch (Exception exception) {
		error = exception.Message.ReplaceLineEndings(" ").Replace('\t', ' ');
	}

	string parameters = string.Join(", ", method.GetParameters().Select(static parameter => Display(parameter.ParameterType)));
	output.WriteLine($"M\t{body.Token}\t{method.DeclaringType!.FullName}\t{method.Name}\t{parameters}\t{error}");

	foreach ((int offset, int source) in body.Points) output.WriteLine($"P\t{offset}\t{source}");
}

return 0;

static bool SameFile(string left, string right) => string.Equals(left.Replace('/', '\\'), right.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

static string Display(Type type) {
	if (type.IsByRef) return "ref " + Display(type.GetElementType()!);
	if (type.IsPointer) return Display(type.GetElementType()!) + "*";
	if (type.IsArray) return Display(type.GetElementType()!) + "[]";
	if (type.IsGenericType) return $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(Display))}>";
	if (type.IsEnum || type.IsGenericParameter) return type.Name;

	return Type.GetTypeCode(type) switch {
		TypeCode.Boolean => "bool",
		TypeCode.Char => "char",
		TypeCode.SByte => "sbyte",
		TypeCode.Byte => "byte",
		TypeCode.Int16 => "short",
		TypeCode.UInt16 => "ushort",
		TypeCode.Int32 => "int",
		TypeCode.UInt32 => "uint",
		TypeCode.Int64 => "long",
		TypeCode.UInt64 => "ulong",
		TypeCode.Single => "float",
		TypeCode.Double => "double",
		TypeCode.Decimal => "decimal",
		TypeCode.String => "string",
		_ => type == typeof(object) ? "object" : type.Name,
	};
}

static Type Instantiate(Type parameter) => (parameter.GenericParameterAttributes & GenericParameterAttributes.NotNullableValueTypeConstraint) != 0 ? typeof(int) : typeof(object);

internal sealed record Body(int Token, bool Constructor, int First, int Last, List<(int Offset, int Line)> Points);
