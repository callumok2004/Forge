using System.Globalization;
using System.Text.RegularExpressions;

namespace Forge.Extensions.Dotnet.Asm;

public enum AsmCost
{
	None,
	Allocation,
	String,
	Linq,
	BoundsCheck,
	InterfaceCall,
	VirtualCall,
	DelegateCall,
	Cast,
	Division,
	ReferenceStore,
}

public static partial class AsmExplainer
{
	private readonly record struct Kind(string One, string Many, string Advice);

	private static readonly Dictionary<AsmCost, Kind> Kinds = new() {
		[AsmCost.Allocation] = new("allocation", "allocations", "More work for the garbage collector. Reuse it, or use a struct or span."),
		[AsmCost.String] = new("new string", "new strings", "Each one is an allocation. Use spans, or a buffer you reuse."),
		[AsmCost.Linq] = new("LINQ call", "LINQ calls", "Usually allocates, then calls a delegate per item. A loop avoids both."),
		[AsmCost.BoundsCheck] = new("bounds check", "bounds checks", "Tests the index first. Looping to the array's own Length removes it."),
		[AsmCost.InterfaceCall] = new("interface call", "interface calls", "Looks up what to call each time. Calling a sealed class is direct."),
		[AsmCost.VirtualCall] = new("virtual call", "virtual calls", "Looks up what to call each time. Sealing the class can avoid that."),
		[AsmCost.DelegateCall] = new("delegate call", "delegate calls", "Goes through a pointer. In hot code, call the method directly."),
		[AsmCost.Cast] = new("type check", "type checks", "Needs a helper call. For a sealed class it's a single compare."),
		[AsmCost.Division] = new("division", "divisions", "Much slower than multiplying. Dividing by a constant avoids it."),
		[AsmCost.ReferenceStore] = new("reference store", "reference stores", "Storing an object also tells the GC. Only matters in hot loops."),
	};

	public static List<AsmRow> Annotate(List<AsmRow> rows) {
		int count = rows.Count;
		bool[] cold = new bool[count];
		Dictionary<string, int> labels = [];

		for (int i = 0; i < count; i++)
			if (rows[i].Kind == AsmRowKind.Label) labels[rows[i].Text] = i;

		MarkCold(rows, cold);
		int[] loops = FindLoops(rows, labels);
		(string Left, string Right) compared = (string.Empty, string.Empty);

		for (int i = 0; i < count; i++) {
			AsmRow row = rows[i];

			if (row.Kind != AsmRowKind.Instruction) continue;

			(string hint, AsmCost cost) = Explain(row, i, rows, labels, loops, ref compared);
			rows[i] = row with { Hint = hint, Cost = cold[i] ? AsmCost.None : cost, Loop = loops[i] > 0 };
		}

		ForgiveClonedLoops(rows, loops);
		return Verdict(rows, loops);
	}

	private static bool EndsBlock(in AsmRow row) => row.Kind == AsmRowKind.Instruction && row.Text is "ret" or "int3" or "jmp" or "tail.jmp";

	private static void MarkCold(List<AsmRow> rows, bool[] cold) {
		int start = 0;

		for (int i = 0; i < rows.Count; i++) {
			bool last = i == rows.Count - 1;

			if (!EndsBlock(rows[i]) && !last && rows[i + 1].Kind != AsmRowKind.Label) continue;

			for (int j = start; j <= i; j++) {
				if (rows[j].Kind != AsmRowKind.Instruction || (rows[j].Text != "int3" && !(rows[j].Text == "call" && IsThrow(rows[j].Detail)))) continue;

				cold.AsSpan(start, i - start + 1).Fill(true);
				break;
			}

			start = i + 1;
		}
	}

	private static bool IsThrow(string operands) => operands.Contains("CORINFO_HELP_THROW", StringComparison.Ordinal) || operands.Contains("CORINFO_HELP_RNGCHKFAIL", StringComparison.Ordinal) || operands.Contains("CORINFO_HELP_OVERFLOW", StringComparison.Ordinal) || Callee().Match(operands) is { Success: true } match && match.Groups["name"].ValueSpan.StartsWith("Throw");

