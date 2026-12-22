using System.Globalization;
using System.Text.RegularExpressions;

namespace Forge.Extensions.Dotnet.Asm;

public enum AsmRowKind
{
	Method,
	Verdict,
	Inlining,
	Inline,
	Source,
	Label,
	Instruction,
	Note,
	Code,
}

public readonly record struct AsmRow(AsmRowKind Kind, string Text, string Detail = "", int Offset = -1, int Line = 0, bool Good = false, string Hint = "", AsmCost Cost = AsmCost.None, bool Loop = false);

public readonly record struct AsmInline(string Name, string? Reason);

public sealed class AsmMethod
{
	public required int Token { get; init; }

	public required string Type { get; init; }

	public required string Name { get; init; }

	public required string Parameters { get; init; }

	public string Error { get; set; } = string.Empty;

	public List<(int Offset, int Line)> Points { get; } = [];

	public List<(int Offset, int Native)> Map { get; } = [];

	public List<AsmInline> Inlines { get; } = [];

	public string? Listing { get; set; }

	public string DisplayName {
		get {
			ReadOnlySpan<char> type = Type.AsSpan(Type.LastIndexOf('.') + 1);
			int generated = type.IndexOf("+<", StringComparison.Ordinal);

			if (Name == "MoveNext" && generated >= 0) {
				ReadOnlySpan<char> inner = type[(generated + 2)..];
				int close = inner.IndexOf('>');

				if (close > 0) return $"{type[..generated]}.{inner[..close]} (state machine)";
			}

			if (Name.StartsWith('<') && Name.IndexOf('>') is > 1 and int end) {
				ReadOnlySpan<char> owner = generated >= 0 ? type[..generated] : type;
				int local = Name.IndexOf("g__", StringComparison.Ordinal);
				int bar = Name.IndexOf('|');
				return local > 0 && bar > local ? $"{owner}.{Name.AsSpan(1, end - 1)}.{Name.AsSpan(local + 3, bar - local - 3)} (local function)" : $"{owner}.{Name.AsSpan(1, end - 1)} (lambda)";
			}

			return $"{type}.{Name}({Parameters})";
		}
	}
}

public static partial class AsmListing
{
	private const string Header = "; Assembly listing for method ";
	private const string SizeLabel = "; Total bytes of code ";

	public static List<(string Name, int Size, string Body)> Split(string text) {
		List<(string, int, string)> listings = [];
		int start = text.IndexOf(Header, StringComparison.Ordinal);

		while (start >= 0) {
			int next = text.IndexOf(Header, start + Header.Length, StringComparison.Ordinal);
			ReadOnlySpan<char> body = text.AsSpan(start, (next < 0 ? text.Length : next) - start);
			ReadOnlySpan<char> name = body[Header.Length..];
			name = name[..name.IndexOfAny('\r', '\n')];
			int size = 0;

			if (body.LastIndexOf(SizeLabel) is >= 0 and int at) {
				ReadOnlySpan<char> digits = body[(at + SizeLabel.Length)..];
				int end = digits.IndexOfAnyExceptInRange('0', '9');
				int.TryParse(end < 0 ? digits : digits[..end], out size);
			}

			listings.Add((new string(name), size, new string(body)));
			start = next;
		}

		return listings;
	}

