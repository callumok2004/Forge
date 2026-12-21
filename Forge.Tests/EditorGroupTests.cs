using Forge.Shell;
using Forge.Workbench;
using Forge.Workspace;

using Bench = Forge.Shell.Workbench;

namespace Forge.Tests;

public sealed class EditorGroupTests : IDisposable
{
	private readonly string _root = Directory.CreateTempSubdirectory("forge-groups").FullName;
	private readonly Bench _workbench;

	public EditorGroupTests() {
		Forge.Commands.OutputChannels channels = new();
		typeof(Forge.Workbench.ForgeDllMain).GetProperty("Channels")!.SetValue(null, channels);
		typeof(Forge.Shell.ForgeDllMain).GetProperty("Channels")!.SetValue(null, channels);
		_workbench = new Bench(1f);
	}

	public void Dispose() {
		_workbench.Dispose();
		Directory.Delete(_root, true);
	}

	private string Write(string name, string text = "class A {\n\tint x;\n}\n") {
		string path = Path.Combine(_root, name);
		File.WriteAllText(path, text);
		return path;
	}

	private void Open(params ReadOnlySpan<string> names) {
		foreach (string name in names) _workbench.OpenFile(Write(name), preview: false);
	}

	private static string[] Names(EditorGroup group) => [.. group.Documents.Select(static document => document.Name)];

	[Fact]
	public void SplittingSharesTheDocumentAndKeepsTheView() {
		Open("a.cs");
		_workbench.ActiveView!.MoveTo(5, false);
		_workbench.ActiveView.SetScrollY(12f);
		_workbench.SplitEditor(SplitDirection.Right);

		EditorGroup left = _workbench.Groups[0];
		EditorGroup right = _workbench.Groups[1];
		Assert.Same(right, _workbench.Group);
		Assert.Same(left.Documents[0], right.Documents[0]);
		Assert.NotSame(left.Views[0], right.Views[0]);
		Assert.Equal(5, right.Views[0].CaretOffset);
		Assert.Equal(12f, right.Views[0].ScrollY);
	}

	[Fact]
	public void EditsShowInBothViewsAndUndoRestoresTheEditedOne() {
		Open("a.cs");
		_workbench.SplitEditor(SplitDirection.Right);
		EditorGroup left = _workbench.Groups[0];
		EditorGroup right = _workbench.Groups[1];
		left.Views[0].MoveTo(9, false);

		_workbench.ActivateGroup(right);
		right.Views[0].MoveTo(0, false);
		right.Views[0].InsertText("xx");
		Assert.Equal(left.Views[0].Snapshot.GetText(), right.Views[0].Snapshot.GetText());
		Assert.Equal(11, left.Views[0].CaretOffset);

		right.Views[0].Undo();
		Assert.Equal(0, right.Views[0].CaretOffset);
		Assert.Equal(9, left.Views[0].CaretOffset);
	}

	[Fact]
	public void ClosingOneOfTwoViewsKeepsTheDocumentAlive() {
		List<string> events = [];
		_workbench.DocumentAdded += document => events.Add("+" + document.Name);
		_workbench.DocumentRemoved += document => events.Add("-" + document.Name);

		Open("a.cs");
		_workbench.SplitEditor(SplitDirection.Right);
		_workbench.ActiveView!.InsertText("dirty");
		_workbench.CloseActive();

		Assert.Single(_workbench.Groups);
		Assert.Equal(["+a.cs"], events);
		Assert.True(_workbench.ActiveDocument!.IsDirty());
	}

	[Fact]
	public void MovingTheLastTabClosesItsGroupAndKeepsTheSameView() {
		Open("a.cs", "b.cs");
		_workbench.MoveActiveEditor(1);
		Assert.Equal(["a.cs"], Names(_workbench.Groups[0]));
		Assert.Equal(["b.cs"], Names(_workbench.Groups[1]));

		object view = _workbench.ActiveView!;
		_workbench.MoveActiveEditor(-1);
		Assert.Equal(["a.cs", "b.cs"], Names(Assert.Single(_workbench.Groups)));
		Assert.Same(view, _workbench.ActiveView);
	}

	[Fact]
	public void ReorderingKeepsTheActiveTabAndPinsPreviews() {
		Open("a.cs", "b.cs");
		_workbench.OpenFile(Write("c.cs"), preview: true);
		Assert.Equal(2, _workbench.PreviewIndex);

		_workbench.MoveEditor(_workbench.Group, 2, _workbench.Group, 0, copy: false);
		Assert.Equal(["c.cs", "a.cs", "b.cs"], Names(_workbench.Group));
		Assert.Equal(0, _workbench.ActiveIndex);
		Assert.Equal(-1, _workbench.PreviewIndex);

		_workbench.MoveEditor(_workbench.Group, 1, _workbench.Group, 3, copy: false);
		Assert.Equal(["c.cs", "b.cs", "a.cs"], Names(_workbench.Group));
		Assert.Equal(0, _workbench.ActiveIndex);
	}

	[Fact]
	public void ClosingABackgroundTabKeepsTheActiveOne() {
		Open("a.cs", "b.cs", "c.cs");
		_workbench.CloseEditor(0);
		Assert.Equal("c.cs", _workbench.ActiveDocument!.Name);
	}

	[Fact]
	public void SavingFromAnotherGroupLeavesFocusAlone() {
		Open("a.cs");
		_workbench.SplitEditor(SplitDirection.Right);
		Open("b.cs");
		Document first = _workbench.Groups[0].Documents[0];
		first.Buffer.Insert(0, "// hi\n");
		_workbench.Save(first, participants: false);

		Assert.False(first.IsDirty());
		Assert.Equal("b.cs", _workbench.ActiveDocument!.Name);
	}

	[Fact]
	public void OpeningAFileFromTheOtherGroupSharesItsUnsavedText() {
		Open("a.cs");
		_workbench.ActiveView!.InsertText("unsaved");
		_workbench.FocusGroup(1);
		Assert.Empty(_workbench.Group.Documents);

		_workbench.OpenFile(Path.Combine(_root, "a.cs"));
		Assert.StartsWith("unsaved", _workbench.ActiveView!.Snapshot.GetText());
	}

	[Fact]
	public void LayoutSurvivesARestart() {
		Open("a.cs", "b.cs");
		_workbench.SplitEditor(SplitDirection.Right);
		_workbench.SplitEditor(SplitDirection.Down);
		Open("c.cs");
		_workbench.FocusGroup(0);
		_workbench.Activate(0);

		using Bench restored = new(1f);
		restored.RestoreGrid(_workbench.CaptureGrid()!);
		Assert.Equal(_workbench.Grid.Items.Select(static group => string.Join(',', Names(group))), restored.Grid.Items.Select(static group => string.Join(',', Names(group))));
		Assert.Equal("a.cs", restored.ActiveDocument!.Name);
		Assert.Equal(3, restored.Groups.Count);
	}

	[Theory]
	[InlineData(500f, 300f, true, null)]
	[InlineData(50f, 300f, true, SplitDirection.Left)]
	[InlineData(960f, 300f, true, SplitDirection.Right)]
	[InlineData(500f, 20f, true, SplitDirection.Up)]
	[InlineData(500f, 590f, true, SplitDirection.Down)]
	[InlineData(50f, 300f, false, null)]
	public void DropZonesMatchTheEdges(float x, float y, bool splitting, SplitDirection? expected) => Assert.Equal(expected, EditorDrag.Zone(x, y, 1000f, 600f, splitting));
}
