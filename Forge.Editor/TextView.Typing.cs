using Forge.Core;
using Forge.Syntax;
using Forge.Text;

namespace Forge.Editor;

public sealed partial class TextView
{
	private IndentOptions Indentation => new(TabWidth, InsertSpaces);

	private LanguageConfiguration Configuration => LanguageConfiguration.For(Highlighter.Language);

	private AutoIndent Indenter => new(Snapshot, Highlighter, Configuration, Indentation);

	private string NewLine => Buffer.LineEnding.ToSpan().ToString();

	private int _autoWhitespaceLine = -1;
	private int _autoWhitespaceVersion = -1;

	private void DetectIndentation() {
		IndentOptions detected = IndentOptions.For(Snapshot, Highlighter.Language);
		InsertSpaces = detected.InsertSpaces;
		TabWidth = detected.InsertSpaces ? detected.TabSize : 4;
	}

	private string LineText(int line) => Snapshot.GetText(Snapshot.GetLineSpan(line));

	private int ColumnOf(int offset, out int line) {
		line = Snapshot.GetLineAt(offset);
		return offset - Snapshot.GetLineStartOffset(line);
	}

	private void Edit(int start, int length, ReadOnlySpan<char> text, int caret, TextBuffer.EditKind kind, bool autoWhitespace = false) {
		if (Buffer.ReadOnly) return;

		Buffer.SetEditKind(kind);
		Buffer.BeginEdit();

		if (TrimsAutoWhitespace(start, length, text, out TextSpan trim)) {
			Buffer.Delete(trim.Start, trim.Length);

			if (trim.End <= start) {
				start -= trim.Length;
				caret -= trim.Length;
			}
		}

		Buffer.Replace(start, length, text);
		Buffer.EndEdit();

		if (text.Contains('\n')) _autoClosed.Clear();
		else {
			if (length > 0) ShiftAutoClosed(start, -length);
			if (text.Length > 0) ShiftAutoClosed(start, text.Length);
		}

		SyncSnapshot(start);
		MoveTo(caret, extend: false);

		_autoWhitespaceLine = -1;

		if (!autoWhitespace || length > 0) return;

		TextSpan line = Snapshot.GetLineSpan(CaretLine);
		if (line.Length == 0 || IndentOptions.LeadingWhitespace(LineText(CaretLine)).Length != line.Length) return;

		_autoWhitespaceLine = CaretLine;
		_autoWhitespaceVersion = Buffer.Version;
	}

	private bool TrimsAutoWhitespace(int start, int length, ReadOnlySpan<char> text, out TextSpan trim) {
		trim = default;

		if (_autoWhitespaceLine < 0 || _autoWhitespaceVersion != Buffer.Version || _autoWhitespaceLine >= Snapshot.LineCount) return false;

		trim = Snapshot.GetLineSpan(_autoWhitespaceLine);

		if (_autoWhitespaceLine < Snapshot.GetLineAt(start) || _autoWhitespaceLine > Snapshot.GetLineAt(start + length)) return true;

		return length == 0 && text.Length > 0 && ((start == trim.End && text[0] is '\r' or '\n') || (start == trim.Start && text[^1] == '\n'));
	}

	public void InsertText(ReadOnlySpan<char> text) {
		if (text.IsEmpty) return;

		TextSpan selection = Selection;
		TextBuffer.EditKind kind = text.Length == 1 && !HasSelection ? Buffer.TypingKindFor(text[0]) : TextBuffer.EditKind.Other;
		if (text.Length > 1 && text.ContainsAny('\r', '\n')) text = Buffer.LineEnding.Normalize(text.ToString());

		Edit(selection.Start, selection.Length, text, selection.Start + text.Length, kind);
	}

	public void Type(char character) {
		if (Reindent(character) || Overtype(character) || AutoClose(character) || Surround(character) || SnapToOpenBracket(character)) return;

		InsertText([character]);
	}

	#region Enter

	public void InsertNewLine() {
		TextSpan selection = Selection;
		Enter(selection.Start, selection.End);
	}