	private static int[] FindLoops(List<AsmRow> rows, Dictionary<string, int> labels) {
		int count = rows.Count;
		List<int>[] next = new List<int>[count];
		List<int>[] previous = new List<int>[count];

		for (int i = 0; i < count; i++) (next[i], previous[i]) = ([], []);

		for (int i = 0; i < count; i++) {
			AsmRow row = rows[i];
			bool jump = row.Kind == AsmRowKind.Instruction && row.Text[0] == 'j';

			if (jump && labels.TryGetValue(row.Detail, out int target)) Link(i, target);
			else if (jump)
				foreach (int label in labels.Values)
					if (label > i) Link(i, label);

			if (i + 1 < count && !EndsBlock(row)) Link(i, i + 1);
		}

		List<int> order = [];
		bool[] seen = new bool[count];
		Stack<(int Node, int Edge)> pending = new();

		for (int i = 0; i < count; i++) {
			if (seen[i]) continue;

			seen[i] = true;
			pending.Push((i, 0));

			while (pending.TryPop(out (int Node, int Edge) top)) {
				if (top.Edge == next[top.Node].Count) {
					order.Add(top.Node);
					continue;
				}

				pending.Push((top.Node, top.Edge + 1));
				int to = next[top.Node][top.Edge];

				if (seen[to]) continue;

				seen[to] = true;
				pending.Push((to, 0));
			}
		}

		int[] loops = new int[count];
		bool[] grouped = new bool[count];
		int found = 0;

		for (int i = order.Count - 1; i >= 0; i--) {
			if (grouped[order[i]]) continue;

			List<int> group = [order[i]];
			grouped[order[i]] = true;

			for (int j = 0; j < group.Count; j++) {
				foreach (int from in previous[group[j]]) {
					if (grouped[from]) continue;

					grouped[from] = true;
					group.Add(from);
				}
			}

			if (group.Count < 2) continue;

			found++;

			foreach (int member in group) loops[member] = found;
		}

		return loops;

		void Link(int from, int to) {
			next[from].Add(to);
			previous[to].Add(from);
		}
	}

	private static void ForgiveClonedLoops(List<AsmRow> rows, int[] loops) {
		int count = loops.Length == 0 ? 0 : loops.Max();
		HashSet<int>[] lines = new HashSet<int>[count + 1];
		bool[] works = new bool[count + 1];
		bool[] checks = new bool[count + 1];

		for (int i = 0; i <= count; i++) lines[i] = [];

		for (int i = 0; i < rows.Count; i++) {
			if (rows[i].Line > 0) lines[loops[i]].Add(rows[i].Line);

			checks[loops[i]] |= rows[i].Cost == AsmCost.BoundsCheck;
			works[loops[i]] |= rows[i].Detail.Contains('[');
		}

		for (int i = 0; i < rows.Count; i++) {
			int loop = loops[i];

			if (loop == 0 || rows[i].Cost != AsmCost.BoundsCheck) continue;

			for (int other = 1; other <= count; other++) {
				if (other == loop || checks[other] || !works[other] || !lines[other].Overlaps(lines[loop])) continue;

				rows[i] = rows[i] with { Cost = AsmCost.None, Hint = rows[i].Hint + " (slow copy of the loop, rarely used)" };
				break;
			}
		}
	}

	private static List<AsmRow> Verdict(List<AsmRow> rows, int[] loops) {
		List<AsmRow> verdict = [];
		bool calls = false;

		if (!rows.Exists(static row => row.Kind == AsmRowKind.Instruction)) return verdict;

		foreach (AsmRow row in rows) calls |= row.Kind == AsmRowKind.Instruction && row.Text is "call" or "tail.jmp";

		foreach ((AsmCost cost, Kind kind) in Kinds) {
			(int total, int looped) = Count(rows, loops, cost);

			if (total == 0 || (cost == AsmCost.ReferenceStore && looped == 0)) continue;

			string where = looped == 0 ? string.Empty : looped == total ? " in a loop" : $", {looped} in a loop";
			verdict.Add(new AsmRow(AsmRowKind.Verdict, $"{total} {(total == 1 ? kind.One : kind.Many)}{where}", kind.Advice, Cost: cost, Loop: looped > 0));
		}

		verdict.Sort(static (left, right) => right.Loop.CompareTo(left.Loop) is not 0 and int order ? order : left.Cost.CompareTo(right.Cost));

		if (verdict.Count == 0) verdict.Add(new AsmRow(AsmRowKind.Verdict, "Nothing costly", calls ? "in this method itself. The methods it calls aren't counted." : string.Empty, Good: true));

		return verdict;
	}

