using Forge.Common.Commands;
using Forge.Core.Native;
using Forge.Editor;

namespace Forge.Shell.Actions;

public static class EditorCommands
{
	private const string Category = "Editor";

	public static void Register(ICommandRegistry registry, ShellContext context) {
		static bool Focused() => ShellContext.EditorFocused;

		void Add(string id, string title, string? keybinding, Action<TextView> action, bool navigates = false, bool deletes = false) =>
			registry.Register(new Command(id, title, Category, _ => {
				if (context.ActiveView is not { } view) return;

				if (navigates) view.PushUndoStop();

				action(view);

				if (deletes) context.Workbench.IntelliSense?.Deleted();

				if (navigates) context.Workbench.IntelliSense?.CursorMoved();

				context.RevealCaret();
			}, keybinding, Focused));

		void Move(string id, string title, string keybinding, Action<TextView, bool> move) {
			Add(id, title, keybinding, view => move(view, false), navigates: true);
			Add(id + "Select", title + " Select", "Shift+" + keybinding, view => move(view, true), navigates: true);
		}

		int Page() => Math.Max(1, (int)(context.Workbench.EditorHeight / context.Painter.GetCode().GetLineHeight()) - 2);

		Move("cursorLeft", "Cursor Left", "Left", static (view, extend) => view.MoveHorizontal(-1, extend));
		Move("cursorRight", "Cursor Right", "Right", static (view, extend) => view.MoveHorizontal(1, extend));
		Move("cursorWordLeft", "Cursor Word Left", "Ctrl+Left", static (view, extend) => view.MoveWord(-1, extend));
		Move("cursorWordRight", "Cursor Word Right", "Ctrl+Right", static (view, extend) => view.MoveWord(1, extend));
		Move("cursorUp", "Cursor Up", "Up", static (view, extend) => view.MoveVertical(-1, extend));
		Move("cursorDown", "Cursor Down", "Down", static (view, extend) => view.MoveVertical(1, extend));
		Move("cursorPageUp", "Cursor Page Up", "PageUp", (view, extend) => view.MoveVertical(-Page(), extend));
		Move("cursorPageDown", "Cursor Page Down", "PageDown", (view, extend) => view.MoveVertical(Page(), extend));
		Move("cursorTop", "Cursor Top", "Ctrl+Home", static (view, extend) => view.MoveToDocumentStart(extend));
		Move("cursorBottom", "Cursor Bottom", "Ctrl+End", static (view, extend) => view.MoveToDocumentEnd(extend));
		Move("cursorHome", "Cursor Home", "Home", static (view, extend) => view.MoveToLineStart(extend));
		Move("cursorEnd", "Cursor End", "End", static (view, extend) => view.MoveToLineEnd(extend));

		Add("deleteLeft", "Delete Left", "Backspace|Shift+Backspace", static view => view.Backspace(), deletes: true);
		Add("deleteRight", "Delete Right", "Delete", static view => view.DeleteForward(), deletes: true);
		Add("deleteWordLeft", "Delete Word Left", "Ctrl+Backspace", static view => view.DeleteWord(-1), deletes: true);
		Add("deleteWordRight", "Delete Word Right", "Ctrl+Delete", static view => view.DeleteWord(1), deletes: true);

		Add("editor.action.insertNewLine", "Insert New Line", "Enter|Shift+Enter", view => {
			view.InsertNewLine();
			context.Workbench.IntelliSense?.Typed('\n');
		});
		Add("editor.action.rename", "Rename Symbol", "F2", _ => context.Workbench.IntelliSense?.StartRename());
		Add("editor.action.quickFix", "Quick Fix...", "Ctrl+.", _ => context.Workbench.IntelliSense?.ShowCodeActions());
		Add("editor.action.revealDefinition", "Go to Definition", "F12", _ => context.Workbench.IntelliSense?.RevealDefinition());
		Add("editor.action.goToImplementation", "Go to Implementations", "Ctrl+F12", _ => context.Workbench.IntelliSense?.GoToImplementation());
		Add("editor.action.goToReferences", "Go to References", "Shift+F12", _ => context.Workbench.IntelliSense?.FindReferences());
		Add("editor.action.insertLineAfter", "Insert Line Below", "Ctrl+Enter", view => {
			view.InsertLine(1);
			context.Workbench.IntelliSense?.Typed('\n');
		});
		Add("editor.action.insertLineBefore", "Insert Line Above", "Ctrl+Shift+Enter", view => {
			view.InsertLine(-1);
			context.Workbench.IntelliSense?.Typed('\n');
		});

		Add("tab", "Tab", "Tab", static view => view.InsertTab());

		Add("outdent", "Outdent", "Shift+Tab", static view => view.IndentLines(-1));
		Add("editor.action.indentLines", "Indent Line", "Ctrl+]", static view => view.IndentLines(1));
		Add("editor.action.outdentLines", "Outdent Line", "Ctrl+[", static view => view.IndentLines(-1));
		Add("editor.action.deleteLines", "Delete Line", "Ctrl+Shift+K", static view => view.DeleteLines());
		Add("editor.action.commentLine", "Toggle Line Comment", "Ctrl+/", static view => view.ToggleLineComment());
		Add("expandLineSelection", "Expand Line Selection", "Ctrl+L", static view => view.SelectLine());
		Add("editor.action.copyLinesUpAction", "Copy Line Up", "Shift+Alt+Up", static view => view.CopyLines(-1));
		Add("editor.action.copyLinesDownAction", "Copy Line Down", "Shift+Alt+Down", static view => view.CopyLines(1));
		Add("editor.action.moveLinesUpAction", "Move Line Up", "Alt+Up", static view => view.MoveLines(-1));
		Add("editor.action.moveLinesDownAction", "Move Line Down", "Alt+Down", static view => view.MoveLines(1));
		Add("editor.action.selectAll", "Select All", "Ctrl+A", static view => view.SelectAll());
		Add("editor.action.addSelectionToNextFindMatch", "Add Selection to Next Find Match", "Ctrl+D", static view => view.SelectNextOccurrence());
		Add("editor.action.jumpToBracket", "Go to Bracket", "Ctrl+Shift+\\", static view => view.GoToMatchingBracket());

		Add("editor.action.clipboardCopyAction", "Copy", "Ctrl+C|Ctrl+Insert", static view => Clipboard.SetText(view.CopyForClipboard()));

		Add("editor.action.clipboardCutAction", "Cut", "Ctrl+X|Shift+Delete", static view => {
			Clipboard.SetText(view.CopyForClipboard());
			view.Cut();
		});

		Add("editor.action.clipboardPasteAction", "Paste", "Ctrl+V|Shift+Insert", static view => view.Paste(Clipboard.GetText()));
		Add("undo", "Undo", "Ctrl+Z", static view => view.Undo());
		Add("redo", "Redo", "Ctrl+Y", static view => view.Redo());

		Add("editor.fold", "Fold", "Ctrl+Shift+[", static view => view.Fold(static (folding, line) => folding.Fold(line)));
		Add("editor.unfold", "Unfold", "Ctrl+Shift+]", static view => view.Fold(static (folding, line) => folding.Unfold(line)));
		Add("editor.toggleFold", "Toggle Fold", "Ctrl+K Ctrl+L", static view => view.Fold(static (folding, line) => folding.Toggle(line)));
		Add("editor.foldRecursively", "Fold Recursively", "Ctrl+K Ctrl+[", static view => view.Fold(static (folding, line) => folding.SetRecursively(line, true)));
		Add("editor.unfoldRecursively", "Unfold Recursively", "Ctrl+K Ctrl+]", static view => view.Fold(static (folding, line) => folding.SetRecursively(line, false)));
		Add("editor.toggleFoldRecursively", "Toggle Fold Recursively", "Ctrl+K Ctrl+Shift+L", static view => view.Fold(static (folding, line) => folding.ToggleRecursively(line)));
		Add("editor.foldAll", "Fold All", "Ctrl+K Ctrl+0", static view => view.Fold(static (folding, _) => folding.SetAll(true)));
		Add("editor.unfoldAll", "Unfold All", "Ctrl+K Ctrl+J", static view => view.Fold(static (folding, _) => folding.SetAll(false)));
		Add("editor.foldAllExcept", "Fold All Except Selected", "Ctrl+K Ctrl+-", static view => view.Fold(static (folding, line) => folding.SetAllExcept(line, true)));
		Add("editor.unfoldAllExcept", "Unfold All Except Selected", "Ctrl+K Ctrl+=", static view => view.Fold(static (folding, line) => folding.SetAllExcept(line, false)));
		Add("editor.foldAllBlockComments", "Fold All Block Comments", "Ctrl+K Ctrl+/", static view => view.Fold(static (folding, _) => folding.SetKind(FoldKind.Comment, true)));
		Add("editor.foldAllMarkerRegions", "Fold All Regions", "Ctrl+K Ctrl+8", static view => view.Fold(static (folding, _) => folding.SetKind(FoldKind.Region, true)));
		Add("editor.unfoldAllMarkerRegions", "Unfold All Regions", "Ctrl+K Ctrl+9", static view => view.Fold(static (folding, _) => folding.SetKind(FoldKind.Region, false)));
		Add("editor.foldLevel1", "Fold Level 1", "Ctrl+K Ctrl+1", static view => view.Fold(static (folding, line) => folding.FoldLevel(1, line)));
		Add("editor.foldLevel2", "Fold Level 2", "Ctrl+K Ctrl+2", static view => view.Fold(static (folding, line) => folding.FoldLevel(2, line)));
		Add("editor.foldLevel3", "Fold Level 3", "Ctrl+K Ctrl+3", static view => view.Fold(static (folding, line) => folding.FoldLevel(3, line)));
		Add("editor.foldLevel4", "Fold Level 4", "Ctrl+K Ctrl+4", static view => view.Fold(static (folding, line) => folding.FoldLevel(4, line)));
		Add("editor.foldLevel5", "Fold Level 5", "Ctrl+K Ctrl+5", static view => view.Fold(static (folding, line) => folding.FoldLevel(5, line)));
		Add("editor.foldLevel6", "Fold Level 6", "Ctrl+K Ctrl+6", static view => view.Fold(static (folding, line) => folding.FoldLevel(6, line)));
		Add("editor.foldLevel7", "Fold Level 7", "Ctrl+K Ctrl+7", static view => view.Fold(static (folding, line) => folding.FoldLevel(7, line)));
		Add("editor.gotoParentFold", "Go to Parent Fold", string.Empty, static view => GoToFold(view, view.Folding?.ParentLine(view.CaretLine)));
		Add("editor.gotoPreviousFold", "Go to Previous Folding Range", string.Empty, static view => GoToFold(view, view.Folding?.SiblingLine(view.CaretLine, -1)));
		Add("editor.gotoNextFold", "Go to Next Folding Range", string.Empty, static view => GoToFold(view, view.Folding?.SiblingLine(view.CaretLine, 1)));
	}

	private static void GoToFold(TextView view, int? line) {
		if (line is >= 0 and int target) view.MoveTo(view.Snapshot.GetLineStartOffset(target), extend: false);
	}
}