	private void Enter(int start, int end) {
		int column = ColumnOf(start, out int line);
		int endColumn = ColumnOf(end, out int endLine);
		AutoIndent indenter = Indenter;
		IndentOptions options = Indentation;
		string newline = NewLine;

		Buffer.PushStackElement();

		if (indenter.TryEnter(line, column, endLine, endColumn, out EnterEdit enter)) {
			string indent = options.Normalize(enter.Action == IndentAction.Outdent ? options.Unshift(enter.Indentation) + enter.Append : enter.Indentation + enter.Append);
			string inserted = newline + indent;
			int caret = start + inserted.Length;

			if (enter.Action == IndentAction.IndentOutdent) inserted += newline + options.Normalize(enter.Indentation);

			Edit(start, end - start, inserted, caret, TextBuffer.EditKind.TypingOther, autoWhitespace: true);
			return;
		}

		if (indenter.ForEnter(line, column, endLine, endColumn) is { } ruled) {
			string rest = LineText(endLine);
			int firstText = rest.AsSpan().IndexOfAnyExcept(' ', '\t');
			string indent = options.Normalize(ruled);
			int caret = start + newline.Length + indent.Length;

			if (firstText >= 0 && endColumn <= firstText) {
				int visible = options.VisibleColumn(rest.AsSpan(0, endColumn));
				if (!options.InsertSpaces) visible = (visible + options.TabSize - 1) / options.TabSize;
				caret += Math.Min(visible - indent.Length, 0);
			}

			int until = Snapshot.GetLineStartOffset(endLine) + (firstText < 0 ? rest.Length : Math.Max(endColumn, firstText));
			Edit(start, until - start, newline + indent, caret, TextBuffer.EditKind.TypingOther, autoWhitespace: true);
			return;
		}

		ReadOnlySpan<char> leading = IndentOptions.LeadingWhitespace(LineText(line));
		string kept = newline + options.Normalize(leading[..Math.Min(leading.Length, column)].ToString());
		Edit(start, end - start, kept, start + kept.Length, TextBuffer.EditKind.TypingOther, autoWhitespace: true);
	}

	public void InsertLine(int direction) {
		int line = CaretLine;

		if (direction < 0 && line == 0) {
			PushUndoStop();
			Edit(0, 0, NewLine, 0, TextBuffer.EditKind.Other);
			PushUndoStop();
			return;
		}

		if (direction > 0 && BetweenBrackets()) {
			InsertNewLine();
			return;
		}

		int end = Snapshot.GetLineSpan(direction < 0 ? line - 1 : line).End;
		Enter(end, end);
		PushUndoStop();
	}

	private bool BetweenBrackets() {
		if (HasSelection || CaretOffset == 0 || CaretOffset >= Snapshot.Length) return false;

		foreach ((string open, string close) in Configuration.Brackets)
			if (open.Length == 1 && close.Length == 1 && Snapshot[CaretOffset - 1] == open[0] && Snapshot[CaretOffset] == close[0]) return true;

		return false;
	}

	#endregion

	#region Tab

	public void InsertTab() {
		TextSpan selection = Selection;
		int column = ColumnOf(selection.Start, out int line);
		TextSpan span = Snapshot.GetLineSpan(line);

		if (HasSelection && (Snapshot.GetLineAt(selection.End) != line || (selection.Start == span.Start && selection.End == span.End))) {
			IndentLines(1);
			return;
		}

		string text = LineText(line);
		PushUndoStop();

		if (!HasSelection && string.IsNullOrWhiteSpace(text)) {
			string indent = Indenter.ForBlankLine(line) is { Length: > 0 } good ? good : "\t";
			indent = Indentation.Normalize(indent);

			if (!text.StartsWith(indent, StringComparison.Ordinal)) {
				Edit(span.Start, span.Length, indent, span.Start + indent.Length, TextBuffer.EditKind.Other, autoWhitespace: true);
				PushUndoStop();
				return;
			}
		}

		string tab = InsertSpaces ? new string(' ', TabWidth - (Indentation.VisibleColumn(text.AsSpan(0, column)) % TabWidth)) : "\t";
		Edit(selection.Start, selection.Length, tab, selection.Start + tab.Length, TextBuffer.EditKind.Other, autoWhitespace: true);
		PushUndoStop();
	}

