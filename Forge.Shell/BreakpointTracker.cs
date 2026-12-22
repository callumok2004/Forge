using Forge.Debug;
using Forge.Editor;
using Forge.Text;
using Forge.Workspace;

namespace Forge.Shell;

public sealed class BreakpointTracker
{
	private readonly BreakpointStore _store;
	private readonly Dictionary<Document, (Action<TextBuffer, TextChange> Handler, TextSnapshot Snapshot)> _tracked = [];

	public delegate void EditHandler(string path, TextSnapshot before, TextSnapshot after, in TextChange change);

	public event EditHandler? Edited;

	public BreakpointTracker(BreakpointStore store) => _store = store;

	public void Track(Document document) {
		if (_tracked.ContainsKey(document)) return;

		Action<TextBuffer, TextChange> handler = (buffer, change) => OnChanged(document, buffer, change);
		_tracked.Add(document, (handler, document.Buffer.CreateSnapshot()));
		document.Buffer.Changed += handler;
	}

	public void Untrack(Document document) {
		if (_tracked.Remove(document, out var tracked)) document.Buffer.Changed -= tracked.Handler;
	}

	private void OnChanged(Document document, TextBuffer buffer, TextChange change) {
		(Action<TextBuffer, TextChange> handler, TextSnapshot before) = _tracked[document];
		TextSnapshot after = buffer.CreateSnapshot();
		_tracked[document] = (handler, after);

		if (document.Path is not { } path) return;

		Edited?.Invoke(path, before, after, change);

		if (before.LineCount == after.LineCount && change.RemovedLength == 0) return;

		_store.Move(path, line => LineTracking.Map(before, after, change, line - 1) + 1);
	}
}
