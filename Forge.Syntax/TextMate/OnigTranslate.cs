using System.Globalization;
using System.Text;

namespace Forge.Syntax.TextMate;

public static class OnigTranslate
{
	public static string Translate(string pattern) {
		OnigParser parser = new(pattern);

		return parser.Parse() is { } root ? new OnigEmitter(parser.Groups).Emit(root) : pattern;
	}
}

internal abstract record OnigNode;

internal sealed record OnigAtom(string Text) : OnigNode;

internal sealed record OnigSequence(List<OnigNode> Items) : OnigNode;

internal sealed record OnigAlternation(List<OnigNode> Branches) : OnigNode;

internal sealed record OnigGroup(string Open, string PlainOpen, OnigNode Body) : OnigNode;

internal sealed record OnigQuantifier(OnigNode Target, string Text, bool Possessive) : OnigNode;

internal sealed record OnigCall(string Name, bool Reference) : OnigNode;

internal sealed class OnigGroups
{
	public List<OnigGroup?> ByNumber { get; } = [null];

	public Dictionary<string, int> ByName { get; } = [with(StringComparer.Ordinal)];

	public int Resolve(string name) {
		if (ByName.TryGetValue(name, out int number)) return number;

		return int.TryParse(name, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number) && number >= 0 && number < ByNumber.Count ? number : -1;
	}
}

internal sealed class OnigParser(string pattern)
{
	private const string AnyCharacter = @"[\s\S]";
	private const string LineBreak = @"(?>\r\n|[\n\x0B\f\r\u0085\u2028\u2029])";

	public const string LineStart = @"^(?!\z)";
	public const string LineEnd = "$";

	private int _at;
	private bool _extended;

	public OnigGroups Groups { get; } = new();

	public OnigNode? Parse() {
		OnigNode root = Alternation();

		if (_at < pattern.Length) return null;

		Groups.ByNumber[0] = new OnigGroup("(?:", "(?:", root);
		return root;
	}

	private bool Peek(ReadOnlySpan<char> text) => pattern.AsSpan(_at).StartsWith(text, StringComparison.Ordinal);

	private bool Take(ReadOnlySpan<char> text) {
		if (!Peek(text)) return false;

		_at += text.Length;
		return true;
	}

	private OnigNode Alternation() {
		bool extended = _extended;
		List<OnigNode> branches = [Sequence()];

		while (Take("|")) branches.Add(Sequence());

		_extended = extended;
		return branches.Count == 1 ? branches[0] : new OnigAlternation(branches);
	}

	private OnigSequence Sequence() {
		List<OnigNode> items = [];

		while (true) {
			SkipIgnored();

			if (_at >= pattern.Length || pattern[_at] is '|' or ')') return new OnigSequence(items);

			OnigNode atom = Atom();
			SkipIgnored();

			while (_at < pattern.Length && Quantifier(atom) is { } repeated) {
				atom = repeated;
				SkipIgnored();
			}

			items.Add(atom);
		}
	}

	private void SkipIgnored() {
		while (_at < pattern.Length) {
			if (Peek("(?#")) {
				while (_at < pattern.Length && pattern[_at] != ')') _at += pattern[_at] == '\\' ? 2 : 1;

				_at = Math.Min(_at + 1, pattern.Length);
			}
			else if (_extended && char.IsWhiteSpace(pattern[_at])) _at++;
			else if (_extended && pattern[_at] == '#') while (_at < pattern.Length && pattern[_at] != '\n') _at++;
			else return;
		}
	}

	private OnigQuantifier? Quantifier(OnigNode target) {
		string text;
		bool interval = false;
		bool exact = false;
		bool possessive = false;

		if (pattern[_at] is '*' or '+' or '?') text = pattern[_at++].ToString();
		else if (pattern[_at] == '{' && Interval(out text, out exact, out possessive)) interval = true;
		else return null;

		if (possessive) return new OnigQuantifier(target, text, true);
		if (!exact && Take("?")) return new OnigQuantifier(target, text + "?", false);

		return new OnigQuantifier(target, text, !interval && Take("+"));
	}

