using Forge.Extensions.Dotnet;
using Forge.Extensions.Dotnet.Asm;

namespace Forge.Tests;

public class JitAsmTests
{
	private const string Listing = """
		; Assembly listing for method Demo.Foo:Add(int):int:this (FullOpts)
		; FullOpts code

		G_M000_IG01:                ;; offset=0x0000
		       53                   push     rbx

		G_M000_IG02:                ;; offset=0x0001
		       8D1C52               lea      ebx, [rdx+2*rdx]
		       740E                 je       SHORT G_M000_IG03
		       FF15112233FF         call     [Demo.Foo:Other():this]

		G_M000_IG03:                ;; offset=0x000C
		       C3                   ret

		; Total bytes of code 13

		; Assembly listing for method Demo.Foo:Small(int):int (FullOpts)
		G_M000_IG01:                ;; offset=0x0000
		       C3                   ret
		; Total bytes of code 1
		""";

	private static AsmMethod Method() {
		AsmMethod method = Assert.Single(JitDisassembler.ReadMethods(["M\t100663300\tDemo.Foo\tAdd\tInt32\t", "P\t0\t10", "P\t4\t11"]));
		method.Listing = AsmListing.Split(Listing)[0].Body;
		method.Map.AddRange([(-2, 0), (0, 1), (-1, 1), (4, 6), (-3, 12)]);
		return method;
	}

	[Fact]
	public void SplitsListings() => Assert.Equal([("Demo.Foo:Add(int):int:this (FullOpts)", 13), ("Demo.Foo:Small(int):int (FullOpts)", 1)], AsmListing.Split(Listing).Select(static listing => (listing.Name, listing.Size)));

	[Fact]
	public void InterleavesSourceWithInstructions() {
		List<AsmRow> rows = AsmListing.Build(Method(), static line => $"line {line}", inlining: false);
		Assert.Equal("Foo.Add(Int32)", rows[0].Text);
		Assert.Equal("13 bytes  ·  5 instructions  ·  1 call", rows[0].Detail);
		Assert.Equal(["push rbx", "line 10", "lea ebx, [rdx+2*rdx]", "je L03", "line 11", "call [Demo.Foo:Other():this]", "L03", "ret"], rows.Skip(1).Select(static row => row.Kind == AsmRowKind.Instruction ? $"{row.Text} {row.Detail}".Trim() : row.Text));
		Assert.Equal([0, 1, 4, 6, 12], rows.Where(static row => row.Kind == AsmRowKind.Instruction).Select(static row => row.Offset));
	}

	[Fact]
	public void InliningExpandsWithSuccessesFirst() {
		AsmMethod method = Method();
		method.Inlines.AddRange([new("A.Big", "too many il bytes"), new("A.Small", null)]);
		Assert.Equal("1 inlined, 1 not inlined", AsmListing.Build(method, static _ => "", inlining: false)[1].Text);
		Assert.Equal(["A.Small", "A.Big"], AsmListing.Build(method, static _ => "", inlining: true).Where(static row => row.Kind == AsmRowKind.Inline).Select(static row => row.Text));
	}

	[Theory]
	[InlineData("Demo.Foo+<Go>d__5", "MoveNext", "Foo.Go (state machine)")]
	[InlineData("Demo.Foo+<>c", "<Run>b__0_0", "Foo.Run (lambda)")]
	[InlineData("Demo.Foo", "<Run>g__Inner|3_0", "Foo.Run.Inner (local function)")]
	public void NamesGeneratedMethods(string type, string name, string shown) => Assert.Equal(shown, new AsmMethod { Token = 1, Type = type, Name = name, Parameters = "" }.DisplayName);

	[Fact]
	public void ReportsTheFirstBuildError() => Assert.Equal("A.cs(3,5): CS1002: ; expected", JitDisassembler.FirstError("ok\nC:\\x\\A.cs(3,5): error CS1002: ; expected [C:\\x\\a.csproj]\n"));

	[Theory]
	[InlineData("net11.0")]
	[InlineData("netstandard2.0")]
	public async Task DisassemblesARealProjectWithoutRunningIt(string framework) {
		string folder = Directory.CreateTempSubdirectory("forge-jit-test").FullName;

		try {
			string source = Path.Combine(folder, "Program.cs");
			string marker = Path.Combine(folder, "ran");
			File.WriteAllText(Path.Combine(folder, "app.csproj"), $"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>{framework}</TargetFramework><LangVersion>latest</LangVersion></PropertyGroup></Project>""");
			File.WriteAllText(source, $$"""
				System.IO.File.WriteAllText(@"{{marker}}", "");
				class Foo<T> {
					static int Small(int a) => a * 3;
					public int Add(int a) {
						int b = Small(a);
						return b + a;
					}
					public async System.Threading.Tasks.Task Go() {
						await System.Threading.Tasks.Task.Delay(1);
					}
				}
				""");

			JitDisassembler disassembler = new(new DotnetSettings());
			AsmResult result = await disassembler.RunAsync(Path.Combine(folder, "app.csproj"), source, 5, false, TestContext.Current.CancellationToken);
			Assert.Null(result.Error);
			AsmMethod method = Assert.Single(result.Methods);
			Assert.EndsWith(".Add(int)", method.DisplayName);
			Assert.NotNull(method.Listing);
			Assert.Contains(method.Inlines, static inline => inline.Name.EndsWith(".Small", StringComparison.Ordinal) && inline.Reason is null);
			Assert.Contains(AsmListing.Build(method, static line => $"{line}", inlining: false), static row => row.Kind == AsmRowKind.Source && row.Line is 5 or 6);
			Assert.False(File.Exists(marker));

			string lowered = string.Join('\n', (await disassembler.RunAsync(Path.Combine(folder, "app.csproj"), source, 10, true, TestContext.Current.CancellationToken)).Lowered!);
			Assert.Contains("AsyncTaskMethodBuilder.Create()", lowered);
			Assert.Contains("IAsyncStateMachine", lowered);
			Assert.DoesNotContain("await ", lowered);
			Assert.DoesNotContain("using ", lowered);

			AsmResult none = await disassembler.RunAsync(Path.Combine(folder, "app.csproj"), source, 400, false, TestContext.Current.CancellationToken);
			Assert.Equal("There is no method at the caret.", none.Error);
		}
		finally {
			Directory.Delete(folder, recursive: true);
		}
	}
}
