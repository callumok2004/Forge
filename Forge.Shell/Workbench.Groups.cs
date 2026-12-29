using Forge.Common.UI;
using Forge.Core;
using Forge.Editor;
using Forge.Workbench;
using Forge.Workspace;

namespace Forge.Shell;

public sealed partial class Workbench
{
	public const string SplitCommand = "workbench.action.splitEditor";

	private readonly List<EditorGroup> _groups = [];
	private Action<EditorGroup>? _configureGroup;
	private EditorGroup? _findGroup;
	private long _groupClock;

	public EditorGrid<EditorGroup> Grid => field ??= new EditorGrid<EditorGroup>(Group);

	public EditorDrag Drag => field ??= new EditorDrag(this);

	public IReadOnlyList<EditorGroup> Groups {
		get {
			if (_groups.Count == 0) _groups.Add(new EditorGroup(this));

			return _groups;
		}
	}

	public EditorGroup Group {
		get => field ??= Groups[0];
		private set;
	}

	public IEnumerable<Document> AllDocuments => Groups.SelectMany(static group => group.Documents.Where((_, index) => group.Panes[index] is null)).Distinct();

	public bool IsOpen(Document document) => Groups.Any(group => group.Documents.Contains(document));

	public EditorGroup? GroupOf(Document document) => Group.Documents.Contains(document) ? Group : Groups.FirstOrDefault(group => group.Documents.Contains(document));

	public Document? DocumentOf(TextView view) {
		foreach (EditorGroup group in Groups)
			if (group.Views.IndexOf(view) is >= 0 and int index) return group.Documents[index];

		return null;
	}

	public IEnumerable<TextView> ViewsOf(Document document) {
		int active = Group.Documents.IndexOf(document);

		if (active >= 0) yield return Group.Views[active];

		foreach (EditorGroup group in Groups) {
			if (ReferenceEquals(group, Group)) continue;
			if (group.Documents.IndexOf(document) is >= 0 and int index) yield return group.Views[index];
		}
	}

	public bool IsVisible(Common.Editor.ITextView view) => Groups.Any(group => ReferenceEquals(group.ActiveView, view));

	public void ConfigureGroups(Action<EditorGroup> configure) {
		_configureGroup = configure;

		foreach (EditorGroup group in Groups) configure(group);

		SyncEditorActions();
	}

	public void ActivateGroup(EditorGroup group) {
		group.LastActive = ++_groupClock;

		if (Grid.Maximized is { } maximized && !ReferenceEquals(maximized, group)) Grid.Maximized = null;
		if (ReferenceEquals(group, Group)) return;

		IntelliSense?.Dismiss();

		if (Group.FocusedView is { } previous) previous.CaretVisible = false;

		Group = group;

		if (group.FocusedView is { } view) {
			view.ClaimBuffer();
			view.ResetBlink();
		}

		SyncExplorer();
		SyncBreadcrumbs();
	}

	public void FocusGroup(EditorGroup? group) {
		if (group is null) return;

		ActivateGroup(group);
		FocusEditor?.Invoke();
	}

	public void FocusGroup(int index) {
		EditorGroup[] ordered = [.. Grid.Items];

		if (index < ordered.Length) FocusGroup(ordered[index]);
		else if (index == ordered.Length) FocusGroup(AddGroup(ordered[^1], SplitDirection.Right));
	}

	public void FocusNeighbour(SplitDirection direction) => FocusGroup(Grid.Neighbour(Group, direction));

	public EditorGroup AddGroup(EditorGroup at, SplitDirection direction) {
		EditorGroup added = new(this);
		_groups.Add(added);
		Grid.Split(at, direction, added);
		_configureGroup?.Invoke(added);
		SyncEditorActions();
		return added;
	}

	public void SplitEditor(SplitDirection direction) {
		EditorGroup source = Group;
		int index = source.ActiveIndex;

		FocusGroup(AddGroup(source, direction));

		if (index >= 0 && source.Panes[index] is null) CopyInto(source, index);
	}