	private bool Interval(out string text, out bool exact, out bool possessive) {
		text = string.Empty;
		exact = possessive = false;

		int end = pattern.IndexOf('}', _at);

		if (end < 0) return false;

		ReadOnlySpan<char> body = pattern.AsSpan(_at + 1, end - _at - 1);
		int comma = body.IndexOf(',');
		int low = 0;
		int high = -1;

		if (body.Length == 0 || comma == 0 && body.Length == 1) return false;
		if ((comma < 0 ? body : body[..comma]) is { Length: > 0 } first && !int.TryParse(first, NumberStyles.None, null, out low)) return false;
		if (comma >= 0 && body[(comma + 1)..] is { Length: > 0 } second && !int.TryParse(second, NumberStyles.None, null, out high)) return false;

		_at = end + 1;
		exact = comma < 0;
		possessive = high >= 0 && low > high;

		if (possessive) (low, high) = (high, low);

		text = exact ? $"{{{low}}}" : high < 0 ? $"{{{low},}}" : $"{{{low},{high}}}";
		return true;
	}

	private OnigNode Atom() {
		char c = pattern[_at];

		switch (c) {
			case '(':
				_at++;
				return Group();

			case '[':
				_at++;
				return Class().Build();

			case '\\' when _at + 1 < pattern.Length:
				_at++;
				return Escape();

			case '^' or '$' or '.':
				_at++;
				return new OnigAtom(c switch { '^' => LineStart, '$' => LineEnd, _ => "." });

			default:
				return new OnigAtom(OnigText.Literal(Rune()));
		}
	}

	private int Rune() {
		if (char.IsHighSurrogate(pattern[_at]) && _at + 1 < pattern.Length && char.IsLowSurrogate(pattern[_at + 1])) {
			_at += 2;
			return char.ConvertToUtf32(pattern[_at - 2], pattern[_at - 1]);
		}

		return pattern[_at++];
	}

	private OnigNode Group() {
		if (!Take("?")) return Capture(null);

		if (Take("~")) return new OnigQuantifier(new OnigGroup("(?:", "(?:", new OnigSequence([new OnigGroup("(?!", "(?!", Body()), new OnigAtom(AnyCharacter)])), "*", false);

		foreach (string open in (ReadOnlySpan<string>)[":", "=", "!", ">", "<=", "<!"])
			if (Take(open)) return new OnigGroup("(?" + open, "(?" + open, Body());

		if (pattern.AsSpan(_at) is ['<' or '\'', ..]) {
			char close = pattern[_at] == '<' ? '>' : '\'';
			int end = pattern.IndexOf(close, _at + 1);

			if (end > 0) {
				string name = pattern[(_at + 1)..end];
				_at = end + 1;
				return Capture(name);
			}
		}

		return Options();
	}

	private OnigGroup Capture(string? name) {
		int number = Groups.ByNumber.Count;
		Groups.ByNumber.Add(null);

		if (name is not null) Groups.ByName[name] = number;

		OnigGroup group = new("(", "(?:", Body());
		Groups.ByNumber[number] = group;
		return group;
	}

	private OnigNode Body() {
		bool extended = _extended;
		OnigNode body = Alternation();

		_extended = extended;
		Take(")");
		return body;
	}

	private OnigNode Options() {
		StringBuilder on = new();
		StringBuilder off = new();
		bool enable = true;
		bool outer = _extended;
		bool extended = outer;

		while (_at < pattern.Length && pattern[_at] is not (':' or ')')) {
			switch (pattern[_at++]) {
				case '-':
					enable = false;
					break;

				case 'x':
					extended = enable;
					break;

				case 'm':
					(enable ? on : off).Append('s');
					break;

				case 'i':
					(enable ? on : off).Append('i');
					break;
			}
		}

		bool isolated = Take(")");

		if (!isolated) Take(":");

		_extended = extended;

		string flags = off.Length > 0 ? $"{on}-{off}" : on.ToString();
		string open = $"(?{flags}:";

		if (!isolated) {
			OnigNode body = Alternation();
			Take(")");
			_extended = outer;
			return new OnigGroup(open, open, body);
		}

		OnigNode rest = Alternation();
		return flags.Length == 0 && rest is OnigSequence ? rest : new OnigGroup(open, open, rest);
	}