	public void IndentLines(int direction) {
		if (Buffer.ReadOnly) return;

		(int first, int last) = SelectedLines();
		bool selected = HasSelection;
		int anchorColumn = ColumnOf(SelectionAnchor, out int anchorLine);
		int caretColumn = ColumnOf(CaretOffset, out int caretLine);
		bool anchorFirst = SelectionAnchor <= CaretOffset;
		IndentOptions options = Indentation;

		PushUndoStop();
		Buffer.BeginEdit();

		for (int line = last; line >= first; line--) {
			string text = LineText(line);
			string indent = IndentOptions.LeadingWhitespace(text).ToString();

			if (direction < 0 ? indent.Length == 0 : text.Length == 0 && first != last) continue;

			int aligned = Math.Min(Alignment(line, indent, options), indent.Length);
			string shifting = indent[..^aligned];
			string shifted = direction < 0 ? options.Unshift(shifting) : options.Shift(shifting);
			int start = Snapshot.GetLineStartOffset(line);

			if (line == anchorLine) anchorColumn = Shifted(anchorColumn, shifting.Length, shifted.Length, selected && (anchorFirst || anchorColumn == shifting.Length));
			if (line == caretLine) caretColumn = Shifted(caretColumn, shifting.Length, shifted.Length, selected && (!anchorFirst || caretColumn == shifting.Length));

			if (shifted != shifting) Buffer.Replace(start, shifting.Length, shifted);
		}

		Buffer.EndEdit();
		_autoClosed.Clear();
		SyncSnapshot(Snapshot.GetLineStartOffset(first));
		Select(Snapshot.GetLineStartOffset(anchorLine) + anchorColumn, Snapshot.GetLineStartOffset(caretLine) + caretColumn);
		PushUndoStop();
	}

	private static int Shifted(int column, int before, int after, bool stays) {
		if (column > before) return column + after - before;

		return stays || column < before ? Math.Min(column, after) : after;
	}

	private int Alignment(int line, string indent, in IndentOptions options) {
		if (line == 0 || options.VisibleColumn(indent) % options.TabSize == 0) return 0;

		int length = Snapshot.GetLineSpan(line - 1).Length;
		if (!Indenter.TryEnter(line - 1, length, line - 1, length, out EnterEdit enter)) return 0;

		int spaces = enter.Append.AsSpan().IndexOfAnyExcept(' ');
		if (spaces < 0) spaces = enter.Append.Length;

		int trailing = 0;
		while (trailing < Math.Min(spaces, options.TabSize) && trailing < indent.Length && indent[^(trailing + 1)] == ' ') trailing++;

		return trailing;
	}

	#endregion

	#region Auto-closing pairs

	private readonly List<(int Open, int Close)> _autoClosed = [];

	private void ShiftAutoClosed(int at, int delta) {
		int removedEnd = at - delta;

		for (int i = _autoClosed.Count - 1; i >= 0; i--) {
			(int open, int close) = _autoClosed[i];

			if (delta < 0 && (open >= at && open < removedEnd || close >= at && close < removedEnd)) {
				_autoClosed.RemoveAt(i);
				continue;
			}

			int shift = delta < 0 ? removedEnd : at;
			_autoClosed[i] = (open >= shift ? open + delta : open, close >= shift ? close + delta : close);
		}
	}

	private int AutoClosedAt(int close, char character) {
		if (close >= Snapshot.Length || Snapshot[close] != character) return -1;

		return _autoClosed.FindIndex(entry => entry.Close == close && entry.Open < CaretOffset);
	}

	private void PruneAutoClosed() => _autoClosed.RemoveAll(e => CaretOffset <= e.Open || CaretOffset > e.Close || e.Close >= Snapshot.Length);

	public void ForgetAutoClosed() => _autoClosed.Clear();

	private static bool IsQuote(char character) => character is '\'' or '"' or '`';

