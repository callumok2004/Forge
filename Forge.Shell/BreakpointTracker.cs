using Forge.Debug;
using Forge.Editor;
using Forge.Text;
using Forge.Workspace;

namespace Forge.Shell;

public sealed class BreakpointTracker
{
	private readonly BreakpointStore _store;
	private readonly Dictionary<Document, (Action<TextBuffer, TextChange> Handler, TextSnapshot Snapshot)> _tracked = [];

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

		if (document.Path is not { } path || before.LineCount == after.LineCount && change.RemovedLength == 0) return;

		_store.Move(path, line => MapLine(before, after, change, line - 1) + 1);
	}

	public static int MapLine(TextSnapshot before, TextSnapshot after, in TextChange change, int line) {
		if (line < 0 || line >= before.LineCount) return line;

		TextSpan span = before.GetLineSpan(line);
		int anchor = span.Start;

		while (anchor < span.End && before[anchor] is ' ' or '\t') anchor++;

		if (anchor == span.End) anchor = span.Start;

		return after.GetLineAt(Math.Clamp(MapOffset(anchor, change), 0, after.Length));
	}

	private static int MapOffset(int offset, in TextChange change) {
		if (offset < change.Offset || (offset == change.Offset && change.RemovedLength > 0)) return offset;
		if (offset >= change.Offset + change.RemovedLength) return offset + change.Delta;

		return Math.Min(offset, change.Offset + change.InsertedLength);
	}
}