	private static (int Total, int Looped) Count(List<AsmRow> rows, int[] loops, AsmCost cost) {
		int total = 0, looped = 0;
		Dictionary<(int Line, string Hint), Dictionary<int, int>> copies = [];

		for (int i = 0; i < rows.Count; i++) {
			if (rows[i].Cost != cost) continue;

			if (loops[i] == 0 || rows[i].Line == 0) {
				total++;
				looped += loops[i] > 0 ? 1 : 0;
				continue;
			}

			if (!copies.TryGetValue((rows[i].Line, rows[i].Hint), out Dictionary<int, int>? perLoop)) copies[(rows[i].Line, rows[i].Hint)] = perLoop = [];

			perLoop[loops[i]] = perLoop.GetValueOrDefault(loops[i]) + 1;
		}

		foreach (Dictionary<int, int> perLoop in copies.Values) {
			total += perLoop.Values.Max();
			looped += perLoop.Values.Max();
		}

		return (total, looped);
	}

	public static List<AsmRow> Simplify(IReadOnlyList<AsmRow> rows) {
		List<AsmRow> simple = [];

		foreach (AsmRow row in rows) {
			if (row.Kind == AsmRowKind.Verdict && row.Detail.Length > 0) {
				simple.Add(row with { Detail = string.Empty });
				simple.Add(new AsmRow(AsmRowKind.Note, row.Detail));
				continue;
			}

			string? chore = row.Kind != AsmRowKind.Instruction ? null : row.Text == "push" || row.Hint == "make room on the stack" ? "set up: save the caller's registers and make room" : row.Text == "pop" || row.Hint == "give the stack space back" ? "clean up: put the caller's registers back" : null;

			if (chore is null) simple.Add(row);
			else if (simple.Count == 0 || simple[^1].Hint != chore) simple.Add(row with { Hint = chore });
		}

		return simple;
	}

