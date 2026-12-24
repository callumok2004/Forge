using Forge.Editor;
using Forge.Syntax;
using Forge.Text;

namespace Forge.Tests;

public class IncrementalHighlightTests
{
	private static readonly string[] Pieces = ["a", " ", "\n", "/*", "*/", "\"", "\"\"\"", "//", "class", "\nclass Foo\n", "\nBar\n{\n", "}", "$\"{x}\"", "int x = 1;\n", "\n\n\n", "/* a\nb */", "#if X\n", "\r\n"];

	private const string Source = "namespace Demo;\n\n/* block\n   comment */\npublic class Alpha : Beta\n{\n\tpublic int Method(int value) {\n\t\tif (value > 1) return value + 1; // note\n\t\tstring s = \"text\";\n\t\treturn 0;\n\t}\n}\n";

	private static void AssertFresh(TextView view, string context) {
		Highlighter fresh = new(view.Highlighter.Language);

		for (int line = 0; line < view.Snapshot.LineCount; line++) Assert.True(fresh.ColorLine(view.Snapshot, line)!.SequenceEqual(view.Highlighter.ColorLine(view.Snapshot, line)!), $"{context} line {line}: {view.Snapshot.GetText(view.Snapshot.GetLineSpan(line))}");
	}

	[Theory]
	[InlineData("a.cs", 1)]
	[InlineData("a.cs", 2)]
	[InlineData("a.cs", 3)]
	[InlineData("a.ts", 4)]
	[InlineData("a.lua", 5)]
	public void EditsMatchAFreshTokenize(string path, int seed) {
		Random random = new(seed);
		TextBuffer buffer = new(string.Concat(Enumerable.Repeat(Source, 4)));
		TextView view = new(buffer, path);
		view.Highlighter.SetLanguage(Languages.ForPath(path));

		for (int step = 0; step < 250; step++) {
			int edits = random.Next(1, 4);

			for (int i = 0; i < edits; i++) {
				int offset = random.Next(buffer.Length + 1);
				int kind = random.Next(8);

				if (kind == 0) buffer.Undo();
				else if (kind == 1) buffer.Redo();
				else if (kind < 5) buffer.Insert(offset, Pieces[random.Next(Pieces.Length)]);
				else buffer.Delete(offset, Math.Min(random.Next(1, 30), buffer.Length - offset));

				if (random.Next(3) == 0) view.Highlighter.ColorLine(view.Snapshot, random.Next(view.Snapshot.LineCount));
			}

			if (random.Next(3) == 0) AssertFresh(view, $"seed {seed} step {step}");
		}

		AssertFresh(view, "end");
	}

	[Fact]
	public void TypingOnlyChangesItsLine() {
		TextBuffer buffer = new(string.Concat(Enumerable.Repeat(Source, 50)));
		TextView view = new(buffer, "a.cs");
		view.Highlighter.SetLanguage(Languages.ForPath("a.cs"));
		int last = view.Snapshot.LineCount - 1;
		view.Highlighter.TakeChanged(view.Snapshot, last, out _, out _);

		buffer.Insert(view.Snapshot.GetLineSpan(30).Start, "x");
		Assert.True(view.Highlighter.TakeChanged(view.Snapshot, last, out int from, out int to));
		Assert.InRange(from, 28, 30);
		Assert.InRange(to, 30, 31);
		Assert.False(view.Highlighter.TakeChanged(view.Snapshot, last, out _, out _));

		buffer.Insert(view.Snapshot.GetLineSpan(30).Start, "/*");
		Assert.True(view.Highlighter.TakeChanged(view.Snapshot, last, out _, out to));
		Assert.True(to > 31);
	}

	[Theory]
	[InlineData("x")]
	[InlineData("x\n\t\tint y;")]
	public void EveryLineOfALongFileStaysColoredWhileTyping(string typed) {
		string text = "class C\n{\n" + string.Concat(Enumerable.Range(0, 3000).Select(i => $"\tvoid M{i}(int a) => N(\"text {i}\");\n")) + "}\n";
		Highlighter highlighter = new(Languages.ForPath("a.cs"));
		TextBuffer buffer = new(text);
		TextSnapshot snapshot = buffer.CreateSnapshot();

		for (int line = 0; line < snapshot.LineCount; line++) highlighter.ColorLine(snapshot, line);

		Assert.Equal(0, Recolored(highlighter, snapshot));

		int edited = 500;
		int before = snapshot.LineCount;
		buffer.Insert(snapshot.GetLineSpan(edited).Start, typed + "\n");
		snapshot = buffer.CreateSnapshot();
		int inserted = snapshot.LineCount - before;
		highlighter.Edit(edited, 0, inserted);

		Assert.InRange(Recolored(highlighter, snapshot), 1, inserted + 2);
		Assert.Equal(0, Recolored(highlighter, snapshot));

		Highlighter fresh = new(Languages.ForPath("a.cs"));

		for (int line = 0; line < snapshot.LineCount; line++) Assert.True(fresh.ColorLine(snapshot, line)!.SequenceEqual(highlighter.ColorLine(snapshot, line)!), $"line {line}");
	}

	private static int Recolored(Highlighter highlighter, TextSnapshot snapshot) {
		int count = 0;

		for (int line = 0; line < snapshot.LineCount; line++) {
			long before = GC.GetAllocatedBytesForCurrentThread();
			highlighter.ColorLine(snapshot, line);

			if (GC.GetAllocatedBytesForCurrentThread() != before) count++;
		}

		return count;
	}
}