	private bool Reindent(char character) {
		if (Configuration.IndentRules is null) return false;

		TextSpan selection = Selection;
		int column = ColumnOf(selection.Start, out int line);
		int endColumn = ColumnOf(selection.End, out int endLine);
		bool opensPair = Array.Exists(Configuration.AutoClosingPairs, pair => pair.Open[^1] == character);

		if (Indenter.ForType(line, column, endLine, endColumn, character, opensPair) is not { } wanted) return false;

		string text = LineText(line);
		string current = IndentOptions.LeadingWhitespace(text.AsSpan(0, column)).ToString();

		if (wanted == Indentation.Normalize(current)) return false;

		string close = ClosingFor(character) ?? string.Empty;
		string typed = Indentation.Normalize(wanted) + text[current.Length..column] + character;
		int start = Snapshot.GetLineStartOffset(line);

		Buffer.PushStackElement();
		Edit(start, selection.End - start, typed + close, start + typed.Length, TextBuffer.EditKind.TypingOther);
		if (close.Length == 1) _autoClosed.Add((CaretOffset - 1, CaretOffset));

		return true;
	}

	private bool Overtype(char character) {
		if (HasSelection || AutoClosedAt(CaretOffset, character) is var tracked && tracked < 0) return false;

		if (IsQuote(character) && CaretOffset > 1 && Snapshot[CaretOffset - 1] == '\\') return false;

		_autoClosed.RemoveAt(tracked);
		MoveTo(CaretOffset + 1, extend: false);
		return true;
	}

	private bool AutoClose(char character) {
		if (ClosingFor(character) is not { } close) return false;

		int at = CaretOffset;
		Buffer.PushStackElement();
		Edit(at, 0, character + close, at + 1, TextBuffer.EditKind.TypingOther);
		if (close.Length == 1) _autoClosed.Add((at, at + 1));

		return true;
	}

	private string? ClosingFor(char character) {
		if (HasSelection || Buffer.ReadOnly) return null;

		LanguageConfiguration configuration = Configuration;
		int column = ColumnOf(CaretOffset, out int line);
		string text = LineText(line);
		ReadOnlySpan<char> before = text.AsSpan(0, column);
		ReadOnlySpan<char> after = text.AsSpan(column);
		AutoClosingPair? pair = null;

		foreach (AutoClosingPair candidate in configuration.AutoClosingPairs) {
			if (candidate.Open[^1] != character || candidate.Open.Length <= (pair?.Open.Length ?? 0)) continue;

			if (before.EndsWith(candidate.Open.AsSpan(0, candidate.Open.Length - 1), StringComparison.Ordinal)) pair = candidate;
		}

		if (pair is null) return null;

		if (after.Length > 0) {
			string allowed = IsQuote(character) ? configuration.AutoCloseBeforeQuotes : configuration.AutoCloseBeforeBrackets;
			if (!allowed.Contains(after[0]) && !StartsWithClosing(configuration, after)) return null;
		}

		if (pair.Open.Length == 1 && character is '\'' or '"' && column > 0 && WordOperations.IsWordCharacter(before[^1])) return null;

		if (!pair.InString || !pair.InComment || !pair.InRegex) {
			if (text.Length > 0 && !pair.AllowedIn(Highlighter.KindAt(Snapshot, line, Math.Max(0, column - 1)))) return null;
			if (!pair.AllowedIn(Highlighter.KindIfInserting(Snapshot, line, column, Neutral(pair)))) return null;
		}

		string? contained = Contained(configuration, pair);
		return contained is not null && after.StartsWith(contained, StringComparison.Ordinal) ? pair.Close[..^contained.Length] : pair.Close;
	}

	private static bool StartsWithClosing(LanguageConfiguration configuration, ReadOnlySpan<char> text) {
		bool closes = false;

		foreach (AutoClosingPair pair in configuration.AutoClosingPairs) {
			if (text.StartsWith(pair.Open, StringComparison.Ordinal)) return false;

			closes |= text.StartsWith(pair.Close, StringComparison.Ordinal);
		}

		return closes;
	}

	private static string? Contained(LanguageConfiguration configuration, AutoClosingPair pair) {
		if (pair.Open.Length <= 1) return null;

		AutoClosingPair? result = null;

		foreach (AutoClosingPair candidate in configuration.AutoClosingPairs) {
			if (candidate.Open == pair.Open || !pair.Open.Contains(candidate.Open, StringComparison.Ordinal) || !pair.Close.EndsWith(candidate.Close, StringComparison.Ordinal)) continue;

			if (result is null || candidate.Open.Length > result.Open.Length) result = candidate;
		}

		return result?.Close;
	}

