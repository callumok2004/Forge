using Forge.Common.Commands;
using Forge.Workspace;

namespace Forge.Tests;

public class StackTraceTests
{
	private static readonly string[] Files = [@"src\Game\Player.cs", @"src\Other\Player.cs", @"src\Game\Weapon.cs", @"addons\test\lua\autorun\init.lua", @"web\main.ts"];

	private static List<HostLocation> Resolve(string text) => StackTraces.Resolve(StackTraces.Parse(text), @"C:\repo", Files, static path => path == @"C:\repo\real.cs", static path => path.EndsWith("Weapon.cs", StringComparison.Ordinal) ? ["class Weapon {", "\tvoid Go() { Fire(1); }", "\tFire(2);", "\tpublic async Task<int> Fire(int shots) {"] : []);

	[Theory]
	[InlineData(@"   at App.Player.Run(String a) in D:\build\agent\src\Game\Player.cs:line 42", @"C:\repo\src\Game\Player.cs", 42, 1)]
	[InlineData(@"   at App.Player.Run() in /home/me/my repo/src/Other/Player.cs:line 7", @"C:\repo\src\Other\Player.cs", 7, 1)]
	[InlineData(@"C:\repo\real.cs(12,5): error CS1002", @"C:\repo\real.cs", 12, 5)]
	[InlineData("[ERROR] addons/test/lua/autorun/init.lua:12: attempt to index a nil value", @"C:\repo\addons\test\lua\autorun\init.lua", 12, 1)]
	[InlineData("  1. unknown - lua/autorun/init.lua:3", @"C:\repo\addons\test\lua\autorun\init.lua", 3, 1)]
	[InlineData("    at go (file:///X:/proj/web/main.ts:10:7)", @"C:\repo\web\main.ts", 10, 7)]
	[InlineData("   at App.Weapon.Fire(Int32 shots)", @"C:\repo\src\Game\Weapon.cs", 4, 1)]
	[InlineData("   at App.Weapon.<Fire>d__3.MoveNext()", @"C:\repo\src\Game\Weapon.cs", 4, 1)]
	[InlineData("   at System.String.Concat(String a)", "", 0, 0)]
	[InlineData("System.Exception: went wrong", "", 0, 0)]
	public void ResolvesFrames(string text, string path, int line, int column) {
		HostLocation location = Assert.Single(Resolve(text));
		Assert.Equal((path, line, column), (location.Path, location.Line, location.Column));
	}

	[Fact]
	public void SplitsTracesFlattenedOntoOneLine() => Assert.Equal(2, Resolve(@"at App.Player.A() in Z:\Game\Player.cs:line 1 at App.Player.B() in Z:\Game\Player.cs:line 2").Count(static location => location.Path.Length > 0));
}