	private OnigNode Escape() {
		char c = pattern[_at];

		if (c is 'k' or 'g' && _at + 1 < pattern.Length && pattern[_at + 1] is '<' or '\'') {
			int end = pattern.IndexOf(pattern[_at + 1] == '<' ? '>' : '\'', _at + 2);

			if (end > 0) {
				string name = pattern[(_at + 2)..end];
				_at = end + 1;

				if (name is ['-' or '+', ..] && int.TryParse(name, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int relative)) name = (Groups.ByNumber.Count + relative + (relative > 0 ? -1 : 0)).ToString(CultureInfo.InvariantCulture);

				return new OnigCall(name, c == 'k');
			}
		}

		if (c is >= '1' and <= '9') {
			int start = _at;

			while (_at < pattern.Length && char.IsAsciiDigit(pattern[_at])) _at++;

			return new OnigAtom($@"(?:\{pattern.AsSpan(start, _at - start)})");
		}

		if (c is 'A' or 'z' or 'Z' or 'G' or 'b' or 'B' or 'w' or 'W' or 'd' or 'D' or 's' or 'S') {
			_at++;
			return new OnigAtom(c == 'z' ? @"(?:$(?!\n)(?<!\n))" : $@"\{c}");
		}

		if (c is 'h' or 'H') {
			_at++;
			return new OnigAtom(c == 'h' ? "[0-9a-fA-F]" : "[^0-9a-fA-F]");
		}

		if (c is 'R' or 'N' or 'O') {
			_at++;
			return new OnigAtom(c switch { 'R' => LineBreak, 'N' => @"[^\n]", _ => AnyCharacter });
		}

		if (Property(out string? members, out bool negated)) return new OnigAtom($"[{(negated ? "^" : "")}{members}]");

		return new OnigAtom(OnigText.Literal(CodePoint()));
	}

	private bool Property(out string? members, out bool negated) {
		members = null;
		negated = false;

		if (pattern[_at] is not ('p' or 'P') || _at + 1 >= pattern.Length || pattern[_at + 1] != '{') return false;

		int end = pattern.IndexOf('}', _at);

		if (end < 0) return false;

		ReadOnlySpan<char> name = pattern.AsSpan(_at + 2, end - _at - 2);
		negated = pattern[_at] == 'P';

		if (name is ['^', ..]) {
			negated = !negated;
			name = name[1..];
		}

		members = OnigText.Property(name);
		_at = end + 1;
		return true;
	}

	private int CodePoint() {
		char c = pattern[_at];

		if (c == 'x' && _at + 1 < pattern.Length && pattern[_at + 1] == '{' && pattern.IndexOf('}', _at) is int close and > 0 && int.TryParse(pattern.AsSpan(_at + 2, close - _at - 2), NumberStyles.HexNumber, null, out int wide)) {
			_at = close + 1;
			return wide;
		}

		if (c is 'x' or 'u') {
			int digits = 0;
			int limit = c == 'x' ? 2 : 4;

			while (digits < limit && _at + 1 + digits < pattern.Length && char.IsAsciiHexDigit(pattern[_at + 1 + digits])) digits++;

			if (digits > 0 && (c == 'x' || digits == 4)) {
				int value = int.Parse(pattern.AsSpan(_at + 1, digits), NumberStyles.HexNumber);
				_at += digits + 1;
				return value;
			}
		}

		if (c == '0') {
			int start = _at;

			while (_at < pattern.Length && _at - start < 3 && pattern[_at] is >= '0' and <= '7') _at++;

			int value = 0;

			for (int i = start; i < _at; i++) value = (value * 8) + pattern[i] - '0';

			return value;
		}

		if (c is 'n' or 't' or 'r' or 'f' or 'v' or 'a' or 'e') {
			_at++;
			return c switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'f' => '\f', 'v' => '\v', 'a' => '\a', _ => 27 };
		}