	private static char Neutral(AutoClosingPair pair) {
		foreach (char character in "0123456789abcdefghijklmnopqrstuvwxyz")
			if (!pair.Open.Contains(character) && !pair.Close.Contains(character)) return character;

		return '0';
	}

	private bool Surround(char character) {
		if (!HasSelection || Buffer.ReadOnly || Configuration.SurroundingClose(character) is not { } close) return false;

		TextSpan selection = Selection;
		string text = Buffer.GetText(selection);

		if (text.AsSpan().IndexOfAnyExcept(" \t\r\n") < 0) return false;

		if (IsQuote(character) && text.Length == 1 && IsQuote(text[0])) return false;

		PushUndoStop();
		Buffer.BeginEdit();
		Buffer.Insert(selection.End, close);
		Buffer.Insert(selection.Start, [character]);
		Buffer.EndEdit();
		_autoClosed.Clear();
		SyncSnapshot(selection.Start);
		Select(selection.Start + 1, selection.End + 1);
		PushUndoStop();
		return true;
	}

	private bool SnapToOpenBracket(char character) {
		if (HasSelection || !Configuration.IsClosingBracket(character, out string open, out string close)) return false;

		int column = ColumnOf(CaretOffset, out int line);
		string text = LineText(line);

		if (!string.IsNullOrWhiteSpace(text[..column]) || (text.Length > 0 && Highlighter.KindAt(Snapshot, line, column) != StandardToken.Other)) return false;

		int match = Indenter.MatchingOpenLine(line, column, open[0], close[0]);
		if (match < 0 || match == line) return false;

		string typed = Indentation.Normalize(IndentOptions.LeadingWhitespace(LineText(match)).ToString()) + character;
		int start = Snapshot.GetLineStartOffset(line);
		Edit(start, column, typed, start + typed.Length, Buffer.TypingKindFor(character));
		PushUndoStop();
		return true;
	}

	#endregion

	#region Deleting

	public void Backspace() {
		if (DeleteSelectedMatches()) return;

		if (HasSelection) {
			DeleteSelection();
			return;
		}

		if (CaretOffset == 0) return;

		int column = ColumnOf(CaretOffset, out int line);

		if (DeletesPair()) {
			Buffer.PushStackElement();
			Edit(CaretOffset - 1, 2, [], CaretOffset - 1, TextBuffer.EditKind.DeletingLeft);
			return;
		}

		int start = CaretOffset - 1;

		if (column == 0) {
			if (start > 0 && Snapshot[start] == '\n' && Snapshot[start - 1] == '\r') start--;

			Buffer.PushStackElement();
		}
		else {
			string text = LineText(line);
			ReadOnlySpan<char> indent = IndentOptions.LeadingWhitespace(text);

			if (column <= indent.Length) {
				int visible = Indentation.VisibleColumn(indent[..column]);
				start = CaretOffset - column + Math.Min(column - 1, Indentation.ColumnAt(indent, (visible - 1) / TabWidth * TabWidth));
			}
			else if (start > 0 && char.IsLowSurrogate(Snapshot[start]) && char.IsHighSurrogate(Snapshot[start - 1])) start--;
		}

		Edit(start, CaretOffset - start, [], start, TextBuffer.EditKind.DeletingLeft);
	}

	private bool DeletesPair() => CaretOffset < Snapshot.Length && AutoClosedAt(CaretOffset, Snapshot[CaretOffset]) is >= 0 and int tracked && _autoClosed[tracked].Open == CaretOffset - 1;

	public void DeleteForward() {
		if (DeleteSelectedMatches()) return;

		if (HasSelection) {
			DeleteSelection();
			return;
		}

		if (CaretOffset >= Snapshot.Length) return;

		int end = CaretOffset + 1;
		if (Snapshot[CaretOffset] == '\r' && end < Snapshot.Length && Snapshot[end] == '\n') end++;
		else if (char.IsHighSurrogate(Snapshot[CaretOffset]) && end < Snapshot.Length && char.IsLowSurrogate(Snapshot[end])) end++;

		if (Snapshot[end - 1] == '\n') Buffer.PushStackElement();

		Edit(CaretOffset, end - CaretOffset, [], CaretOffset, TextBuffer.EditKind.DeletingRight);
	}