	public static List<AsmRow> Build(AsmMethod method, Func<int, string> source, bool inlining) {
		List<AsmRow> body = [];
		int bytes = 0, instructions = 0, calls = 0;

		if (method.Listing is { } listing) Instructions(method, listing, source, body, out bytes, out instructions, out calls);

		string summary = method.Listing is null ? string.Empty : $"{bytes} {(bytes == 1 ? "byte" : "bytes")}  ·  {instructions} instructions  ·  {calls} {(calls == 1 ? "call" : "calls")}";
		List<AsmRow> rows = [new(AsmRowKind.Method, method.DisplayName, summary)];

		if (method.Listing is null) rows.Add(new AsmRow(AsmRowKind.Note, method.Error.Length > 0 ? method.Error : "The JIT produced no code for this method."));
		else rows.AddRange(AsmExplainer.Annotate(body));

		if (method.Inlines.Count > 0) {
			int inlined = method.Inlines.Count(static inline => inline.Reason is null);
			rows.Add(new AsmRow(AsmRowKind.Inlining, $"{inlined} inlined, {method.Inlines.Count - inlined} not inlined", Good: inlining));

			if (inlining)
				foreach (AsmInline inline in method.Inlines.OrderBy(static inline => inline.Reason is not null)) rows.Add(new AsmRow(AsmRowKind.Inline, inline.Name, inline.Reason ?? string.Empty, Good: inline.Reason is null));
		}

		rows.AddRange(body);
		return rows;
	}

	private static void Instructions(AsmMethod method, string listing, Func<int, string> source, List<AsmRow> rows, out int bytes, out int instructions, out int calls) {
		int offset = 0, line = 0;
		bytes = instructions = calls = 0;
		HashSet<string> targets = [.. JumpTarget().Matches(listing).Select(static match => match.Groups["id"].Value)];

		foreach (ReadOnlySpan<char> raw in listing.AsSpan().EnumerateLines()) {
			ReadOnlySpan<char> text = raw.TrimEnd();

			if (text.StartsWith(SizeLabel, StringComparison.Ordinal)) {
				ReadOnlySpan<char> digits = text[SizeLabel.Length..];
				int end = digits.IndexOfAnyExceptInRange('0', '9');
				int.TryParse(end < 0 ? digits : digits[..end], out bytes);
				continue;
			}

			if (text.IsEmpty || text[0] == ';') continue;

			string value = new(text);

			if (Block().Match(value) is { Success: true } block) {
				offset = int.Parse(block.Groups["offset"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

				if (targets.Contains(block.Groups["id"].Value)) rows.Add(new AsmRow(AsmRowKind.Label, "L" + block.Groups["id"].Value, Offset: offset));

				continue;
			}

			Match match = Instruction().Match(value);

			if (!match.Success || match.Groups["name"].ValueSpan is "align") continue;

			int current = LineAt(method, offset);

			if (current != line && current > 0) {
				line = current;
				rows.Add(new AsmRow(AsmRowKind.Source, source(line), Offset: offset, Line: line));
			}

			string name = match.Groups["name"].Value;
			string operands = JumpTarget().Replace(match.Groups["operands"].Value, "L${id}").TrimEnd();
			instructions++;

			if (name == "call" || operands.StartsWith("[System.", StringComparison.Ordinal)) calls++;

			rows.Add(new AsmRow(AsmRowKind.Instruction, name, operands, offset, line));
			offset += match.Groups["bytes"].Length / 2;
		}
	}

	private static int LineAt(AsmMethod method, int native) {
		int il = -1, at = -1;

		foreach ((int offset, int start) in method.Map)
			if (offset >= 0 && start <= native && start >= at) (il, at) = (offset, start);

		if (il < 0) return 0;

		int line = 0, best = -1;

		foreach ((int offset, int candidate) in method.Points)
			if (offset <= il && offset > best) (line, best) = (candidate, offset);

		return line;
	}

	[GeneratedRegex(@"^G_M\w+_IG(?<id>\d+):.*offset=0x(?<offset>[0-9A-Fa-f]+)")]
	private static partial Regex Block();

	[GeneratedRegex(@"^\s+(?<bytes>(?:[0-9A-F]{2})+)\s+(?<name>[a-z]\S*(?: (?=[a-z]+sb|[a-z]+sq|[a-z]+sd|[a-z]+sw)\S+)?)\s*(?<operands>.*)$")]
	private static partial Regex Instruction();

	[GeneratedRegex(@"(?:SHORT )?G_M\w+_IG(?<id>\d+)(?!\d*:)")]
	private static partial Regex JumpTarget();
}
