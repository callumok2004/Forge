using System.Collections.Concurrent;

using Forge.Common.Git;
using Forge.Core;
using Forge.Git;
using Forge.Workbench;

namespace Forge.Shell;

public sealed class BlameHover
{
	private readonly Workbench _workbench;
	private readonly CommitHover _card;
	private readonly ConcurrentDictionary<string, (ScmGraphItem Item, bool Published)?> _commits = new(StringComparer.Ordinal);

	private string? _root;
	private string? _commit;
	private PixelRect _line;
	private float _pointerX;

	public BlameHover(Workbench workbench, Action<string, GitCommit> open) {
		_workbench = workbench;
		_card = new CommitHover(() => _root, () => _commit is not null, commit => {
			if (_root is { } root) open(root, commit);
		}) { Published = commit => _commits.TryGetValue(commit.Id, out (ScmGraphItem Item, bool Published)? found) && found is { Published: true } };
	}

	public bool Point(string? root, string? commit, in PixelRect line, float pointerX) {
		if (commit is null || root is null) {
			Leave();
			return false;
		}

		if (commit == _commit) return true;

		if (!string.Equals(root, _root, StringComparison.OrdinalIgnoreCase)) _commits.Clear();

		_root = root;
		_commit = commit;
		_line = line;
		_pointerX = pointerX;

		if (_commits.ContainsKey(commit)) Show(commit);
		else ThreadPool.UnsafeQueueUserWorkItem(_ => {
			_commits[commit] = GitHistoryReader.Commit(root, commit) is { } loaded ? (new ScmGraphItem(loaded, ScmGraphKind.Node, [], [], []), GitHistoryReader.IsPublished(root, commit)) : null;
			_workbench.Post(() => Show(commit));
		}, null);

		return true;
	}

	public void Leave() {
		if (_commit is null) return;

		_commit = null;
		_card.Target(null, 0f, 0f);
	}

	private void Show(string commit) {
		if (commit == _commit && _commits.TryGetValue(commit, out (ScmGraphItem Item, bool Published)? found) && found is { } loaded) _card.TargetLine(loaded.Item, _line, _pointerX);
	}
}