	private void CopyInto(EditorGroup source, int index) {
		Document document = source.Documents[index];
		TextView from = source.Views[index];

		if (Group.Documents.IndexOf(document) is >= 0 and int existing) {
			Activate(existing);
			return;
		}

		Open(document);

		if (_diffEditors.ContainsKey(from) && document is { DiffOriginalUri: { } original, DiffOriginalText: { } text }) ShowDiff(document, original, text, from.LastLineHeight, from.LastViewportHeight);
	}

	public void RemoveGroup(EditorGroup group) {
		if (Groups.Count == 1 || group.Documents.Count > 0) return;

		_groups.Remove(group);
		Grid.Remove(group);
		group.Lenses.Release();
		group.Parent?.RemoveChild(group);

		if (!ReferenceEquals(group, Group)) return;

		FocusGroup(Groups.MaxBy(static candidate => candidate.LastActive));
	}

	private static void Reindex(EditorGroup group, int removed) => group.ActiveIndex = group.Documents.Count == 0 ? -1 : removed < group.ActiveIndex ? group.ActiveIndex - 1 : Math.Min(group.ActiveIndex, group.Documents.Count - 1);

	private bool _holdReveal;

	private void SyncExplorer() {
		if (!_holdReveal) Sidebar.SelectedPath = ActiveDocument?.Path;
	}

	private void WithoutReveal(Action action) {
		bool previous = _holdReveal;
		_holdReveal = true;

		try {
			action();
		}
		finally {
			_holdReveal = previous;
		}
	}

	private void Settle(EditorGroup group, int removed) {
		Reindex(group, removed);
		Settle(group);
	}

	private void Settle(EditorGroup group) {
		if (group.Documents.Count == 0 && Groups.Count > 1 && !_openingPreview && (Settings.Current.GetBoolean("workbench.editor.closeEmptyGroups") ?? true)) {
			RemoveGroup(group);
			return;
		}

		if (!ReferenceEquals(group, Group)) {
			group.Breadcrumbs.SetPath(RootPath, group.ActiveFilePath);
			return;
		}

		ActiveView?.ClaimBuffer();
		SyncExplorer();
		SyncBreadcrumbs();
	}

	public void MoveTab(EditorGroup group, int from, int to) {
		if ((uint)from >= (uint)group.Documents.Count) return;

		to = Math.Clamp(to, 0, group.Documents.Count - 1);

		if (ReferenceEquals(group.Documents[from], group.Preview)) group.Preview = null;

		if (to == from) return;

		Document? active = group.ActiveIndex >= 0 ? group.Documents[group.ActiveIndex] : null;
		Shift(group.Documents, from, to);
		Shift(group.Views, from, to);
		Shift(group.Panes, from, to);

		if (active is not null) group.ActiveIndex = group.Documents.IndexOf(active);
	}

	private static void Shift<T>(List<T> list, int from, int to) {
		T item = list[from];
		list.RemoveAt(from);
		list.Insert(to, item);
	}

	public void MoveEditor(EditorGroup source, int index, EditorGroup target, int at, bool copy) {
		if ((uint)index >= (uint)source.Documents.Count) return;

		if (ReferenceEquals(source, target)) {
			MoveTab(source, index, at > index ? at - 1 : at);
			FocusGroup(target);
			return;
		}

		Document document = source.Documents[index];
		EditorPane? pane = source.Panes[index];

		if (target.Documents.IndexOf(document) is >= 0 and int existing) {
			FocusGroup(target);
			Activate(existing);
			MoveTab(target, existing, at > existing ? at - 1 : at);

			if (!copy) Close(source, index);

			return;
		}

		at = Math.Clamp(at, 0, target.Documents.Count);

		if (copy && pane is null) {
			FocusGroup(target);
			CopyInto(source, index);
			MoveTab(target, target.ActiveIndex, at);
			return;
		}

		TextView view = source.Views[index];

		if (view.Diff is not null) view.Diff = target.Diff;
		if (ReferenceEquals(source.Preview, document)) source.Preview = null;

		source.Documents.RemoveAt(index);
		source.Views.RemoveAt(index);
		source.Panes.RemoveAt(index);

		target.Documents.Insert(at, document);
		target.Views.Insert(at, view);
		target.Panes.Insert(at, pane);
		target.ActiveIndex = at;

		Reindex(source, index);
		FocusGroup(target);
		Settle(source);
		Activate(at);
	}

