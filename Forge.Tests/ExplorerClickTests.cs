using Forge.Common.UI;
using Forge.UI.Controls;
using Forge.Workbench;
using Forge.Workspace;

namespace Forge.Tests;

public sealed class ExplorerClickTests : IDisposable
{
	private readonly string _root = Directory.CreateTempSubdirectory("forge-explorer-click").FullName;
	private readonly Forge.Shell.Workbench _workbench;
	private readonly ListPanel _list;

	public ExplorerClickTests() {
		typeof(Forge.Workbench.ForgeDllMain).GetProperty(nameof(Forge.Workbench.ForgeDllMain.Channels))!.SetValue(null, new Forge.Commands.OutputChannels());

		foreach (string file in (string[])["alpha/one.cs", "beta/two.cs", "four.cs", "three.cs"]) {
			Directory.CreateDirectory(Path.GetDirectoryName(At(file))!);
			File.WriteAllText(At(file), "class C;\n");
		}

		_workbench = new Forge.Shell.Workbench(1f) { RootPath = _root };
		Explorer.FileOpened = path => _workbench.OpenFile(path, preview: true);
		Explorer.SetTree(new FileTree(_root));
		_list = Explorer.Children.OfType<ListPanel>().Single();
		_list.SetSize(300f, 600f);
	}

	private ExplorerView Explorer => _workbench.Sidebar.Explorer;

	public void Dispose() {
		_workbench.Dispose();
		Directory.Delete(_root, recursive: true);
	}

	private string At(string file) => Path.GetFullPath(Path.Combine(_root, file));

	private List<string> Expanded() {
		List<string> expanded = [];
		Explorer.CaptureExpanded(expanded);
		return expanded;
	}

	private void Press(int row) => _list.OnMousePressed(MouseButton.Left, 20f, _list.RowTop(row) + 2f);

	private void Release(int row) => _list.OnMouseReleased(MouseButton.Left, 20f, _list.RowTop(row) + 2f);

	[Fact]
	public void ReplacingThePreviewTabLeavesTheNeighbouringTabsFolderCollapsed() {
		_workbench.OpenFile(At("alpha/one.cs"), preview: false);
		_workbench.OpenFile(At("four.cs"), preview: true);
		Explorer.CollapseAll();

		Press(3);
		Release(3);

		Assert.Equal(At("three.cs"), _workbench.ActiveDocument?.Path);
		Assert.Equal(3, _list.Selected);
		Assert.Empty(Expanded());
	}

	[Fact]
	public void ClosingEveryTabLeavesFoldersCollapsed() {
		_workbench.OpenFile(At("alpha/one.cs"), preview: false);
		_workbench.OpenFile(At("beta/two.cs"), preview: false);
		Explorer.CollapseAll();

		_workbench.CloseAll();

		Assert.Empty(_workbench.Documents);
		Assert.Empty(Expanded());
	}

	[Fact]
	public void ClosingTheActiveTabStillRevealsTheNextOne() {
		_workbench.OpenFile(At("alpha/one.cs"), preview: false);
		_workbench.OpenFile(At("four.cs"), preview: false);
		Explorer.CollapseAll();

		_workbench.CloseEditor(1);

		Assert.Equal([At("alpha")], Expanded());
	}

	[Fact]
	public void AFolderAppearingMidClickIsNotOpenedInsteadOfTheFile() {
		Press(2);
		Directory.CreateDirectory(At("gamma"));
		Explorer.Reload([_root]);
		Release(2);

		Assert.Equal(At("four.cs"), _workbench.ActiveDocument?.Path);
		Assert.Empty(Expanded());
	}
}
