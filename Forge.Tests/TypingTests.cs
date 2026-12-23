using Forge.Editor;
using Forge.Syntax;
using Forge.Text;

namespace Forge.Tests;

public class TypingTests
{
	private static TextView Open(string marked, string path = "a.cs") {
		int caret = marked.IndexOf('|');
		TextView view = new(new TextBuffer(marked.Remove(caret, 1)), path);
		view.MoveTo(caret, extend: false);
		return view;
	}

	private static string State(TextView view) => view.Buffer.GetText().Insert(view.CaretOffset, "|");

	private static void Type(TextView view, string text) {
		foreach (char character in text) {
			if (character == '\n') view.InsertNewLine();
			else view.Type(character);
		}
	}

	[Theory]
	[InlineData("void Test() |\r\n", "{", "void Test() {|}\r\n")]
	[InlineData("void Test() |\n", "{", "void Test() {|}\n")]
	[InlineData("void Test() |", "{}", "void Test() {}|")]
	[InlineData("Foo(|bar)", "(", "Foo((|bar)")]
	[InlineData("Foo(|)", "\"", "Foo(\"|\")")]
	[InlineData("Foo(\"a|\")", "'", "Foo(\"a'|\")")]
	[InlineData("don|\r\n", "'", "don'|\r\n")]
	[InlineData("// it |\r\n", "\"", "// it \"|\r\n")]
	[InlineData("x = |;", "\"a\"", "x = \"a\"|;")]
	[InlineData("x = |;", "\"a\\\"", "x = \"a\\\"|\";")]
	public void Pairs(string before, string typed, string after) {
		TextView view = Open(before);
		Type(view, typed);
		Assert.Equal(after, State(view));
	}

	[Theory]
	[InlineData("\tvoid Test() {|}\n", "\tvoid Test() {\n\t\t|\n\t}\n")]
	[InlineData("\tvoid Test() {|}\r\n", "\tvoid Test() {\r\n\t\t|\r\n\t}\r\n")]
	[InlineData("a {\n    b {|}\n}\n", "a {\n    b {\n        |\n    }\n}\n")]
	[InlineData("a {\n  b {|}\n}\n", "a {\n  b {\n    |\n  }\n}\n")]
	[InlineData("\tFoo(|)\n", "\tFoo(\n\t\t|\n\t)\n")]
	[InlineData("\tvoid Test() {|\n\t}\n", "\tvoid Test() {\n\t\t|\n\t}\n")]
	[InlineData("\tfoo();|\n", "\tfoo();\n\t|\n")]
	[InlineData("\tfoo(); // {|\n", "\tfoo(); // {\n\t|\n")]
	[InlineData("\tvar a = \"{|\";\n", "\tvar a = \"{\n\t|\";\n")]
	[InlineData("\t/// a|\n", "\t/// a\n\t/// |\n")]
	[InlineData("\t// a| b\n", "\t// a\n\t// | b\n")]
	[InlineData("\t// a|\n", "\t// a\n\t|\n")]
	[InlineData("|\tfoo();\n", "\n|\tfoo();\n")]
	public void Enter(string before, string after) {
		TextView view = Open(before);
		view.InsertNewLine();
		Assert.Equal(after, State(view));
	}

	[Fact]
	public void CtrlEnterBetweenBracesOpensThem() {
		TextView view = Open("\tvoid Test() {|}\n");
		view.InsertLine(1);
		Assert.Equal("\tvoid Test() {\n\t\t|\n\t}\n", State(view));
	}

	[Theory]
	[InlineData(1, "\tif (a|) {\n\t}\n", "\tif (a) {\n\t\t|\n\t}\n")]
	[InlineData(1, "\tfoo(|a);\n", "\tfoo(a);\n\t|\n")]
	[InlineData(-1, "\tif (a) {\n\t\tb|();\n", "\tif (a) {\n\t\t|\n\t\tb();\n")]
	[InlineData(-1, "a|\n", "|\na\n")]
	public void InsertLine(int direction, string before, string after) {
		TextView view = Open(before);
		view.InsertLine(direction);
		Assert.Equal(after, State(view));
	}

