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
		Assert.Equal(["push rbx", "line 10", "lea ebx, [rdx+2*rdx]", "je L03", "line 11", "call [Demo.Foo:Other():this]", "L03", "ret"], rows.Skip(2).Select(static row => row.Kind == AsmRowKind.Instruction ? $"{row.Text} {row.Detail}".Trim() : row.Text));
		Assert.Equal([0, 1, 4, 6, 12], rows.Where(static row => row.Kind == AsmRowKind.Instruction).Select(static row => row.Offset));
	}

	private static List<AsmRow> Explain(params string[] lines) {
		AsmMethod method = new() { Token = 1, Type = "T", Name = "M", Parameters = "" };
		method.Listing = string.Join('\n', lines.Select(static line => line.StartsWith('L') ? $"G_M000_IG{line[1..]}:                ;; offset=0x0000" : "       90                   " + line));
		return AsmListing.Build(method, static _ => "", inlining: false);
	}

	private static string[] Verdicts(List<AsmRow> rows) => [.. rows.Where(static row => row.Kind == AsmRowKind.Verdict).Select(static row => row.Text)];

	[Fact]
	public void BoundsCheckInALoopIsFlagged() {
		List<AsmRow> rows = Explain("xor      r8d, r8d", "L02", "cmp      r8d, dword ptr [rcx+0x08]", "jae      SHORT G_M000_IG03", "inc      r8d", "cmp      r8d, edx", "jl       SHORT G_M000_IG02", "ret", "L03", "call     CORINFO_HELP_RNGCHKFAIL", "int3");

		Assert.Equal(["1 bounds check in a loop"], Verdicts(rows));
		Assert.Equal("bounds check: throws if r8d >= the length", rows.Single(static row => row.Kind == AsmRowKind.Instruction && row.Cost == AsmCost.BoundsCheck).Hint);
		Assert.Contains(rows, static row => row.Hint == "loop again if r8d < edx");
	}

	[Fact]
	public void JumpingBackFromRareCodeIsNotALoop() {
		List<AsmRow> rows = Explain("test     rax, rax", "je       SHORT G_M000_IG03", "L02", "call     CORINFO_HELP_NEWSFAST", "ret", "L03", "xor      eax, eax", "jmp      SHORT G_M000_IG02");

		Assert.Equal(["1 allocation"], Verdicts(rows));
		Assert.Contains(rows, static row => row.Hint == "go to L02");
	}

	[Fact]
	public void ThrowingAnExceptionIsNotCounted() => Assert.Equal(["Nothing costly"], Verdicts(Explain("test     ecx, ecx", "jl       SHORT G_M000_IG02", "ret", "L02", "call     CORINFO_HELP_NEWSFAST", "mov      rcx, rax", "call     CORINFO_HELP_THROW", "int3")));

	[Theory]
	[InlineData("call     [r11]IShape:Area():double:this", "interface call to IShape.Area", AsmCost.InterfaceCall)]
	[InlineData("call     [rax+0x20]Base:Go(int):int:this", "virtual call to Base.Go", AsmCost.VirtualCall)]
	[InlineData("call     [rax+0x18]System.Func`2[int,int]:Invoke(int):int:this", "call the Func delegate", AsmCost.DelegateCall)]
	[InlineData("call     [System.String:Concat(System.String,System.String):System.String]", "make a new string with Concat", AsmCost.String)]
	[InlineData("idiv     edx:eax, r8d", "divide by r8d", AsmCost.Division)]
	[InlineData("mov      eax, dword ptr [rcx+0x10]", "eax = memory[rcx + 16]", AsmCost.None)]
	[InlineData("cmp      dword ptr [rcx], ecx", "make sure rcx isn't null", AsmCost.None)]
	public void ExplainsInstructions(string line, string hint, AsmCost cost) {
		AsmRow row = Explain(line).Single(static row => row.Kind == AsmRowKind.Instruction);

		Assert.Equal((hint, cost), (row.Hint, row.Cost));
	}

	[Fact]
	public void InliningExpandsWithSuccessesFirst() {
		AsmMethod method = Method();
		method.Inlines.AddRange([new("A.Big", "too many il bytes"), new("A.Small", null)]);
		Assert.Equal("1 inlined, 1 not inlined", AsmListing.Build(method, static _ => "", inlining: false).Single(static row => row.Kind == AsmRowKind.Inlining).Text);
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