	public void DeleteWord(int direction) {
		if (HasSelection) {
			DeleteSelection();
			return;
		}

		int column = ColumnOf(CaretOffset, out int line);
		TextSpan span = Snapshot.GetLineSpan(line);
		string text = LineText(line);
		int from = CaretOffset;
		int to = CaretOffset;

		if (direction < 0) {
			if (DeletesPair()) (from, to) = (from - 1, to + 1);
			else if (column > 0) from = span.Start + WordOperations.DeleteLeft(text, column);
			else if (line > 0) from = Snapshot.GetLineSpan(line - 1).End;
		}
		else if (column < text.Length) to = span.Start + WordOperations.DeleteRight(text, column);
		else if (line + 1 < Snapshot.LineCount) to = Snapshot.GetLineStartOffset(line + 1) + WordOperations.FirstWord(LineText(line + 1));

		if (from == to) return;

		PushUndoStop();
		Edit(from, to - from, [], from, TextBuffer.EditKind.Other);
		PushUndoStop();
	}

	#endregion

	public void MoveWord(int direction, bool extend) {
		int column = ColumnOf(CaretOffset, out int line);

		if (direction < 0 && column == 0 && line > 0) column = Snapshot.GetLineSpan(--line).Length;
		else if (direction > 0 && column == Snapshot.GetLineSpan(line).Length && line + 1 < Snapshot.LineCount) {
			line++;
			column = 0;
		}

		string text = LineText(line);
		int target = direction < 0 ? WordOperations.Left(text, column) : WordOperations.Right(text, column);
		MoveTo(SkipHidden(Snapshot.GetLineStartOffset(line) + target, direction), extend);
	}

	#region Lines

	public void MoveLines(int direction) {
		(int first, int last) = SelectedLines();
		int other = direction < 0 ? first - 1 : last + 1;

		if (other < 0 || other >= Snapshot.LineCount || Buffer.ReadOnly) return;

		TextSpan moved = TextSpan.FromBounds(Snapshot.GetLineStartOffset(first), Snapshot.GetLineSpan(last).End);
		TextSpan passed = Snapshot.GetLineSpan(other);
		string text = Buffer.GetText(passed);
		string separator = NewLine;
		int shift = direction < 0 ? passed.Start - moved.Start : passed.Length + separator.Length;
		(int anchor, int caret) = (SelectionAnchor + shift, CaretOffset + shift);

		PushUndoStop();
		Buffer.BeginEdit();

		if (direction < 0) {
			Buffer.Insert(moved.End, separator + text);
			Buffer.Delete(passed.Start, moved.Start - passed.Start);
		}
		else {
			Buffer.Delete(moved.End, passed.End - moved.End);
			Buffer.Insert(moved.Start, text + separator);
		}

		Buffer.EndEdit();
		_autoClosed.Clear();
		SyncSnapshot(Math.Min(moved.Start, passed.Start));
		Select(anchor, caret);
		PushUndoStop();
	}

	public void CopyLines(int direction) {
		if (Buffer.ReadOnly) return;

		(int first, int last) = SelectedLines();
		TextSpan span = TextSpan.FromBounds(Snapshot.GetLineStartOffset(first), Snapshot.GetLineSpan(last).End);
		string copy = NewLine + Buffer.GetText(span);
		int shift = direction < 0 ? 0 : copy.Length;
		(int anchor, int caret) = (SelectionAnchor + shift, CaretOffset + shift);

		PushUndoStop();
		Buffer.Insert(span.End, copy);
		_autoClosed.Clear();
		SyncSnapshot(span.Start);
		Select(anchor, caret);
		PushUndoStop();
	}