	private static (string Hint, AsmCost Cost) Explain(in AsmRow row, int index, List<AsmRow> rows, Dictionary<string, int> labels, int[] loops, ref (string Left, string Right) compared) {
		string name = row.Text;
		string[] parts = Operands(row.Detail);
		string a = parts.Length > 0 ? Value(parts[0]) : string.Empty;
		string b = parts.Length > 1 ? Value(parts[1]) : string.Empty;
		string c = parts.Length > 2 ? Value(parts[2]) : string.Empty;

		if (name is "call" or "tail.jmp") {
			(string text, AsmCost cost) = Call(row.Detail);
			return (name == "call" ? text : text.StartsWith("call ", StringComparison.Ordinal) ? "finish by calling " + text[5..] : text, cost);
		}

		if (name == "jmp") return (labels.TryGetValue(row.Detail, out int to) ? to < index && loops[index] > 0 && loops[to] == loops[index] ? $"loop back to {row.Detail}" : $"go to {row.Detail}" : "jump to the matching case", AsmCost.None);

		if (name[0] == 'j' && Condition(name.AsSpan(1), compared) is { } jump) {
			if (!labels.TryGetValue(row.Detail, out int target)) return ($"if {jump}, go to {row.Detail}", AsmCost.None);

			string first = target + 1 < rows.Count ? rows[target + 1].Kind == AsmRowKind.Source && target + 2 < rows.Count ? rows[target + 2].Detail : rows[target + 1].Detail : string.Empty;

			if (first.Contains("CORINFO_HELP_RNGCHKFAIL", StringComparison.Ordinal)) return ($"bounds check: throws if {LengthField().Replace(jump, "the length")}", AsmCost.BoundsCheck);
			if (first.Contains("CORINFO_HELP_OVERFLOW", StringComparison.Ordinal)) return ("overflow check: throws if the result didn't fit", AsmCost.None);

			return (target < index && loops[index] > 0 && loops[target] == loops[index] ? $"loop again if {jump}" : $"if {jump}, go to {row.Detail}", AsmCost.None);
		}

		if (name.StartsWith("set", StringComparison.Ordinal) && Condition(name.AsSpan(3), compared) is { } set) return ($"{a} = 1 if {set}, otherwise 0", AsmCost.None);
		if (name.StartsWith("cmov", StringComparison.Ordinal) && Condition(name.AsSpan(4), compared) is { } move) return ($"if {move}, {a} = {b}", AsmCost.None);

		switch (name) {
			case "ret": return ("return", AsmCost.None);
			case "int3": return ("never reached", AsmCost.None);
			case "nop": return ("does nothing, padding", AsmCost.None);
			case "push": return ($"save {a}, it belongs to the caller", AsmCost.None);
			case "pop": return ($"put the caller's {a} back", AsmCost.None);
			case "cdq" or "cqo": return ("get ready to divide", AsmCost.None);
			case "vzeroupper": return ("tidy up after vector code", AsmCost.None);
			case "idiv" or "div": return ($"divide by {(parts.Length > 1 ? b : a)}", AsmCost.Division);
			case "neg": return Changes($"{a} = -{a}", a, ref compared);
			case "not": return ($"flip every bit of {a}", AsmCost.None);
			case "inc": return Changes($"{a} += 1", a, ref compared);
			case "dec": return Changes($"{a} -= 1", a, ref compared);
			case "popcnt": return ($"{a} = number of 1 bits in {b}", AsmCost.None);
			case "lzcnt" or "tzcnt": return ($"{a} = number of {(name == "lzcnt" ? "leading" : "trailing")} zero bits in {b}", AsmCost.None);
			case "movzx" or "movsx" or "movsxd": return ($"{a} = {b}, widened", AsmCost.None);
			case "shlx": return ($"{a} = {b} << {c}", AsmCost.None);
			case "shrx" or "sarx": return ($"{a} = {b} >> {c}", AsmCost.None);
			case "lea": return (parts.Length > 1 && parts[1].StartsWith('[') ? $"{a} = {Address(parts[1])}" : $"{a} = address of {Address(parts.Length > 1 ? parts[1] : string.Empty)}", AsmCost.None);

			case "cmp" or "vucomisd" or "vucomiss" or "vcomisd" or "vcomiss":
				compared = (a, b);

				if (NullCheck().Match(row.Detail) is { Success: true } check && parts[1].EndsWith(check.Groups["name"].ValueSpan, StringComparison.Ordinal)) return ($"make sure r{check.Groups["name"].ValueSpan} isn't null", AsmCost.None);

				return ($"compare {a} with {b}", AsmCost.None);

			case "test":
				compared = (parts.Length > 1 && parts[0] == parts[1] ? a : $"({a} & {b})", "0");
				return (parts.Length > 1 && parts[0] == parts[1] ? $"check {a} against 0 or null" : parts[0].Contains("reloc", StringComparison.Ordinal) ? "check a flag, usually \"is this class set up yet\"" : $"check the bits {a} & {b}", AsmCost.None);

			case "sub" when a == "rsp": return ("make room on the stack", AsmCost.None);
			case "add" when a == "rsp": return ("give the stack space back", AsmCost.None);
			case "add": return Changes($"{a} += {b}", a, ref compared);
			case "sub": return Changes($"{a} -= {b}", a, ref compared);
			case "and": return Changes($"{a} &= {b}", a, ref compared);
			case "or": return Changes($"{a} |= {b}", a, ref compared);
			case "xor": return parts.Length > 1 && parts[0] == parts[1] ? ($"{a} = 0", AsmCost.None) : Changes($"{a} ^= {b}", a, ref compared);
			case "shl" or "sal": return Changes($"{a} <<= {b}", a, ref compared);
			case "shr" or "sar": return Changes($"{a} >>= {b}", a, ref compared);
			case "imul" or "mul" or "mulx": return (parts.Length > 2 ? $"{a} = {b} * {c}" : a.Contains(':') ? $"{a} = {a[(a.IndexOf(':') + 1)..]} * {b}" : $"{a} *= {b}", AsmCost.None);
		}

		if (name.StartsWith("lock", StringComparison.Ordinal) || name is "xchg" or "cmpxchg" or "xadd") return ("update shared memory safely across threads", AsmCost.None);
		if (name.StartsWith("rep", StringComparison.Ordinal)) return (name.Contains("stos", StringComparison.Ordinal) ? "fill memory, usually with zeros" : "copy a block of memory", AsmCost.None);

		if (name.StartsWith("vxorp", StringComparison.Ordinal) || name == "vpxor") return parts.Length > 2 && parts[1] == parts[2] ? ($"{a} = 0", AsmCost.None) : ($"{a} = {b} ^ {c}", AsmCost.None);
		if (name.StartsWith("vand", StringComparison.Ordinal) || name.StartsWith("vpand", StringComparison.Ordinal)) return ($"{a} = {b} & {c}", AsmCost.None);
		if (name.StartsWith("vor", StringComparison.Ordinal) || name.StartsWith("vpor", StringComparison.Ordinal)) return ($"{a} = {b} | {c}", AsmCost.None);
		if (name.StartsWith("vcmp", StringComparison.Ordinal) || name.StartsWith("vpcmp", StringComparison.Ordinal)) return ($"compare {b} with {c}{Lanes(row.Detail)}", AsmCost.None);
		if (name.StartsWith("vcvt", StringComparison.Ordinal)) return ($"convert {(parts.Length > 2 ? c : b)} to another number type", AsmCost.None);
		if (name.StartsWith("vsqrt", StringComparison.Ordinal)) return ($"{a} = square root of {(parts.Length > 2 ? c : b)}", AsmCost.None);

		if (name.StartsWith("mov", StringComparison.Ordinal) || name.StartsWith("vmov", StringComparison.Ordinal)) return (Move(parts, a, b) + Lanes(row.Detail), AsmCost.None);

		if (Math(name) is { } sign && parts.Length > 2) return ($"{a} = {b} {sign} {c}{Lanes(row.Detail)}", sign == "/" ? AsmCost.Division : AsmCost.None);

		return (Lanes(row.Detail).TrimStart(' ', ','), AsmCost.None);
	}