		return Rune();
	}

	private OnigClass Class() {
		OnigClass set = new() { Negated = Take("^") };
		bool first = true;
		int previous = -1;

		while (_at < pattern.Length) {
			if (pattern[_at] == ']' && !first) {
				_at++;
				return set;
			}

			first = false;

			if (Take("&&")) {
				set.Intersect();
				previous = -1;
				continue;
			}

			if (pattern[_at] == '[') {
				if (Posix(set)) {
					previous = -1;
					continue;
				}

				_at++;
				set.Add(Class());
				previous = -1;
				continue;
			}

			if (pattern[_at] == '-' && previous >= 0 && _at + 1 < pattern.Length && pattern[_at + 1] is not ']') {
				int dash = _at++;

				if (pattern[_at] != '[' && Member(set, add: false) is >= 0 and int high) {
					set.AddRange(previous, high);
					previous = -1;
					continue;
				}

				_at = dash + 1;
				set.AddRange(previous, previous);
				set.AddRange('-', '-');
				previous = -1;
				continue;
			}

			if (previous >= 0) set.AddRange(previous, previous);

			previous = Member(set, add: true);

			if (previous >= 0 && !(_at < pattern.Length && pattern[_at] == '-')) {
				set.AddRange(previous, previous);
				previous = -1;
			}
		}

		return set;
	}

	private int Member(OnigClass set, bool add) {
		if (pattern[_at] != '\\' || _at + 1 >= pattern.Length) return Rune();

		char c = pattern[++_at];

		if (c is 'w' or 'W' or 'd' or 'D' or 's' or 'S' or 'h' or 'H') {
			_at++;

			if (add && c == 'H') set.AddNode(new OnigAtom("[^0-9a-fA-F]"));
			else if (add) set.AddRaw(c == 'h' ? "0-9a-fA-F" : $@"\{c}");

			return -1;
		}

		if (Property(out string? members, out bool negated)) {
			if (!add) return -1;

			if (negated) set.AddNode(new OnigAtom($"[^{members}]"));
			else set.AddRaw(members!);

			return -1;
		}

		if (c != 'b') return CodePoint();

		_at++;
		return '\b';
	}

	private bool Posix(OnigClass set) {
		if (_at + 1 >= pattern.Length || pattern[_at + 1] != ':') return false;

		int end = pattern.IndexOf(":]", _at + 2, StringComparison.Ordinal);

		if (end < 0) return false;

		ReadOnlySpan<char> name = pattern.AsSpan(_at + 2, end - _at - 2);
		bool negated = name is ['^', ..];

		if (OnigText.Posix(negated ? name[1..] : name) is not { } members) return false;

		if (negated) set.AddNode(new OnigAtom($"[^{members}]"));
		else set.AddRaw(members);

		_at = end + 2;
		return true;
	}
}

internal sealed class OnigClass
{
	private readonly StringBuilder _members = new();
	private readonly List<OnigNode> _others = [];
	private readonly List<OnigNode> _intersected = [];

	public bool Negated { get; init; }

	public void AddRaw(string members) => _members.Append(members);

	public void AddNode(OnigNode node) => _others.Add(node);

	public void Add(OnigClass nested) {
		if (nested.Negated || nested._others.Count > 0 || nested._intersected.Count > 0) _others.Add(nested.Build());
		else _members.Append(nested._members);
	}

	public void AddRange(int low, int high) {
		if (low > high) return;

		if (low <= 0xFFFF) {
			int end = Math.Min(high, 0xFFFF);

			OnigText.AppendMember(_members, (char)low);

			if (end > low) OnigText.AppendMember(_members.Append('-'), (char)end);
		}

		for (int from = Math.Max(low, 0x10000); from <= high;) {
			int to = Math.Min(high, from | 0x3FF);

			if ((from & 0x3FF) == 0 && (high & 0x3FF) == 0x3FF) to = high;
			else if ((from & 0x3FF) == 0 && high - from > 0x400) to = (high & ~0x3FF) - 1;

			string first = char.ConvertFromUtf32(from);
			string last = char.ConvertFromUtf32(to);

			_others.Add(new OnigAtom(first[0] == last[0] ? $@"(?:\u{(int)first[0]:X4}[\u{(int)first[1]:X4}-\u{(int)last[1]:X4}])" : $@"(?:[\u{(int)first[0]:X4}-\u{(int)last[0]:X4}][\uDC00-\uDFFF])"));
			from = to + 1;
		}
	}

