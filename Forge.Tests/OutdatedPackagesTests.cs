using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;

using Forge.Common.Commands;
using Forge.Common.Editor;
using Forge.Extensions.Dotnet;
using Forge.Extensions.Dotnet.NuGet;

namespace Forge.Tests;

public sealed class OutdatedPackagesTests : IDisposable
{
	private const string Feed = "https://feed.test/v3/index.json";

	private readonly string _root = Directory.CreateTempSubdirectory("forge-packages").FullName;
	private readonly FakeFeed _feed = new();

	private string Cache => Path.Combine(_root, "cache.txt");

	private string Config => Write("user.config", $"<configuration><packageSources><add key=\"test\" value=\"{Feed}\" /></packageSources></configuration>");

	public void Dispose() => Directory.Delete(_root, recursive: true);

	private sealed class FakeFeed : HttpMessageHandler
	{
		public ConcurrentDictionary<string, string> Answers { get; } = new() { [Feed] = """{"resources":[{"@id":"https://feed.test/old/","@type":"RegistrationsBaseUrl"},{"@id":"https://feed.test/reg/","@type":"RegistrationsBaseUrl/3.6.0"}]}""" };

		public ConcurrentQueue<string> Requests { get; } = [];

		public bool Offline { get; set; }

		public void Add(string id, params string[] versions) => Answers[$"https://feed.test/reg/{id}/index.json"] = $$"""{"items":[{"@id":"https://feed.test/page","items":[{{string.Join(',', versions.Select(Leaf))}}]}]}""";

		public static string Leaf(string version) => $$$"""{"catalogEntry":{"version":"{{{version.TrimEnd('!')}}}","listed":{{{(version.EndsWith('!') ? "false" : "true")}}}}}""";

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			string url = request.RequestUri!.ToString();
			Requests.Enqueue(url);

			if (Offline) throw new HttpRequestException("offline");

