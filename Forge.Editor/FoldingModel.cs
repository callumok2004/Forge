using Forge.Text;

namespace Forge.Editor;

public sealed class FoldingModel
{
	public const int MaxRegions = 5000;

	private record struct Region(int Start, int End, int Parent, int Level, FoldKind Kind, bool Collapsed);

	public sealed record Result(int Version, List<FoldRange> Ranges, bool Final);

	private Region[] _regions = [];
	private (Region[] Source, (int Start, int End)[] Scopes)? _scopes;
	private int[] _restore = [];
	private volatile Result? _pending;

	public int RequestedVersion { get; set; } = -1;

	public object? RequestedFrom { get; set; }

	public int Count => _regions.Length;

	public bool HasCollapsed { get; private set; }

	public FoldingModel Clone() => new() { _regions = [.. _regions], _restore = _restore, HasCollapsed = HasCollapsed };

	public void Offer(Result result) => _pending = result;

	public Result? TakePending() {
		Result? result = _pending;
		_pending = null;
		return result;
	}

	public void Restore(int[] collapsed) => _restore = collapsed;

	public int[] Collapsed() {
		if (_restore.Length > 0) return _restore;

		List<int> lines = [];

		foreach (Region region in _regions)
			if (region.Collapsed) lines.Add(region.Start);

		return [.. lines];
	}

	public (int Start, int End)[] Scopes {
		get {
			if (_scopes is not { } known || !ReferenceEquals(known.Source, _regions)) _scopes = known = (_regions, [.. _regions.Where(static region => region.Kind != FoldKind.Comment).Select(static region => (region.Start, region.End + 1))]);

			return known.Scopes;
		}
	}

	public bool Update(List<FoldRange> ranges, int caretLine, bool final) {
		HashSet<int> collapsed = [.. _restore];

		foreach (Region region in _regions)
			if (region.Collapsed && !(caretLine > region.Start && caretLine <= region.End)) collapsed.Add(region.Start);

		if (final) _restore = [];

		Region[] next = Build(ranges);

		for (int i = 0; i < next.Length; i++) next[i].Collapsed = collapsed.Contains(next[i].Start);

		if (next.AsSpan().SequenceEqual(_regions)) return false;

		_regions = next;
		SyncCollapsed();
		return true;
	}

	private static Region[] Build(List<FoldRange> ranges) {
		Region[] regions = Nest(ranges);

		if (regions.Length <= MaxRegions) return regions;

		int max = 0;
		int kept = 0;

		foreach (IGrouping<int, Region> level in regions.GroupBy(static region => region.Level).OrderBy(static group => group.Key)) {
			kept += level.Count();

			if (kept > MaxRegions) break;

			max = level.Key;
		}

		return Nest([.. regions.Where(region => region.Level <= max).Select(static region => new FoldRange(region.Start, region.End, region.Kind))]);
	}

	private static Region[] Nest(List<FoldRange> ranges) {
		Region[] regions = new Region[ranges.Count];
		Stack<int> parents = [];

		for (int i = 0; i < regions.Length; i++) {
			FoldRange range = ranges[i];

			while (parents.TryPeek(out int top) && regions[top].End < range.End) parents.Pop();

			int parent = parents.TryPeek(out int enclosing) ? enclosing : -1;
			regions[i] = new Region(range.Start, range.End, parent, parents.Count + 1, range.Kind, false);
			parents.Push(i);
		}

		return regions;
	}

	public void Track(TextSnapshot before, TextSnapshot after, in TextChange change) {
		if (_regions.Length == 0) return;

		List<FoldRange> moved = new(_regions.Length);
		HashSet<int> collapsed = [];

		foreach (Region region in _regions) {
			int start = LineTracking.Map(before, after, change, region.Start);
			int end = LineTracking.Map(before, after, change, region.End);

			if (end <= start) continue;

			moved.Add(new FoldRange(start, end, region.Kind));

			if (region.Collapsed) collapsed.Add(start);
		}

		_regions = Nest(moved);

		for (int i = 0; i < _regions.Length; i++) _regions[i].Collapsed = collapsed.Contains(_regions[i].Start);

		SyncCollapsed();
	}

	public void Hidden(List<(int Start, int End)> into) {
		into.Clear();

		if (!HasCollapsed) return;

		foreach (Region region in _regions) {
			if (!region.Collapsed) continue;
			if (into.Count > 0 && region.Start <= into[^1].End) {
				if (region.End > into[^1].End) into[^1] = (into[^1].Start, region.End);

				continue;
			}

			into.Add((region.Start, region.End));
		}
	}

	private int StartingAt(int line) {
		int at = LastBefore(line);
		return at >= 0 && _regions[at].Start == line ? at : -1;
	}

	private int LastBefore(int line) {
		int low = 0;
		int high = _regions.Length;

		while (low < high) {
			int mid = (low + high) >>> 1;

			if (_regions[mid].Start <= line) low = mid + 1;
			else high = mid;
		}

		return low - 1;
	}

