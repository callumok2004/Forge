using Forge.Common.Debug;
using Forge.Core;
using Forge.Core.Native;
using Forge.Editor;
using Forge.Language;
using Forge.Workbench;

namespace Forge.Shell;

public sealed class DebugStopPresenter(Workbench workbench, ShellContext context, IDebug debugger, nint window)
{
	public ExceptionWidget Widget { get; } = new();

	private const int MaximumStatement = 4000;

	private TextView? _zoneView;

	public void Reveal(DebugReveal reveal) {
		workbench.OpenFile(reveal.Path);

		if (workbench.ActiveView is not { } view || !string.Equals(workbench.ActiveFilePath, reveal.Path, StringComparison.OrdinalIgnoreCase)) return;

		int line = Math.Clamp(reveal.Line - 1, 0, Math.Max(0, view.Snapshot.LineCount - 1));
		Forge.Text.TextSpan span = view.Snapshot.GetLineSpan(line);

		view.PushUndoStop();
		view.MoveTo(Math.Clamp(span.Start + Math.Max(0, reveal.Column - 1), span.Start, span.End), extend: false);
		view.RevealLineInCenterIfOutsideViewport(line, context.Painter.GetCode().GetLineHeight(), workbench.EditorHeight);

		if (Settings.Current.GetBoolean("debug.focusEditorOnBreak") ?? true) workbench.FocusEditor?.Invoke();

		if (reveal.IsTopFrame && (Settings.Current.GetBoolean("debug.focusWindowOnBreak") ?? true)) Win32.SetForegroundWindow(window);

		if (reveal.Exception is { } exception) ShowException(view, exception, reveal);

		context.RefreshEditor();
	}

	private void ShowException(TextView view, DebugExceptionInfo exception, DebugReveal reveal) {
		ClearZone();
		Widget.Closed = ClearZone;
		Widget.Show(exception, reveal.Path, reveal.Line);
		_zoneView = view;
		Widget.ZoneId = view.AddZone(reveal.Line - 1, 0f);

		if (reveal.IsTopFrame && exception.ExceptionId.EndsWith("NullReferenceException", StringComparison.Ordinal) && debugger.GetFocusedFrame() is { } frame) ExplainNull(view, exception, reveal, frame);
	}

	private void ExplainNull(TextView view, DebugExceptionInfo exception, DebugReveal reveal, DebugStackFrame frame) {
		Forge.Text.TextSnapshot snapshot = view.Snapshot;

		if (frame.Line < 1 || frame.Line > snapshot.LineCount) return;

		Forge.Text.TextSpan line = snapshot.GetLineSpan(frame.Line - 1);
		int start = Math.Clamp(line.Start + frame.Column - 1, line.Start, line.End);
		int end = Math.Min(snapshot.Length, start + MaximumStatement);

		if (frame.EndLine >= frame.Line && frame.EndLine <= snapshot.LineCount && frame.EndColumn > 0) end = Math.Clamp(snapshot.GetLineStartOffset(frame.EndLine - 1) + frame.EndColumn - 1, start, end);

		string statement = snapshot.GetText(Forge.Text.TextSpan.FromBounds(start, end));

		_ = Task.Run(async () => {
			IReadOnlyList<NullReceiver> nulls = await NullReceivers.ResolveAsync(statement, async expression => (await debugger.EvaluateAsync(expression, "hover"))?.Value);

			if (nulls.Count == 0) return;

			workbench.Post(() => {
				if (_zoneView != view || !Widget.Showing(exception)) return;

				Widget.Show(exception with { Description = $"{NullReceivers.Describe(nulls)}\n{exception.Description}" }, reveal.Path, reveal.Line);

				if (nulls.Count == 1 && view.Snapshot == snapshot) {
					int at = start + nulls[0].Start;
					int target = snapshot.GetLineAt(at);
					int column = at - snapshot.GetLineStartOffset(target);
					view.NullHighlight = new TextView.HoverRange(target, column, column + nulls[0].Length);
				}

				context.RefreshEditor();
			});
		});
	}

	public void Clear() => Widget.Hide();

	private void ClearZone() {
		if (_zoneView is { } view) {
			view.NullHighlight = null;

			if (Widget.ZoneId >= 0) view.RemoveZone(Widget.ZoneId);
		}

		_zoneView = null;
		Widget.ZoneId = -1;
		context.RefreshEditor();
	}

	public void Place(float textLeft, float editorTop, float textWidth, float lineHeight, float originX, float originY) {
		if (!Widget.IsOpen || _zoneView is not { } view || workbench.ActiveView != view) {
			Widget.Visible = false;
			return;
		}

		float height = Widget.Measure(textWidth);

		if (view.Zones.FirstOrDefault(zone => zone.Id == Widget.ZoneId) is { } zone && zone.Height != height) {
			view.ResizeZone(Widget.ZoneId, height);
			context.RefreshEditor();
		}

		Widget.Visible = true;
		Widget.SetBounds(textLeft - originX, editorTop + view.ZoneTop(Widget.ZoneId, lineHeight) - view.ScrollY - originY, textWidth, height);
	}
}
