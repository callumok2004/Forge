using System.Diagnostics;
using System.Text.Json.Nodes;

using Forge.Common.Debug;
using Forge.Common.Editor;
using Forge.Shell;
using Forge.Text;

namespace Forge.Tests;

public sealed class CaughtExceptionTests : IDisposable
{
	private const string Program = """
		using System.Threading.Tasks;
		for (int i = 0; i < 40; i++)
		{
		    try { int.Parse("x"); }
		    catch { }
		}
		for (int i = 0; i < 30; i++)
		{
		    try
		    {
		        await Fail(i);
		    }
		    catch { }
		}
		int.TryParse("x", out _);
		try { throw new System.InvalidOperationException(); } catch { }
		static async Task Fail(int i)
		{
		    await Task.Yield();
		    if (i % 2 == 0) throw new System.TimeoutException();
		    throw new System.ArgumentException();
		}
		""";

	private static readonly string Adapter = Path.Combine(AppContext.BaseDirectory, "Debugger", "dncdbg", "dncdbg.exe");

	private readonly string _root = Path.Combine(Path.GetTempPath(), "forge-caught", Guid.NewGuid().ToString("N"));

	[Fact]
	public async Task DebuggerCountsCaughtExceptionsWhereTheyCameFrom() {
		Directory.CreateDirectory(_root);
		File.WriteAllText(Path.Combine(_root, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
		File.WriteAllText(Path.Combine(_root, "Program.cs"), Program);

		using Process build = Process.Start(new ProcessStartInfo("dotnet", $"build \"{_root}\" -nologo -v:q") { RedirectStandardOutput = true })!;
		string output = await build.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
		await build.WaitForExitAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);
		Assert.True(build.ExitCode == 0, output);

		await using DapClient client = new(Adapter);
		await client.RequestAsync("initialize", new JsonObject { ["adapterID"] = "coreclr", ["linesStartAt1"] = true, ["columnsStartAt1"] = true });
		await client.SendAsync("launch", new JsonObject { ["program"] = "dotnet", ["args"] = new JsonArray(Path.Combine(_root, "bin", "Debug", "net11.0", "App.dll")), ["cwd"] = _root, ["justMyCode"] = true });
		await client.EventAsync("initialized");
		await client.RequestAsync("configurationDone", []);

		SortedDictionary<int, (int Count, string? Type)> lines = [];

		while (await client.EventAsync("caughtExceptions", "stopped", "exited") is { } message && message["event"]!.GetValue<string>() == "caughtExceptions") {
			foreach (JsonNode? line in message["body"]!["lines"]!.AsArray()) {
				Assert.Equal("Program.cs", Path.GetFileName(line!["source"]!["path"]!.GetValue<string>()));
				lines[line["line"]!.GetValue<int>()] = (line["count"]!.GetValue<int>(), line["type"]?.GetValue<string>());
			}
		}

		Assert.Equal([(4, (40, "System.FormatException")), (16, (1, "System.InvalidOperationException")), (20, (15, "System.TimeoutException")), (21, (15, "System.ArgumentException"))], lines.Select(static pair => (pair.Key, pair.Value)));
	}

	private static (CaughtExceptionHints Hints, Func<IReadOnlyDictionary<int, LineHint>> Shown) Create() {
		IReadOnlyDictionary<string, IReadOnlyDictionary<int, LineHint>>? shown = null;
		CaughtExceptionHints hints = new(byPath => shown = byPath);
		return (hints, () => shown?["C:/a.cs"] ?? new Dictionary<int, LineHint>());
	}

	[Fact]
	public void HintsAppearOnceALineKeepsThrowing() {
		(CaughtExceptionHints hints, Func<IReadOnlyDictionary<int, LineHint>> shown) = Create();
		hints.Start("one");
		hints.Update("one", [new CaughtExceptions("C:/a.cs", 3, 4, "System.FormatException")]);
		Assert.Empty(shown());
		hints.Update("one", [new CaughtExceptions("c:/A.cs", 3, 1340, "System.FormatException")]);
		Assert.Equal("threw FormatException 1,340 times, caught", shown()[2].Text);
		hints.End("one");
		Assert.Single(shown());
		hints.Start("two");
		Assert.Empty(shown());
	}

	[Fact]
	public void HintsFollowTheirLineAndGoWhenItIsEdited() {
		(CaughtExceptionHints hints, Func<IReadOnlyDictionary<int, LineHint>> shown) = Create();
		TextBuffer buffer = new("one\ntwo\nthree");
		TextSnapshot before = buffer.CreateSnapshot();
		buffer.Changed += (sender, change) => {
			TextSnapshot after = sender.CreateSnapshot();
			hints.Edited("C:/a.cs", before, after, change);
			before = after;
		};
		hints.Start("one");
		hints.Update("one", [new CaughtExceptions("C:/a.cs", 2, 8, null)]);
		buffer.Replace(0, 0, "zero\n");
		Assert.Equal("threw 8 times, caught", shown()[2].Text);
		hints.Update("one", [new CaughtExceptions("C:/a.cs", 2, 9, null)]);
		Assert.Equal("threw 9 times, caught", shown()[2].Text);
		buffer.Replace(9, 1, "T");
		Assert.Empty(shown());
	}

	[Fact]
	public void HintsOnTheSameLineAreJoinedWithTheWarningFirst() {
		Dictionary<int, LineHint> hints = new() { [1] = new LineHint("allocates 24 B", false) };
		LineHint.Add(hints, 1, new LineHint("threw 8 times, caught", true));
		Assert.Equal(new LineHint("threw 8 times, caught, allocates 24 B", true), hints[1]);
	}

	public void Dispose() {
		try {
			if (Directory.Exists(_root)) Directory.Delete(_root, true);
		}
		catch (IOException) {
		}
		catch (UnauthorizedAccessException) {
		}
	}
}