	private int At(int line) {
		int at = LastBefore(line);

		while (at >= 0 && _regions[at].End < line) at = _regions[at].Parent;

		return at;
	}

	public bool IsFoldable(int line, out bool collapsed) {
		int at = StartingAt(line);
		collapsed = at >= 0 && _regions[at].Collapsed;
		return at >= 0;
	}

	private bool Contains(int outer, int inner) => _regions[outer].Start <= _regions[inner].Start && _regions[outer].End >= _regions[inner].End;

	private bool Set(int index, bool collapsed) {
		if (_regions[index].Collapsed == collapsed) return false;

		_regions[index].Collapsed = collapsed;
		return true;
	}

	private bool Changed(bool changed) {
		if (!changed) return false;

		_restore = [];
		SyncCollapsed();
		return true;
	}

	private void SyncCollapsed() {
		HasCollapsed = false;

		foreach (Region region in _regions) HasCollapsed |= region.Collapsed;
	}

	public bool Click(int line, bool recursive, bool surrounding) {
		int at = StartingAt(line);

		if (at < 0) return false;

		bool wasCollapsed = _regions[at].Collapsed;
		bool changed = false;

		if (surrounding) {
			bool anyCollapsed = false;

			for (int i = 0; i < _regions.Length; i++)
				if (!Contains(at, i) && !Contains(i, at)) anyCollapsed |= _regions[i].Collapsed;

			for (int i = 0; i < _regions.Length; i++)
				if (!Contains(at, i) && !Contains(i, at)) changed |= Set(i, !anyCollapsed);

			return Changed(changed);
		}

		if (recursive) {
			for (int i = at + 1; i < _regions.Length && _regions[i].Start <= _regions[at].End; i++) changed |= Set(i, !wasCollapsed);
		}

		if (wasCollapsed || !changed) changed |= Set(at, !wasCollapsed);

		return Changed(changed);
	}

	public bool Reveal(int line) {
		bool changed = false;

		for (int at = At(line); at >= 0; at = _regions[at].Parent)
			if (line > _regions[at].Start) changed |= Set(at, false);

		return Changed(changed);
	}

	public bool Fold(int line) {
		for (int at = At(line); at >= 0; at = _regions[at].Parent)
			if (Set(at, true)) return Changed(true);

		return false;
	}

	public bool Unfold(int line) => At(line) is >= 0 and int at && Changed(Set(at, false));

	public bool Toggle(int line) => At(line) is >= 0 and int at && Changed(Set(at, !_regions[at].Collapsed));

	public bool SetRecursively(int line, bool collapsed) {
		int at = At(line);

		if (at < 0) return false;

		bool changed = Set(at, collapsed);

		for (int i = at + 1; i < _regions.Length && _regions[i].Start <= _regions[at].End; i++) changed |= Set(i, collapsed);

		return Changed(changed);
	}

	public bool ToggleRecursively(int line) => At(line) is >= 0 and int at && SetRecursively(line, !_regions[at].Collapsed);

	public bool SetAll(bool collapsed) {
		bool changed = false;

		for (int i = 0; i < _regions.Length; i++) changed |= Set(i, collapsed);

		return Changed(changed);
	}

	public bool FoldLevel(int level, int caretLine) {
		bool changed = false;

		for (int i = 0; i < _regions.Length; i++)
			if (_regions[i].Level == level && !(caretLine >= _regions[i].Start && caretLine <= _regions[i].End)) changed |= Set(i, true);

		return Changed(changed);
	}

	public bool SetAllExcept(int line, bool collapsed) {
		int kept = At(line);
		bool changed = false;

		for (int i = 0; i < _regions.Length; i++)
			if (kept < 0 || (!Contains(kept, i) && !Contains(i, kept))) changed |= Set(i, collapsed);

		return Changed(changed);
	}

	public bool SetKind(FoldKind kind, bool collapsed) {
		bool changed = false;

		for (int i = 0; i < _regions.Length; i++)
			if (_regions[i].Kind == kind) changed |= Set(i, collapsed);

		return Changed(changed);
	}

	public int ParentLine(int line) {
		int at = At(line);

		if (at < 0) return -1;
		if (_regions[at].Start != line) return _regions[at].Start;

		return _regions[at].Parent is >= 0 and int parent ? _regions[parent].Start : -1;
	}

	public int SiblingLine(int line, int direction) {
		int at = StartingAt(line);

		if (at < 0) {
			int before = LastBefore(line);
			int nearest = direction < 0 ? before : before + 1;
			return nearest >= 0 && nearest < _regions.Length ? _regions[nearest].Start : -1;
		}

		int parent = _regions[at].Parent;

		for (int i = at + direction; i >= 0 && i < _regions.Length; i += direction) {
			if (parent >= 0 && (_regions[i].Start <= _regions[parent].Start || _regions[i].Start >= _regions[parent].End)) return -1;
			if (_regions[i].Parent == parent) return _regions[i].Start;
		}

		return -1;
	}
}