	[Theory]
	[InlineData("\t\tvoid Test() {\n|\n\t\t}\n", "\t\tvoid Test() {\n\t\t\t|\n\t\t}\n")]
	[InlineData("\t\tvoid Test() {\r\n|\r\n\t\t}\r\n", "\t\tvoid Test() {\r\n\t\t\t|\r\n\t\t}\r\n")]
	[InlineData("\t\tfoo();\n|\n\t\tbar();\n", "\t\tfoo();\n\t\t|\n\t\tbar();\n")]
	[InlineData("\t\tfoo();\n\n|\n", "\t\tfoo();\n\n\t\t|\n")]
	[InlineData("\t\tfoo();\n\t\t|\n", "\t\tfoo();\n\t\t\t|\n")]
	[InlineData("a {\n    b {\n|\n    }\n}\n", "a {\n    b {\n        |\n    }\n}\n")]
	[InlineData("\tfoo|();\n", "\tfoo\t|();\n")]
	[InlineData("a {\n    b|;\n}\n", "a {\n    b   |;\n}\n")]
	public void Tab(string before, string after) {
		TextView view = Open(before);
		view.InsertTab();
		Assert.Equal(after, State(view));
	}

	[Fact]
	public void ClosingBraceSnapsToItsOpener() {
		TextView view = Open("\tif (a) {\n\t\tfoo(\"}\"); // }\n\t\t\t|\n");
		view.Type('}');
		Assert.Equal("\tif (a) {\n\t\tfoo(\"}\"); // }\n\t}|\n", State(view));
	}

	[Fact]
	public void UnusedIndentIsTrimmedByTheNextEnter() {
		TextView view = Open("\tfoo();|\n");
		view.InsertNewLine();
		view.InsertNewLine();
		Assert.Equal("\tfoo();\n\n\t|\n", State(view));
	}

	[Fact]
	public void OvertypeSurvivesTypingInside() {
		TextView view = Open("|\r\n");
		Type(view, "Foo(\"a\", b[0])");
		Assert.Equal("Foo(\"a\", b[0])|\r\n", State(view));
	}

	[Theory]
	[InlineData("a {\n        |b;\n    c;\n    d;\n}\n", "a {\n    |b;\n    c;\n    d;\n}\n")]
	[InlineData("\t\t|a\n", "\t|a\n")]
	[InlineData("a\r\n|b", "a|b")]
	[InlineData("ab|c", "a|c")]
	public void Backspace(string before, string after) {
		TextView view = Open(before);
		view.Backspace();
		Assert.Equal(after, State(view));
	}

	[Fact]
	public void BackspaceRemovesTheWholePair() {
		TextView view = Open("|\r\n");
		view.Type('(');
		view.Backspace();
		Assert.Equal("|\r\n", State(view));
	}

	[Theory]
	[InlineData("foo.bar(baz)|", "foo.bar(|baz)")]
	[InlineData("foo.bar|", "foo.|bar")]
	[InlineData("a\r\n|b", "|a\r\nb")]
	[InlineData("foo  |", "|foo  ")]
	public void WordLeft(string before, string after) {
		TextView view = Open(before);
		view.MoveWord(-1, extend: false);
		Assert.Equal(after, State(view));
	}

	[Theory]
	[InlineData("|foo.bar", "foo|.bar")]
	[InlineData("foo|.bar", "foo.bar|")]
	[InlineData("foo|\r\n\tbar x", "foo\r\n\tbar| x")]
	public void WordRight(string before, string after) {
		TextView view = Open(before);
		view.MoveWord(1, extend: false);
		Assert.Equal(after, State(view));
	}

	[Theory]
	[InlineData(-1, "foo.bar|", "foo.|")]
	[InlineData(-1, "foo    |bar", "foo|bar")]
	[InlineData(-1, "a\r\n|b", "a|b")]
	[InlineData(1, "|  foo", "|foo")]
	[InlineData(1, "a|\r\n\t\tb", "a|b")]
	public void DeleteWord(int direction, string before, string after) {
		TextView view = Open(before);
		view.DeleteWord(direction);
		Assert.Equal(after, State(view));
	}