	public void Intersect() {
		_intersected.Add(Union());
		_members.Clear();
		_others.Clear();
	}

	private OnigNode Union() {
		List<OnigNode> parts = [.. _others];

		if (_members.Length > 0) parts.Insert(0, new OnigAtom($"[{_members}]"));

		return parts.Count switch {
			0 => new OnigAtom("(?!)"),
			1 => parts[0],
			_ => new OnigGroup("(?:", "(?:", new OnigAlternation(parts)),
		};
	}

	public OnigNode Build() {
		if (_others.Count == 0 && _intersected.Count == 0) return new OnigAtom(_members.Length == 0 ? Negated ? @"[\s\S]" : "(?!)" : $"[{(Negated ? "^" : "")}{_members}]");

		OnigNode set = Union();

		if (_intersected.Count > 0) set = new OnigGroup("(?:", "(?:", new OnigSequence([.. _intersected.Select(static node => new OnigGroup("(?=", "(?=", node)), set]));

		return Negated ? new OnigGroup("(?:", "(?:", new OnigSequence([new OnigGroup("(?!", "(?!", set), new OnigAtom(@"[\s\S]")])) : set;
	}
}

internal static class OnigText
{
	public static string Literal(int code) {
		if (code > 0xFFFF) return $"(?:{char.ConvertFromUtf32(code)})";

		char c = (char)code;

		if (c < ' ' || c == 0x7F || char.IsSurrogate(c)) return $@"\u{code:X4}";

		return char.IsAsciiLetterOrDigit(c) || c > 0x7F || c is '_' or ' ' or '"' or '\'' or '<' or '>' or '/' or ',' or ';' or ':' or '=' or '!' or '@' or '%' or '&' or '~' or '`' or '-' ? c.ToString() : $@"\{c}";
	}

	public static void AppendMember(StringBuilder builder, char c) {
		if (c < ' ' || c == 0x7F || char.IsSurrogate(c)) builder.Append($@"\u{(int)c:X4}");
		else if (c is '\\' or '[' or ']' or '^' or '-') builder.Append('\\').Append(c);
		else builder.Append(c);
	}

	public static string? Posix(ReadOnlySpan<char> name) => name switch {
		"alpha" => @"\p{L}\p{M}\p{Nl}",
		"alnum" => @"\p{L}\p{M}\p{Nl}\p{Nd}",
		"digit" => @"\p{Nd}",
		"upper" => @"\p{Lu}",
		"lower" => @"\p{Ll}",
		"space" => @"\s",
		"blank" => @" \t",
		"punct" => @"\p{P}\p{S}",
		"word" => @"\w",
		"xdigit" => "0-9a-fA-F",
		"cntrl" => @"\p{Cc}",
		"print" => @"\p{L}\p{M}\p{N}\p{P}\p{S}\p{Zs}",
		"graph" => @"\p{L}\p{M}\p{N}\p{P}\p{S}",
		"ascii" => @"\u0000-\u007F",
		_ => null,
	};