	private static (string, AsmCost) Changes(string text, string target, ref (string Left, string Right) compared) {
		compared = (target, "0");
		return (text, AsmCost.None);
	}

	private static string? Math(ReadOnlySpan<char> name) {
		if (name.Length < 5 || name[0] != 'v') return null;

		name = name[1..];

		if (name.StartsWith("padd") || name.StartsWith("add")) return "+";
		if (name.StartsWith("psub") || name.StartsWith("sub")) return "-";
		if (name.StartsWith("pmull") || name.StartsWith("mul")) return "*";

		return name.StartsWith("div") ? "/" : null;
	}

	private static string Lanes(string operands) => operands.Contains("zmm", StringComparison.Ordinal) ? ", 64 bytes at once" : operands.Contains("ymm", StringComparison.Ordinal) ? ", 32 bytes at once" : string.Empty;

	private static string Move(string[] parts, string a, string b) {
		if (parts.Length < 2) return string.Empty;

		bool toMemory = parts[0].Contains('[');
		bool fromMemory = parts[1].Contains('[');

		if (toMemory) return IsStack(parts[0]) ? $"keep {b} on the stack for later" : $"write {b} to {a}";
		if (fromMemory) return IsStack(parts[1]) ? $"get {a} back from the stack" : $"{a} = {b}";
		if (parts[1].StartsWith("0x7F", StringComparison.OrdinalIgnoreCase) && parts[1].Length > 10) return $"{a} = a fixed address, such as a type";

		return $"{a} = {b}";
	}

	private static bool IsStack(string operand) => operand.Contains("[rsp", StringComparison.Ordinal) || operand.Contains("[rbp", StringComparison.Ordinal);