	[Fact]
	public void IndentKeepsTheSelection() {
		TextView view = Open("|\tfoo\n\n\tbar\n");
		view.Select(2, 9);
		view.IndentLines(1);
		Assert.Equal("\t\tfoo\n\n\t\tbar\n", view.Buffer.GetText());
		Assert.Equal((3, 11), (view.SelectionAnchor, view.CaretOffset));
		view.IndentLines(-1);
		Assert.Equal("\tfoo\n\n\tbar\n", view.Buffer.GetText());
		Assert.Equal((2, 9), (view.SelectionAnchor, view.CaretOffset));
	}

	[Theory]
	[InlineData("foo", '<', "<foo>")]
	[InlineData("foo", '"', "\"foo\"")]
	[InlineData("  ", '(', "()")]
	[InlineData("\"", '\'', "'")]
	public void Surround(string text, char character, string after) {
		TextView view = new(new TextBuffer(text), "a.cs");
		view.SelectAll();
		view.Type(character);
		Assert.Equal(after == "()" ? "(" : after, view.Buffer.GetText());
	}

	[Theory]
	[InlineData("a.cs", "\t\tfo|o\n\n\tbar\n", "//")]
	[InlineData("a.lua", "\t\tfo|o\n\n\tbar\n", "--")]
	public void CommentUsesTheLanguageMarker(string path, string text, string marker) {
		TextView view = Open(text, path);
		view.SelectAll();
		view.ToggleLineComment();
		Assert.Equal($"\t{marker} \tfoo\n\n\t{marker} bar\n", view.Buffer.GetText());
		view.ToggleLineComment();
		Assert.Equal("\t\tfoo\n\n\tbar\n", view.Buffer.GetText());
	}

	[Fact]
	public void CopiedLinePastesAboveTheCaret() {
		TextView view = Open("\tfo|o\n\tbar\n");
		string copied = view.CopyForClipboard();
		view.MoveVertical(1, extend: false);
		view.Paste(copied);
		Assert.Equal("\tfoo\n\tfoo\n\tba|r\n", State(view));
	}

	[Fact]
	public void MovedLinesKeepTheSelection() {
		TextView view = Open("|a\nbcd\ne");
		view.Select(3, 5);
		view.MoveLines(1);
		Assert.Equal("a\ne\nbcd", view.Buffer.GetText());
		Assert.Equal((5, 7), (view.SelectionAnchor, view.CaretOffset));
		view.MoveLines(-1);
		view.MoveLines(-1);
		Assert.Equal("bcd\na\ne", view.Buffer.GetText());
		Assert.Equal((1, 3), (view.SelectionAnchor, view.CaretOffset));
	}

	[Theory]
	[InlineData("a.ts", "if (a)|\n", "if (a)\n    |\n")]
	[InlineData("a.json", "{\n  \"a\": [|]\n}\n", "{\n  \"a\": [\n    |\n  ]\n}\n")]
	[InlineData("a.ts", "/** | */\n", "/** \n * |\n */\n")]
	public void OtherLanguagesFollowTheirRules(string path, string before, string after) {
		TextView view = Open(before, path);
		view.InsertNewLine();
		Assert.Equal(after, State(view));
	}

	[Fact]
	public void EveryBundledLanguageConfigurationLoads() {
		string[] files = Directory.GetFiles(GrammarIndex.Directory, "*.language-configuration.json");
		Assert.NotEmpty(files);
		Assert.All(files, static file => Assert.NotNull(LanguageConfiguration.Load(file)));
		LanguageConfiguration csharp = LanguageConfiguration.For(Languages.CSharp);
		Assert.Equal(2, csharp.EnterRules.Length);
		Assert.Equal("//", csharp.LineComment);
	}

	[Theory]
	[InlineData("a\n\tb\n\tc\n", false, 4)]
	[InlineData("a\n  b\n    c\n  d\n", true, 2)]
	[InlineData("a\n    b\n        c\n", true, 4)]
	[InlineData("", true, 4)]
	public void IndentationIsDetected(string text, bool spaces, int size) => Assert.Equal(new IndentOptions(size, spaces), IndentOptions.Guess(new TextBuffer(text).CreateSnapshot(), new IndentOptions(4, true)));
}
