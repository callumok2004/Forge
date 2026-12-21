using System.Text.Json.Nodes;
using Forge.Extensions.Dotnet.Debugger;

namespace Forge.Tests;

public class HotReloadTests
{
	[Theory]
	[InlineData("""{ "program": "C:/app/bin/app.dll" }""", @"C:\app\bin\app.dll")]
	[InlineData("""{ "program": "bin/app.exe", "cwd": "C:/app" }""", @"C:\app\bin\app.exe")]
	[InlineData("""{ "program": "dotnet", "args": ["--roll-forward", "Major", "bin/app.dll", "other.dll"], "cwd": "C:/app" }""", @"C:\app\bin\app.dll")]
	[InlineData("""{ "program": "dotnet", "args": ["run"], "cwd": "C:/app" }""", null)]
	[InlineData("""{ "program": "bin/app.dll" }""", null)]
	[InlineData("{}", null)]
	public void FindsTheProgram(string launch, string? expected) => Assert.Equal(expected, HotReloadFeature.ProgramOf((JsonObject)JsonNode.Parse(launch)!));

	[Theory]
	[InlineData("6.0.0", false, false)]
	[InlineData("8.0.0", true, false)]
	[InlineData("11.0.0-preview.1", true, true)]
	public void CapabilitiesFollowTheRuntime(string version, bool generics, bool rva) {
		string folder = Directory.CreateTempSubdirectory("forge-hot-reload").FullName;

		try {
			File.WriteAllText(Path.Combine(folder, "app.runtimeconfig.json"), $$"""{ "runtimeOptions": { "framework": { "name": "Microsoft.NETCore.App", "version": "{{version}}" } } }""");

			string[] capabilities = [.. HotReloadCapabilities.For(Path.Combine(folder, "app.dll"))];

			Assert.Contains("Baseline", capabilities);
			Assert.Equal(generics, capabilities.Contains("GenericUpdateMethod"));
			Assert.Equal(rva, capabilities.Contains("AddFieldRva"));
		}
		finally {
			Directory.Delete(folder, recursive: true);
		}
	}
}