	private static string Address(string operand) {
		int open = operand.IndexOf('[');
		int close = operand.LastIndexOf(']');
		return open < 0 || close < open ? operand : Hex().Replace(Terms().Replace(operand[(open + 1)..close], " $0 "), static match => int.Parse(match.Groups["value"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
	}

	private static string Value(string operand) {
		if (!operand.Contains('[')) return operand;
		if (operand.Contains("reloc", StringComparison.Ordinal)) return "a constant";

		return IsStack(operand) ? "a stack value" : $"memory[{Address(operand)}]";
	}

	private static string[] Operands(string text) {
		int comment = text.IndexOf(';');
		return (comment < 0 ? text : text[..comment]).Split(", ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
	}

	private static string? Condition(ReadOnlySpan<char> code, (string Left, string Right) compared) {
		string? sign = code switch {
			"e" or "z" => "==",
			"ne" or "nz" => "!=",
			"l" or "b" or "s" => "<",
			"le" or "be" => "<=",
			"g" or "a" => ">",
			"ge" or "ae" or "ns" => ">=",
			_ => null,
		};

		if (sign is not null) return compared.Left.Length == 0 ? "the last check says so" : $"{compared.Left} {sign} {compared.Right}";

		return code is "o" ? "the result didn't fit" : code is "no" ? "the result fit" : code is "p" ? "either is NaN" : code is "np" ? "neither is NaN" : null;
	}

	private static (string, AsmCost) Call(string operands) {
		int helper = operands.IndexOf("CORINFO_HELP_", StringComparison.Ordinal);

		if (helper >= 0) return Helper(operands.AsSpan(helper + "CORINFO_HELP_".Length).TrimEnd(']'));

		if (Callee().Match(operands) is not { Success: true } match) return ("call through a pointer", AsmCost.None);

		string full = match.Groups["type"].Value;
		string method = match.Groups["name"].Value;
		string type = ShortType(full);
		string target = method == ".ctor" ? $"the {type} constructor" : method == ".cctor" ? $"the static constructor of {type}" : $"{type}.{method}";
		string slot = match.Groups["slot"].Value;

		if (method.StartsWith("Throw", StringComparison.Ordinal)) return ("throw an exception", AsmCost.None);
		if (slot == "r11") return ($"interface call to {target}", AsmCost.InterfaceCall);
		if (slot.Length > 0 && method == "Invoke") return ($"call the {type} delegate", AsmCost.DelegateCall);
		if (slot.Length > 0) return ($"virtual call to {target}", AsmCost.VirtualCall);
		if (full.StartsWith("System.Linq.Enumerable", StringComparison.Ordinal)) return ($"LINQ: {method}", AsmCost.Linq);
		if (type == "Activator" && method == "CreateInstance") return ("create the object through Activator", AsmCost.Allocation);
		if (full == "System.String" && method is "Concat" or "Format" or "Join" or "Substring" or "Replace" or "Insert" or "Remove" or ".ctor" or "ToUpper" or "ToLower" or "ToUpperInvariant" or "ToLowerInvariant" or "PadLeft" or "PadRight") return (method == ".ctor" ? "make a new string" : $"make a new string with {method}", AsmCost.String);
		if (type == "DefaultInterpolatedStringHandler" && method == "ToStringAndClear") return ("make the finished $\"...\" string", AsmCost.String);

		return ("call " + target, AsmCost.None);
	}

	private static (string, AsmCost) Helper(ReadOnlySpan<char> name) {
		if (name.StartsWith("NEWARR")) return ("allocate an array", AsmCost.Allocation);
		if (name.StartsWith("NEW")) return ("allocate an object (new, boxing, a lambda or a delegate)", AsmCost.Allocation);
		if (name.StartsWith("BOX")) return ("box a value: allocates an object to hold it", AsmCost.Allocation);
		if (name.StartsWith("RNGCHKFAIL")) return ("throw IndexOutOfRangeException", AsmCost.None);
		if (name.StartsWith("OVERFLOW")) return ("throw OverflowException", AsmCost.None);
		if (name.StartsWith("THROWDIVZERO")) return ("throw DivideByZeroException", AsmCost.None);
		if (name.StartsWith("THROW") || name.StartsWith("RETHROW")) return ("throw the exception", AsmCost.None);
		if (name.StartsWith("ISINSTANCEOF")) return ("check the type (is / as)", AsmCost.Cast);
		if (name.StartsWith("CHKCAST")) return ("cast, throws if the type is wrong", AsmCost.Cast);
		if (name.Contains("ASSIGN_REF", StringComparison.Ordinal) || name.Contains("ASSIGN_BYREF", StringComparison.Ordinal)) return ("store an object reference and tell the GC", AsmCost.ReferenceStore);
		if (name.Contains("STATIC_BASE", StringComparison.Ordinal)) return ("make sure the class's static fields are set up", AsmCost.None);
		if (name.StartsWith("MEMSET") || name.StartsWith("MEMZERO")) return ("fill a block of memory", AsmCost.None);
		if (name.StartsWith("MEMCPY")) return ("copy a block of memory", AsmCost.None);
		if (name.StartsWith("POLL_GC")) return ("let the garbage collector run if it wants to", AsmCost.None);
		if (name.StartsWith("RUNTIMEHANDLE")) return ("look up the generic type", AsmCost.None);

		return ("call a runtime helper", AsmCost.None);
	}

	private static string ShortType(ReadOnlySpan<char> type) {
		int generic = type.IndexOfAny('`', '[');

		if (generic >= 0) type = type[..generic];

		return new string(type[(type.LastIndexOfAny('.', '+') + 1)..]);
	}

	[GeneratedRegex(@"^(?:\[(?<slot>r\w+)(?:\+0x[0-9A-Fa-f]+)?\])?\[?(?<type>[^:]+):(?<name>[^\[(:]+)")]
	private static partial Regex Callee();

	[GeneratedRegex(@"\b0x(?<value>[0-9A-Fa-f]{1,4})\b")]
	private static partial Regex Hex();

	[GeneratedRegex(@"memory\[\w+ \+ 8\]")]
	private static partial Regex LengthField();

	[GeneratedRegex(@"\[r(?<name>\w+)\], ")]
	private static partial Regex NullCheck();

	[GeneratedRegex(@"[+-]")]
	private static partial Regex Terms();
}