			return Task.FromResult(Answers.TryGetValue(url, out string? body) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) } : new HttpResponseMessage(HttpStatusCode.NotFound));
		}
	}

	public class Host : DispatchProxy
	{
		public ConcurrentDictionary<string, string> Open { get; } = new(StringComparer.OrdinalIgnoreCase);

		public List<WorkspaceEdit> Edits { get; } = [];

		protected override object? Invoke(MethodInfo? method, object?[]? arguments) {
			switch (method!.Name) {
				case "GetDocumentText": return Open.GetValueOrDefault((string)arguments![0]!);
				case "ApplyWorkspaceEditAsync":
					Edits.Add((WorkspaceEdit)arguments![0]!);
					return Task.FromResult(true);
				default: return null;
			}
		}
	}

	private string Write(string name, string text) {
		string path = Path.Combine(_root, name);
		File.WriteAllText(path, text);
		return path;
	}

	private (PackageFeatures Features, Host Host) Create() {
		ICommandHost host = DispatchProxy.Create<ICommandHost, Host>();

		return (new PackageFeatures(host, new DotnetSettings(), new PackageVersions(Cache, _feed), Config, static _ => Task.FromResult<IReadOnlyList<WorkspaceSymbol>>([])) { EditDelay = 1 }, (Host)(object)host);
	}

	private static async Task<IReadOnlyDictionary<int, LineHint>?> HintsAsync(PackageFeatures features, string path, int version, int count) {
		for (int i = 0; i < 200; i++) {
			if (features.LineHints(path, version) is { } hints && hints.Count == count) return hints;

			await Task.Delay(10, TestContext.Current.CancellationToken);
		}

		return features.LineHints(path, version);
	}

	[Theory]
	[InlineData("1.2.3", "1.2.10")]
	[InlineData("1.0.0-beta.2", "1.0.0-beta.10")]
	[InlineData("1.0.0-beta", "1.0.0-beta.1")]
	[InlineData("1.0.0-1", "1.0.0-alpha")]
	[InlineData("1.0.0-rc.1", "1.0")]
	[InlineData("1.0", "1.0.0.1")]
	public void OrdersVersionsLikeNuGet(string older, string newer) {
		Assert.True(NuGetVersion.TryParse(older, out NuGetVersion first));
		Assert.True(NuGetVersion.TryParse(newer, out NuGetVersion second));
		Assert.True(first.CompareTo(second) < 0);
		Assert.True(second.CompareTo(first) > 0);
	}

	[Theory]
	[InlineData("1.*")]
	[InlineData("[1.0,2.0)")]
	[InlineData("$(Missing)")]
	[InlineData("1.0.0-*")]
	[InlineData("")]
	public void LeavesRangesAlone(string version) => Assert.False(NuGetVersion.TryParse(version, out _));

	[Theory]
	[InlineData("1.0.0", false, "3.0.0")]
	[InlineData("1.0.0", true, "1.5.0")]
	[InlineData("3.0.0", false, null)]
	[InlineData("3.1.0-beta.1", false, "3.1.0-beta.2")]
	[InlineData("2.0.0-beta.1", false, "3.0.0")]
	public void OffersPrereleasesOnlyToPrereleases(string current, bool sameMajor, string? expected) {
		Assert.True(NuGetVersion.TryParse(current, out NuGetVersion version));
		Assert.Equal(expected, NuGetVersion.Newest(["1.0.0", "1.5.0", "3.0.0", "3.1.0-beta.2"], version, sameMajor));
	}

	[Fact]
	public void ReadsEveryWayToWriteAVersion() {
		const string text = """
			<Project>
				<PropertyGroup>
					<CVersion>3.0</CVersion>
				</PropertyGroup>
				<!-- <PackageReference Include="Hidden" Version="1.0" /> -->
				<ItemGroup>
					<PackageReference Include="A" Version="1.0" />
					<PackageReference Include="B">
						<PrivateAssets>all</PrivateAssets>
						<Version>2.0</Version>
					</PackageReference>
					<PackageVersion Update='C' Version='$(CVersion)' />
					<PackageReference Include="D" />
					<PackageReference Include="E" VersionOverride="5.0" Version="1.0" />
				</ItemGroup>
				<ItemGroup Condition="'$(TargetFramework)' == 'net8.0'">
					<PackageReference Include="F" Version="8.0.1" />
				</ItemGroup>
			</Project>
			""";

		List<PackageEntry> found = PackageScanner.Scan(text);

		Assert.Equal([("A", "1.0", 6), ("B", "2.0", 9), ("C", "3.0", 11), ("D", null, 12), ("E", "5.0", 13), ("F", "8.0.1", 16)], found.Select(static entry => (entry.Id, entry.Version, entry.Line)));
		Assert.Equal((7, 10), (found[1].FirstLine, found[1].LastLine));
		Assert.Equal(["F"], found.Where(static entry => entry.SameMajor).Select(static entry => entry.Id));
		Assert.All(found.Where(static entry => entry.Version is not null), entry => Assert.StartsWith(entry.Version!, text[entry.Start..]));
		Assert.Equal((3, 13), PackageScanner.PositionOf(text, found[2].Start));
	}

	[Fact]
	public void SurvivesHalfTypedFiles() {
		const string text = "<Project>\n<ItemGroup>\n<PackageReference Include=\"A\" Version=\"1.0\" />\n<PackageReference Include=\"B\" Version=\"\n<PackageReference Include=\"C\" Version=\"2.0\" />\n</ItemGroup>";

		Assert.Equal(["A", "C"], PackageScanner.Scan(text).Select(static entry => entry.Id));

		for (int i = 0; i < text.Length; i++) PackageScanner.Scan(text.AsSpan(0, i));
	}

	[Fact]
	public void KeepsMappedPackagesOffOtherFeeds() {
		string config = Write("user.config", """
			<configuration>
				<packageSources>
					<add key="public" value="https://public.test/index.json" />
					<add key="private" value="https://private.test/index.json" />
					<add key="disk" value="C:\packages" />
				</packageSources>
				<packageSourceMapping>
					<packageSource key="public"><package pattern="*" /></packageSource>
					<packageSource key="private"><package pattern="Secret.*" /></packageSource>
				</packageSourceMapping>
			</configuration>
			""");

		PackageFeeds feeds = PackageFeeds.Load(null, config);

		Assert.Equal(["https://private.test/index.json"], feeds.For("secret.Thing"));
		Assert.Equal(["https://public.test/index.json"], feeds.For("Other"));
	}

	[Fact]
	public void ACloserConfigCanClearTheOthers() {
		string directory = Directory.CreateDirectory(Path.Combine(_root, "inner")).FullName;
		File.WriteAllText(Path.Combine(directory, "nuget.config"), "<configuration><packageSources><clear /><add key=\"near\" value=\"https://near.test/index.json\" /></packageSources></configuration>");

		Assert.Equal(["https://near.test/index.json"], PackageFeeds.Load(directory, Config).For("A"));
		Assert.Equal([PackageFeeds.Default], PackageFeeds.Load(null, Path.Combine(_root, "missing.config")).For("A"));
	}

	[Fact]
	public async Task AsksOncePerPackageAndRemembersAcrossRestarts() {
		_feed.Add("a", "1.0.0", "2.0.0", "9.0.0!");
		PackageVersions versions = new(Cache, _feed);

		Assert.Contains(true, await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => versions.UpdateAsync(Feed, "A"))));
		Assert.False(await versions.UpdateAsync(Feed, "a"));
		Assert.False(await new PackageVersions(Path.Combine(_root, "none.txt"), _feed).UpdateAsync("http://feed.test/v3/index.json", "a"));
		Assert.Equal(["1.0.0", "2.0.0"], versions.Known(Feed, "A"));
		Assert.Equal([Feed, "https://feed.test/reg/a/index.json"], _feed.Requests);

		versions.Save();
		PackageVersions restarted = new(Cache, _feed);
		restarted.Load();

		Assert.False(await restarted.UpdateAsync(Feed, "a"));
		Assert.Equal(["1.0.0", "2.0.0"], restarted.Known(Feed, "a"));
		Assert.Equal(2, _feed.Requests.Count);
	}

	[Fact]
	public async Task DoesNotKeepAskingWhenOfflineOrMissing() {
		PackageVersions versions = new(Cache, _feed);

		await versions.UpdateAsync(Feed, "missing");
		await versions.UpdateAsync(Feed, "missing");
		Assert.Equal(2, _feed.Requests.Count);

		_feed.Offline = true;
		await versions.UpdateAsync(Feed, "a");
		await versions.UpdateAsync(Feed, "a");
		Assert.Equal(3, _feed.Requests.Count);
	}

	[Fact]
	public async Task ReadsOnlyTheNewestPages() {
		_feed.Answers["https://feed.test/reg/a/index.json"] = """{"items":[{"@id":"https://feed.test/1"},{"@id":"https://feed.test/2"},{"@id":"https://feed.test/3"}]}""";
		_feed.Answers["https://feed.test/2"] = $$"""{"items":[{{FakeFeed.Leaf("2.0.0")}}]}""";
		_feed.Answers["https://feed.test/3"] = $$"""{"items":[{{FakeFeed.Leaf("3.0.0-beta")}}]}""";
		PackageVersions versions = new(Cache, _feed);

		await versions.UpdateAsync(Feed, "a");

		Assert.Equal(["3.0.0-beta", "2.0.0"], versions.Known(Feed, "a"));
		Assert.DoesNotContain("https://feed.test/1", _feed.Requests);
	}

	[Fact]
	public async Task ShowsAndUpdatesOutdatedPackages() {
		_feed.Add("a", "1.0.0", "1.1.0", "2.0.0");
		_feed.Add("b", "1.0.0");
		_feed.Add("c", "1.0.0", "1.2.0");
		(PackageFeatures features, Host host) = Create();
		string path = Path.Combine(_root, "app.csproj");
		host.Open[path] = "<Project>\n<PackageReference Include=\"A\" Version=\"1.0.0\" />\n<PackageReference Include=\"B\" Version=\"1.0.0\" />\n<PackageReference Include=\"C\" Version=\"1.0.0\" />\n</Project>";

		IReadOnlyDictionary<int, LineHint>? hints = await HintsAsync(features, path, 1, 2);

		Assert.Equal([(1, "→ 2.0.0"), (3, "→ 1.2.0")], hints!.Select(static pair => (pair.Key, pair.Value.Text)).Order());
		Assert.Same(hints, features.LineHints(path, 1));
		Assert.Empty(await features.CodeActionsAsync(path, 3, 1, 3, 1, true));

		IReadOnlyList<CodeActionEntry> actions = await features.CodeActionsAsync(path, 2, 1, 2, 1, true);
		Assert.Equal(["Update A to 2.0.0", "Update A to 1.1.0 (same major version)", "Update all 2 outdated packages in this file"], actions.Select(static action => action.Title));

		await features.ExecuteCodeActionAsync(0);
		Assert.Equal(new HostTextEdit(2, 40, 2, 45, "2.0.0"), Assert.Single(Assert.Single(host.Edits[0].Operations).Edits));

		await features.ExecuteCodeActionAsync(2);
		Assert.Equal(2, Assert.Single(host.Edits[1].Operations).Edits.Count);
	}

	[Fact]
	public async Task FollowsCentrallyManagedVersions() {
		_feed.Add("a", "1.0.0", "2.0.0");
		string central = Write("Directory.Packages.props", "<Project>\n<PackageVersion Include=\"A\" Version=\"1.0.0\" />\n</Project>");
		(PackageFeatures features, Host host) = Create();
		string path = Path.Combine(_root, "app.csproj");
		host.Open[path] = "<Project>\n<PackageReference Include=\"A\" />\n</Project>";

		Assert.Equal("1.0.0 → 2.0.0", (await HintsAsync(features, path, 1, 1))![1].Text);

		await features.CodeActionsAsync(path, 2, 1, 2, 1, true);
		await features.ExecuteCodeActionAsync(0);
		Assert.Equal(central, Assert.Single(host.Edits[0].Operations).Path);
	}
}
