using Forge.Extensions.Dotnet.Server.Features;

namespace Forge.Tests;

public class WatchedFilesTests
{
	private const int Created = 1;
	private const int Changed = 2;
	private const int Deleted = 3;

	[Theory]
	[InlineData(Changed, Deleted, Created)]
	[InlineData(Changed, Deleted, Created, Changed)]
	[InlineData(Created, Created, Changed)]
	[InlineData(Created, Created, Deleted, Created)]
	[InlineData(0, Created, Deleted)]
	[InlineData(0, Created, Changed, Deleted)]
	[InlineData(Deleted, Deleted, Created, Deleted)]
	[InlineData(Deleted, Changed, Deleted)]
	public void MergesToWhatHappenedOverall(int expected, params int[] kinds) => Assert.Equal(expected, kinds.Aggregate(0, WatchedFiles.Merge));
}