	public void ToggleLineComment() {
		if (Buffer.ReadOnly) return;

		LanguageConfiguration configuration = Configuration;

		if (configuration.LineComment is not { Length: > 0 } marker) {
			if (configuration.BlockCommentStart is { } start && configuration.BlockCommentEnd is { } end) ToggleBlockComment(start, end);
			return;
		}

		(int first, int last) = SelectedLines();
		bool blank = true;
		bool removing = true;
		int column = int.MaxValue;

		for (int line = first; line <= last; line++) {
			string text = LineText(line);
			if (string.IsNullOrWhiteSpace(text)) continue;

			blank = false;
			int indent = IndentOptions.LeadingWhitespace(text).Length;
			removing &= text.AsSpan(indent).StartsWith(marker, StringComparison.Ordinal);
			column = Math.Min(column, Indentation.VisibleColumn(text.AsSpan(0, indent)));
		}

		if (blank) {
			removing = false;
			for (int line = first; line <= last; line++) column = Math.Min(column, Indentation.VisibleColumn(LineText(line)));
		}

		column = column / TabWidth * TabWidth;
		(int anchor, int caret) = (SelectionAnchor, CaretOffset);

		PushUndoStop();
		Buffer.BeginEdit();

		for (int line = last; line >= first; line--) {
			string text = LineText(line);
			if (!blank && string.IsNullOrWhiteSpace(text)) continue;

			int indent = IndentOptions.LeadingWhitespace(text).Length;
			int at = Snapshot.GetLineStartOffset(line);
			int length = marker.Length;

			if (removing) {
				at += indent;
				if (indent + length < text.Length && text[indent + length] == ' ') length++;

				Buffer.Delete(at, length);
				anchor = anchor > at ? Math.Max(at, anchor - length) : anchor;
				caret = caret > at ? Math.Max(at, caret - length) : caret;
				continue;
			}

			at += Indentation.ColumnAt(text.AsSpan(0, indent), column);
			Buffer.Insert(at, marker + " ");
			bool movesAtStart = anchor == caret;
			if (anchor > at || (movesAtStart && anchor == at)) anchor += length + 1;
			if (caret > at || (movesAtStart && caret == at)) caret += length + 1;
		}

		Buffer.EndEdit();
		_autoClosed.Clear();
		SyncSnapshot(Snapshot.GetLineStartOffset(first));
		Select(anchor, caret);
		PushUndoStop();
	}

	private void ToggleBlockComment(string start, string end) {
		(int first, int last) = SelectedLines();
		int from = Snapshot.GetLineStartOffset(first) + IndentOptions.LeadingWhitespace(LineText(first)).Length;
		int to = Snapshot.GetLineSpan(last).End;
		string text = Buffer.GetText(from, to - from);
		string trimmed = text.TrimEnd();
		(int anchor, int caret) = (SelectionAnchor, CaretOffset);

		PushUndoStop();
		Buffer.BeginEdit();

		if (trimmed.Length >= start.Length + end.Length && trimmed.StartsWith(start, StringComparison.Ordinal) && trimmed.EndsWith(end, StringComparison.Ordinal)) {
			int opening = start.Length + (trimmed[start.Length] == ' ' ? 1 : 0);
			int closing = end.Length + (trimmed.Length - end.Length > opening && trimmed[^(end.Length + 1)] == ' ' ? 1 : 0);
			Buffer.Delete(from + trimmed.Length - closing, closing);
			Buffer.Delete(from, opening);
			(anchor, caret) = (Math.Max(Math.Min(anchor, from), anchor - opening), Math.Max(Math.Min(caret, from), caret - opening));
		}
		else {
			Buffer.Insert(to, " " + end);
			Buffer.Insert(from, start + " ");
			if (anchor >= from) anchor += start.Length + 1;
			if (caret >= from) caret += start.Length + 1;
		}

		Buffer.EndEdit();
		_autoClosed.Clear();
		SyncSnapshot(from);
		Select(anchor, caret);
		PushUndoStop();
	}

	#endregion

	#region Clipboard

	private static string? _copiedLine;

	public string CopyForClipboard() {
		string text = CopyText();
		_copiedLine = HasSelection || SelectedMatches.Length > 1 ? null : text;
		return text;
	}

	public void Paste(string text) {
		if (HasSelection || text != _copiedLine) {
			InsertText(text);
			return;
		}

		int start = Snapshot.GetLineStartOffset(CaretLine);
		string line = Buffer.LineEnding.Normalize(text);
		PushUndoStop();
		Edit(start, 0, line, CaretOffset + line.Length, TextBuffer.EditKind.Other);
		PushUndoStop();
	}

	#endregion
}