	public void MoveActiveEditor(int delta) {
		EditorGroup[] ordered = [.. Grid.Items];
		int next = Array.IndexOf(ordered, Group) + delta;
		EditorGroup source = Group;

		if (source.ActiveIndex < 0) return;

		if (next < 0 || next >= ordered.Length) {
			if (source.Documents.Count == 1) return;

			MoveEditor(source, source.ActiveIndex, AddGroup(source, delta < 0 ? SplitDirection.Left : SplitDirection.Right), 0, copy: false);
			return;
		}

		MoveEditor(source, source.ActiveIndex, ordered[next], ordered[next].Documents.Count, copy: false);
	}

	public void MoveActiveGroup(SplitDirection direction) {
		if (Grid.Neighbour(Group, direction) is { } neighbour) Grid.Move(Group, neighbour, direction);
	}

	public void ToggleMaximizedGroup() => Grid.Maximized = Grid.Maximized is null && Groups.Count > 1 ? Group : null;

	public void OpenToSide(string path) {
		if (Group.Documents.Count > 0) FocusGroup(Grid.Neighbour(Group, SplitDirection.Right) ?? AddGroup(Group, SplitDirection.Right));

		OpenFile(path, preview: false);
	}

	public void CloseEverywhere(string path) {
		foreach (EditorGroup group in _groups.ToArray()) {
			int index = group.Documents.FindIndex(document => string.Equals(document.Path, path, StringComparison.OrdinalIgnoreCase));

			if (index >= 0) Close(group, index);
		}
	}

	public EditorGroup FindGroup => _findGroup is { } group && _groups.Contains(group) ? group : Group;

	private void SyncFind() {
		if (!Find.IsOpen) {
			_findGroup = null;
			return;
		}

		if (Find.Attached is { } view && Groups.FirstOrDefault(group => group.Views.Contains(view)) is { } owner) _findGroup = owner;

		_findGroup ??= Group;

		if (HasFocus(Find) && !ReferenceEquals(FindGroup, Group)) ActivateGroup(FindGroup);
	}

	public EditorGridState? CaptureGrid() => Groups.Count == 1 ? null : Capture(Grid.Root);

	private static bool HasFocus(Panel panel) {
		for (Panel? focused = Common.UI.Panel.Ui?.GetFocus(); focused is not null; focused = focused.Parent)
			if (ReferenceEquals(focused, panel)) return true;

		return false;
	}

	private EditorGridState Capture(EditorGrid<EditorGroup>.Node node) => new() {
		Row = node.Row,
		Weight = node.Weight,
		Children = [.. node.Children.Select(Capture)],
		Files = node.Item is { } group ? [.. group.Documents.Where((_, index) => group.Panes[index] is null).Select(static document => document.Path).OfType<string>()] : [],
		Active = node.Item?.ActiveFilePath,
		Focused = ReferenceEquals(node.Item, Group),
	};

	public void RestoreGrid(EditorGridState state) {
		EditorGroup? focused = null;
		EditorGroup first = Group;
		bool used = false;

		Grid.Restore(Build(state));

		foreach (EditorGroup group in _groups.ToArray()) RemoveGroup(group);

		FocusGroup(focused is not null && _groups.Contains(focused) ? focused : _groups[0]);

		EditorGrid<EditorGroup>.Node Build(EditorGridState node) {
			if (node.Children.Count > 0) return EditorGrid<EditorGroup>.Branch(node.Row, node.Weight, node.Children.Select(Build));

			EditorGroup group = used ? new EditorGroup(this) : first;

			if (used) {
				_groups.Add(group);
				_configureGroup?.Invoke(group);
			}

			used = true;
			Group = group;

			foreach (string path in node.Files)
				if (File.Exists(path)) OpenFile(path, preview: false);

			if (node.Active is { } active && IndexOf(active) is >= 0 and int index) Activate(index);
			if (node.Focused) focused = group;

			return EditorGrid<EditorGroup>.Leaf(group, node.Weight);
		}
	}
}
