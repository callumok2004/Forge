using System.Text.Json;
using System.Text.RegularExpressions;

using Forge.Syntax.TextMate;

namespace Forge.Tests;

public class GrammarFidelityTests
{
	private static string Scopes(string grammar, string text, string needle) {
		GrammarTokenizer tokenizer = new(Grammars.ForId(grammar)!);
		GrammarState state = GrammarState.Root;
		List<ScopedToken> tokens = [];

		foreach (string line in text.Split('\n')) {
			tokens.Clear();
			state = tokenizer.Tokenize(line + "\n", state, tokens);

			int at = line.IndexOf(needle, StringComparison.Ordinal);

			if (at >= 0) return string.Join(' ', tokens.First(token => at < token.Start + token.Length).Scopes);
		}

		return "missing";
	}

	[Theory]
	[InlineData("markdown", "Some **bold** text", "**", "meta.paragraph.markdown markup.bold.markdown punctuation.definition.bold.markdown")]
	[InlineData("markdown", "- item\n> quote", ">", "markup.quote.markdown punctuation.definition.quote.begin.markdown")]
	[InlineData("css", "a { padding: 3px }", "px", "meta.property-list.css meta.property-value.css constant.numeric.css keyword.other.unit.px.css")]
	[InlineData("go", "import (\n\t\"fmt\"", "\"", "string.quoted.double.go punctuation.definition.string.begin.go")]
	[InlineData("html", "<body class=\"x\">", ">", "meta.tag.structure.body.start.html punctuation.definition.tag.end.html")]
	[InlineData("objective-cpp", "// note", "//", "comment.line.double-slash.objcpp punctuation.definition.comment.objcpp")]
	[InlineData("php", "<?php\nclass A {\n/** @var int */", "/**", "meta.embedded.block.php source.php meta.class.php meta.class.body.php comment.block.documentation.phpdoc.php punctuation.definition.comment.php")]
	public void ScopesMatchVsCode(string grammar, string text, string needle, string expected) => Assert.Equal(expected, Scopes(grammar, text, needle));

	[Theory]
	[InlineData("(?x) a b # note\n c", "abc")]
	[InlineData("a(?# note)b", "ab")]
	[InlineData(@"\_\-", "_-")]
	[InlineData("a{3,0}", "(?>a{0,3})")]
	[InlineData("(?<n>a)\\k<n>", @"(a)(?:\1)")]
	[InlineData("a(?i)b|c", "a(?i:b|c)")]
	[InlineData("(?m:.)", "(?s:.)")]
	public void TranslatesOnigurumaSyntax(string pattern, string expected) => Assert.Equal(expected, OnigTranslate.Translate(pattern));

	[Fact]
	public void EveryShippedPatternCompiles() {
		List<string> failed = [];

		foreach (string path in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Grammars"), "*.tmLanguage.json")) {
			using JsonDocument grammar = JsonDocument.Parse(File.ReadAllText(path));
			Check(grammar.RootElement, Path.GetFileName(path), failed);
		}

		Assert.Empty(failed);
	}

	private static void Check(JsonElement element, string file, List<string> failed) {
		if (element.ValueKind == JsonValueKind.Array) {
			foreach (JsonElement item in element.EnumerateArray()) Check(item, file, failed);
		}
		else if (element.ValueKind == JsonValueKind.Object) {
			foreach (JsonProperty property in element.EnumerateObject()) {
				if (property.Value.ValueKind != JsonValueKind.String || property.Name is not ("match" or "begin" or "end" or "while")) {
					Check(property.Value, file, failed);
					continue;
				}

				string pattern = property.Value.GetString()!;

				if (property.Name is "end" or "while" && GrammarRule.HasBackReference(pattern)) continue;

				try {
					_ = new Regex(OnigTranslate.Translate(pattern), RegexOptions.Multiline);
				}
				catch (ArgumentException exception) {
					failed.Add($"{file}: {exception.Message}");
				}
			}
		}
	}
}
