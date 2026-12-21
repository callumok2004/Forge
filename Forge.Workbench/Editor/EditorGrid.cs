namespace Forge.Workbench;

public enum SplitDirection : byte
{
	Left,
	Right,
	Up,
	Down,
}

public readonly record struct GridRect(float Left, float Top, float Width, float Height)
{
	public float Right => Left + Width;

	public float Bottom => Top + Height;

	public bool Contains(float x, float y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

public sealed class EditorGrid<T> where T : class
{
	public const float MinWidth = 220f;
	public const float MinHeight = 70f;

	public sealed class Node
	{
		internal Node(T? item) => Item = item;

		public T? Item { get; internal set; }

		public Node? Parent { get; internal set; }

		public bool Row { get; internal set; }

		public List<Node> Children { get; } = [];

		public float Weight { get; internal set; } = 1f;

		public GridRect Bounds { get; internal set; }

		internal float Extent;
	}

	public readonly record struct Sash(Node Branch, int Index, GridRect Bounds, bool Vertical);

	private readonly List<Sash> _sashes = [];
	private float[] _dragExtents = [];
	private float _dragOrigin;
	private Node? _dragging;
	private float _scale = 1f;
	private float _gap = 1f;

	public EditorGrid(T first) => Root = new Node(first);

	public Node Root { get; private set; }

	public T? Maximized { get; set; }

	public IReadOnlyList<Sash> Sashes => _sashes;

	public IEnumerable<T> Items => Leaves(Root).Select(static leaf => leaf.Item!);

	private static IEnumerable<Node> Leaves(Node node) => node.Item is not null ? [node] : node.Children.SelectMany(Leaves);

	private Node Find(T item) => Leaves(Root).First(leaf => ReferenceEquals(leaf.Item, item));

	public GridRect BoundsOf(T item) => Find(item).Bounds;

	public void Split(T at, SplitDirection direction, T added) {
		Maximized = null;

		Node target = Find(at);
		Node leaf = new(added);
		bool row = direction is SplitDirection.Left or SplitDirection.Right;
		int offset = direction is SplitDirection.Right or SplitDirection.Down ? 1 : 0;

		if (target.Parent is { } parent && parent.Row == row) {
			bool even = parent.Children.TrueForAll(child => MathF.Abs(child.Weight - target.Weight) <= target.Weight * 0.02f);

			if (!even) target.Weight /= 2f;

			leaf.Weight = target.Weight;
			leaf.Parent = parent;
			parent.Children.Insert(parent.Children.IndexOf(target) + offset, leaf);
			return;
		}

		Node branch = new(null) { Row = row, Weight = target.Weight };
		Replace(target, branch);
		target.Weight = leaf.Weight = 1f;
		target.Parent = leaf.Parent = branch;
		branch.Children.Add(target);
		branch.Children.Insert(offset, leaf);
	}

	private void Replace(Node old, Node next) {
		next.Parent = old.Parent;

		if (old.Parent is { } parent) parent.Children[parent.Children.IndexOf(old)] = next;
		else Root = next;
	}

	public void Remove(T item) {
		Node leaf = Find(item);

		if (ReferenceEquals(Maximized, item)) Maximized = null;
		if (leaf.Parent is not { } parent) return;

		int index = parent.Children.IndexOf(leaf);
		parent.Children.RemoveAt(index);
		parent.Children[Math.Min(index, parent.Children.Count - 1)].Weight += parent.Children.Count == 1 ? 0f : leaf.Weight;

		if (parent.Children.Count > 1) return;

		Node only = parent.Children[0];
		only.Weight = parent.Weight;
		Replace(parent, only);

		if (only.Item is not null || only.Parent is not { } outer || outer.Row != only.Row) return;

		float total = only.Children.Sum(static child => child.Weight);
		int at = outer.Children.IndexOf(only);
		outer.Children.RemoveAt(at);

		foreach (Node child in only.Children) {
			child.Weight = only.Weight * child.Weight / total;
			child.Parent = outer;
		}

		outer.Children.InsertRange(at, only.Children);
	}

	public void Move(T item, T target, SplitDirection direction) {
		if (ReferenceEquals(item, target)) return;

		Remove(item);
		Split(target, direction, item);
	}

	public void Even() => Even(Root);

	private static void Even(Node node) {
		foreach (Node child in node.Children) {
			child.Weight = 1f;
			Even(child);
		}
	}

	public static void Distribute(Node branch) {
		foreach (Node child in branch.Children) child.Weight = 1f;
	}

	public T? Neighbour(T item, SplitDirection direction) {
		GridRect from = BoundsOf(item);
		T? best = null;
		float bestOverlap = 0f;
		float bestDistance = float.MaxValue;

		foreach (Node leaf in Leaves(Root)) {
			GridRect to = leaf.Bounds;
			float distance = direction switch {
				SplitDirection.Left => from.Left - to.Right,
				SplitDirection.Right => to.Left - from.Right,
				SplitDirection.Up => from.Top - to.Bottom,
				_ => to.Top - from.Bottom,
			};

			float overlap = direction is SplitDirection.Left or SplitDirection.Right ? MathF.Min(from.Bottom, to.Bottom) - MathF.Max(from.Top, to.Top) : MathF.Min(from.Right, to.Right) - MathF.Max(from.Left, to.Left);

			if (distance < -0.5f || overlap <= 0f || ReferenceEquals(leaf.Item, item)) continue;
			if (distance > bestDistance + 0.5f || (distance > bestDistance - 0.5f && overlap <= bestOverlap)) continue;

			best = leaf.Item;
			bestDistance = distance;
			bestOverlap = overlap;
		}

		return best;
	}

	public void Layout(GridRect area, float scale) {
		_scale = scale;
		_gap = MathF.Max(1f, MathF.Round(scale));
		_sashes.Clear();

		if (Maximized is { } maximized) {
			foreach (Node leaf in Leaves(Root)) leaf.Bounds = ReferenceEquals(leaf.Item, maximized) ? area : default;

			return;
		}

		Layout(Root, area);
	}

	private float MinExtent(Node node, bool row) {
		if (node.Item is not null) return (row ? MinWidth : MinHeight) * _scale;

		return node.Row == row ? node.Children.Sum(child => MinExtent(child, row)) + ((node.Children.Count - 1) * _gap) : node.Children.Max(child => MinExtent(child, row));
	}

	private void Layout(Node node, GridRect area) {
		node.Bounds = area;

		if (node.Item is not null) return;

		float available = (node.Row ? area.Width : area.Height) - ((node.Children.Count - 1) * _gap);
		Allocate(node, MathF.Max(0f, available));

		float at = node.Row ? area.Left : area.Top;
		float exact = at;

		for (int i = 0; i < node.Children.Count; i++) {
			Node child = node.Children[i];
			exact += child.Extent;

			float end = i == node.Children.Count - 1 ? (node.Row ? area.Right : area.Bottom) : MathF.Round(exact);
			float extent = MathF.Max(0f, end - at);
			Layout(child, node.Row ? new GridRect(at, area.Top, extent, area.Height) : new GridRect(area.Left, at, area.Width, extent));

			if (i < node.Children.Count - 1) _sashes.Add(new Sash(node, i, node.Row ? new GridRect(end, area.Top, _gap, area.Height) : new GridRect(area.Left, end, area.Width, _gap), node.Row));

			at = end + _gap;
			exact += _gap;
		}
	}

	private void Allocate(Node node, float available) {
		float minimum = node.Children.Sum(child => MinExtent(child, node.Row));

		if (minimum >= available) {
			foreach (Node child in node.Children) child.Extent = available * MinExtent(child, node.Row) / minimum;

			return;
		}

		foreach (Node child in node.Children) child.Extent = -1f;

		float remaining = available;
		float weight = node.Children.Sum(static child => child.Weight);
		bool clamped = true;

		while (clamped) {
			clamped = false;

			foreach (Node child in node.Children) {
				float least = MinExtent(child, node.Row);

				if (child.Extent >= 0f || remaining * child.Weight / weight >= least) continue;

				child.Extent = least;
				remaining -= least;
				weight -= child.Weight;
				clamped = true;
				break;
			}
		}

		foreach (Node child in node.Children)
			if (child.Extent < 0f) child.Extent = remaining * child.Weight / weight;
	}

	public void BeginDrag(Sash sash, float position) {
		_dragging = sash.Branch;
		_dragOrigin = position;
		_dragExtents = [.. sash.Branch.Children.Select(static child => child.Extent)];
	}

	public void EndDrag() => _dragging = null;

	public bool Drag(int index, float position) {
		if (_dragging is not { } branch || _dragExtents.Length != branch.Children.Count) return false;

		float delta = position - _dragOrigin;
		float slack = 0f;

		if (delta > 0f) for (int i = index + 1; i < _dragExtents.Length; i++) slack += MathF.Max(0f, _dragExtents[i] - MinExtent(branch.Children[i], branch.Row));
		else for (int i = index; i >= 0; i--) slack += MathF.Max(0f, _dragExtents[i] - MinExtent(branch.Children[i], branch.Row));

		float amount = MathF.Min(MathF.Abs(delta), slack);
		float left = amount;
		Span<float> extents = stackalloc float[_dragExtents.Length];
		_dragExtents.CopyTo(extents);

		int step = delta > 0f ? 1 : -1;

		for (int i = delta > 0f ? index + 1 : index; i >= 0 && i < extents.Length && left > 0f; i += step) {
			float taken = MathF.Min(left, MathF.Max(0f, extents[i] - MinExtent(branch.Children[i], branch.Row)));
			extents[i] -= taken;
			left -= taken;
		}

		extents[delta > 0f ? index : index + 1] += amount;

		for (int i = 0; i < extents.Length; i++) branch.Children[i].Weight = extents[i];

		return true;
	}

	public void Restore(Node root) => Root = root;

	public static Node Leaf(T item, float weight) => new(item) { Weight = weight };

	public static Node Branch(bool row, float weight, IEnumerable<Node> children) {
		Node branch = new(null) { Row = row, Weight = weight };

		foreach (Node child in children) {
			child.Parent = branch;
			branch.Children.Add(child);
		}

		return branch;
	}
}