	public static string Property(ReadOnlySpan<char> name) {
		Span<char> lowered = stackalloc char[Math.Min(name.Length, 64)];
		int length = 0;

		foreach (char c in name)
			if (c is not ('_' or ' ' or '-') && length < lowered.Length) lowered[length++] = char.ToLowerInvariant(c);

		ReadOnlySpan<char> key = lowered[..length];

		if (Posix(key) is { } posix) return posix;

		return key switch {
			"alphabetic" => @"\p{L}\p{M}\p{Nl}",
			"uppercase" or "uppercaseletter" => @"\p{Lu}",
			"lowercase" or "lowercaseletter" => @"\p{Ll}",
			"titlecaseletter" => @"\p{Lt}",
			"modifierletter" => @"\p{Lm}",
			"otherletter" => @"\p{Lo}",
			"letter" => @"\p{L}",
			"mark" => @"\p{M}",
			"number" => @"\p{N}",
			"decimalnumber" => @"\p{Nd}",
			"letternumber" => @"\p{Nl}",
			"punctuation" => @"\p{P}",
			"symbol" => @"\p{S}",
			"separator" => @"\p{Z}",
			"other" => @"\p{C}",
			"whitespace" => @"\s",
			"idstart" or "xidstart" => @"\p{L}\p{Nl}",
			"idcontinue" or "xidcontinue" => @"\w",
			"emoji" or "extendedpictographic" => @"\u00A9\u00AE\u203C-\u3299\uD83C-\uD83E\uDC00-\uDFFF",
			"han" => @"\u2E80-\u2FD5\u3005\u3007\u3021-\u3029\u3038-\u303B\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF",
			"hiragana" => @"\u3041-\u3096\u309D-\u309F",
			"katakana" => @"\u30A1-\u30FA\u30FD-\u30FF\u31F0-\u31FF\uFF66-\uFF9D",
			"hangul" => @"\u1100-\u11FF\u3131-\u318E\uAC00-\uD7A3",
			"latin" => @"A-Za-z\u00AA\u00BA\u00C0-\u00D6\u00D8-\u00F6\u00F8-\u02B8\u1E00-\u1EFF\uFF21-\uFF3A\uFF41-\uFF5A",
			"greek" => @"\u0370-\u03FF\u1F00-\u1FFF",
			"cyrillic" => @"\u0400-\u052F\u1C80-\u1C8F\u2DE0-\u2DFF\uA640-\uA69F",
			"arabic" => @"\u0600-\u06FF\u0750-\u077F\uFB50-\uFDFF\uFE70-\uFEFC",
			"hebrew" => @"\u0591-\u05F4\uFB1D-\uFB4F",
			"thai" => @"\u0E01-\u0E3A\u0E40-\u0E5B",
			_ => $@"\p{{{name}}}",
		};
	}
}

internal sealed class OnigEmitter(OnigGroups groups)
{
	private const int RecursionLimit = 3;

	private readonly StringBuilder _builder = new();
	private readonly Dictionary<int, int> _active = [];

	private bool _inCall;

	public string Emit(OnigNode root) {
		Write(root);
		return _builder.ToString();
	}

	private void Write(OnigNode node) {
		switch (node) {
			case OnigAtom atom:
				_builder.Append(atom.Text);
				break;

			case OnigSequence sequence:
				foreach (OnigNode item in sequence.Items) WriteScoped(item, item is OnigAlternation);

				break;

			case OnigAlternation alternation:
				for (int i = 0; i < alternation.Branches.Count; i++) {
					if (i > 0) _builder.Append('|');

					Write(alternation.Branches[i]);
				}

				break;

			case OnigGroup group:
				_builder.Append(_inCall ? group.PlainOpen : group.Open);
				Write(group.Body);
				_builder.Append(')');
				break;

			case OnigQuantifier quantifier:
				if (quantifier.Possessive) _builder.Append("(?>");

				WriteScoped(quantifier.Target, quantifier.Target is OnigSequence or OnigAlternation or OnigQuantifier { Possessive: false } or OnigAtom { Text: OnigParser.LineStart or OnigParser.LineEnd });
				_builder.Append(quantifier.Text);

				if (quantifier.Possessive) _builder.Append(')');

				break;

			case OnigCall call:
				Call(call);
				break;
		}
	}

	private void WriteScoped(OnigNode node, bool wrap) {
		if (wrap) _builder.Append("(?:");

		Write(node);

		if (wrap) _builder.Append(')');
	}

	private void Call(OnigCall call) {
		int number = groups.Resolve(call.Name);

		if (call.Reference) {
			_builder.Append(number > 0 ? $@"(?:\{number})" : "(?!)");
			return;
		}

		int depth = _active.GetValueOrDefault(number);

		if (number < 0 || depth >= RecursionLimit || groups.ByNumber[number] is not { } target) {
			_builder.Append("(?!)");
			return;
		}

		bool nested = _inCall;
		_active[number] = depth + 1;
		_inCall = true;
		_builder.Append("(?:");
		Write(target.Body);
		_builder.Append(')');
		_inCall = nested;
		_active[number] = depth;
	}
}
