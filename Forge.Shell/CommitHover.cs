using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

using Forge.Common.Git;
using Forge.Common.Render;
using Forge.Common.UI;
using Forge.Core;
using Forge.Core.Native;
using Forge.Git;
using Forge.Language;
using Forge.Theming;
using Forge.UI.Controls;
using Forge.Workbench;

namespace Forge.Shell;

public sealed partial class CommitHover : Panel
{
	private const int ShowDelay = 500;
	private const int HideDelay = 200;
	private const int StatTimeout = 1000;
	private const int TickInterval = 50;
	private const float FontSize = 12f;
	private const float LineHeight = 19f;
	private const float MaxWidth = 700f;
	private const float PaddingX = 8f;
	private const float PaddingTop = 6f;
	private const float PaddingBottom = 4f;
	private const float Margin = 4f;
	private const float Radius = 3f;
	private const float PillRadius = 10f;
	private const float PillGap = 4f;
	private const float PointerSize = 3f;
	private const float ShadowBlur = 12f;
	private const int ShadowSteps = 6;
	private const string ViewCommand = "command:git.viewCommit";
	private const string CopyCommand = "command:git.copyContentToClipboard";
	private const string RemoteCommand = "command:github.openOnGitHub";

	private readonly record struct Pill(float X, float Y, float Width, float Height, Codicon Icon, float IconSize, string Name, float TextX, Color Background, Color Foreground);

	private readonly ScmGraphView? _graph;
	private readonly Func<string?> _root;
	private readonly Func<bool> _showing;
	private readonly Action<GitCommit> _open;
	private readonly ConcurrentDictionary<string, (int Files, int Insertions, int Deletions)?> _stats = new(StringComparer.Ordinal);
	private readonly TextSelection _selection = new();
	private readonly List<Pill> _pills = [];

	private HoverMarkdownLayout? _markdown;
	private ScmGraphItem? _item;
	private ScmGraphItem? _shown;
	private long _showAt;
	private long _hideAt;
	private float _anchorX;
	private float _rowTop;
	private float _rowHeight;
	private float _cardWidth;
	private float _cardHeight;
	private float _pointerY;
	private bool _onLeft;
	private bool _below;
	private bool _over;
	private bool _selecting;
	private string? _hoveredHref;
	private string? _remoteRoot;
	private (string Owner, string Repository)? _remote;

	public CommitHover(ScmGraphView graph) {
		Name = "CommitHover";
		_graph = graph;
		_root = () => graph.Repository?.GetRootPath();
		_showing = () => graph.IsShowing;
		_open = graph.OpenChanges;
	}

	public CommitHover(Func<string?> root, Func<bool> showing, Action<GitCommit> open) {
		Name = "BlameHover";
		_root = root;
		_showing = showing;
		_open = open;
	}

	public Func<GitCommit, bool>? Published { get; init; }

	public bool IsOpen => _shown is not null;

	public void TargetLine(ScmGraphItem item, in PixelRect line, float pointerX) {
		_anchorX = pointerX;
		Target(item, line.Top, line.Bottom - line.Top);
	}

	public override bool DismissOnOutsideClick => false;

	public override bool DismissOnFocusLost => true;

	public override void OnPopupDismissed() => Close();

	public void Target(ScmGraphItem? item, float top, float height) {
		_item = item;

		if (item is null) {
			_showAt = 0;
			_hideAt = _shown is null ? 0 : Environment.TickCount64 + HideDelay;
			Schedule();
			return;
		}

		_rowTop = top;
		_rowHeight = height;
		_hideAt = 0;
		Fetch(item.Commit);
		_showAt = _shown is null ? Environment.TickCount64 + (_graph is null ? HoverWidget.DelayMilliseconds : ShowDelay) : Environment.TickCount64;

		if (_shown is null || !Ready(item, _showAt)) Schedule();
		else Open(item);
	}

	private void Schedule() => Ui?.AddTickSignal(this, TickInterval);

	private static bool IsSynthetic(GitCommit commit) => commit.Id is ScmGraph.IncomingId or ScmGraph.OutgoingId;

	private void Fetch(GitCommit commit) {
		if (IsSynthetic(commit) || _stats.ContainsKey(commit.Id) || _root() is not { } root) return;

		ThreadPool.UnsafeQueueUserWorkItem(_ => _stats[commit.Id] = GitHistoryReader.ShortStat(root, commit), null);
	}

	private bool Ready(ScmGraphItem item, long now) => IsSynthetic(item.Commit) || _stats.ContainsKey(item.Commit.Id) || now >= _showAt + StatTimeout;

	public override void OnTick() {
		long now = Environment.TickCount64;

		if (_shown is not null && Win32.IsKeyDown(0x01) && !_over) {
			_item = null;
			Close();
		}

		if (_hideAt != 0 && now >= _hideAt && !_over && !_selecting) Close();

		if (_item is { } item && _showAt != 0 && now >= _showAt && Ready(item, now)) {
			_showAt = 0;

			if (_showing() && !Win32.IsKeyDown(0x01)) Open(item);
		}

		if (_shown is null && _showAt == 0) Ui?.RemoveTickSignal(this);
	}

	private void Open(ScmGraphItem item) {
		Damage();
		_shown = item;
		_showAt = 0;
		_hoveredHref = null;
		_selecting = false;
		Arrange(item);

		if (!IsPopup) MakePopup();

		Damage();
		Schedule();
	}

	private void Close() {
		_showAt = 0;
		_hideAt = 0;
		_over = false;
		_selecting = false;

		if (_shown is null) return;

		_shown = null;
		Damage();
		ClosePopup();
	}

	private void Damage() {
		if (Wide <= 0f) return;

		float bleed = (ShadowBlur + 2f) * Scale;
		Ui?.Repaint(PixelRect.Around(X - bleed, Y - bleed, Wide + (bleed * 2f), Tall + (bleed * 2f)));
	}

	#region Content

	public static string FromNow(long timestamp, long now) {
		long seconds = now - timestamp;

		if (seconds < -30) return "in " + Unit(-seconds);

		return seconds < 30 ? "now" : Unit(seconds) + " ago";
	}

	private static string Unit(long seconds) {
		(long size, string name) = seconds switch {
			< 60 => (1L, "second"),
			< 3600 => (60L, "minute"),
			< 86400 => (3600L, "hour"),
			< 604800 => (86400L, "day"),
			< 2592000 => (604800L, "week"),
			< 31536000 => (2592000L, "month"),
			_ => (31536000L, "year"),
		};
		long value = (long)Math.Floor((seconds / (double)size) + 0.5);
		return value == 1 ? $"1 {name}" : $"{value} {name}s";
	}

	private static string FormatDate(long timestamp) {
		DateTime date = DateTimeOffset.FromUnixTimeSeconds(timestamp).LocalDateTime;
		CultureInfo culture = CultureInfo.CurrentCulture;
		string day = culture.DateTimeFormat.MonthDayPattern.StartsWith('M') ? "MMMM d, yyyy" : "d MMMM yyyy";
		return date.ToString(day, culture) + " at " + date.ToString(culture.DateTimeFormat.ShortTimePattern, culture);
	}

	private static void AppendText(StringBuilder builder, ReadOnlySpan<char> text) {
		foreach (char character in text) {
			if (character is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '!' or '~' or '<' or '>') builder.Append('\\');

			builder.Append(character);
		}
	}

	private static void AppendPerson(StringBuilder builder, ReadOnlySpan<char> name, ReadOnlySpan<char> email) {
		builder.Append("$(account) ");

		if (email.Length > 0) builder.Append('[');

		builder.Append("**");
		AppendText(builder, name);
		builder.Append("**");

		if (email.Length > 0) builder.Append("](mailto:").Append(email).Append(')');
	}

	public static string Markdown(GitCommit commit, (string Owner, string Repository)? remote, long now) {
		StringBuilder builder = new();

		if (commit.Author.Length > 0) {
			AppendPerson(builder, commit.Author, commit.Email);

			if (commit.Timestamp > 0) builder.Append(", $(history) ").Append(FromNow(commit.Timestamp, now)).Append(" (").Append(FormatDate(commit.Timestamp)).Append(')');

			builder.Append("\n\n");
		}

		foreach (Match match in CoAuthor().Matches(commit.Message)) {
			AppendPerson(builder, match.Groups[1].ValueSpan, match.Groups[2].ValueSpan);
			builder.Append(" _(Co-author)_\n\n");
		}

		string message = commit.Message.Replace("![", "&#33;&#91;").ReplaceLineEndings("\n\n");

		if (remote is { } target) {
			message = Issue().Replace(message, match => {
				bool qualified = match.Groups[2].Success && match.Groups[3].Success;
				string owner = qualified ? match.Groups[2].Value : target.Owner;
				string repository = qualified ? match.Groups[3].Value : target.Repository;
				string number = match.Groups[5].Value;
				string label = qualified ? $"{owner}/{repository}#{number}" : "#" + number;
				return $"[{label}](https://github.com/{owner}/{repository}/issues/{number})";
			});
		}

		return builder.Append(message).Append("\n\n---\n\n").ToString();
	}

	[GeneratedRegex(@"^Co-authored-by:\s*(.+?)\s*<([^>]+)>\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
	private static partial Regex CoAuthor();

	[GeneratedRegex(@"(([A-Za-z0-9_.\-]+)\/([A-Za-z0-9_.\-]+))?(#|GH-)([1-9][0-9]*)($|\b)")]
	private static partial Regex Issue();

	private (string Owner, string Repository)? Remote() {
		if (_root() is not { } root) return null;

		if (_remoteRoot == root) return _remote;

		_remoteRoot = root;
		_remote = GitWorkspaceInfo.ReadRemote(root) is { } remote ? (remote.Owner, remote.Repository) : null;
		return _remote;
	}

	#endregion

	#region Layout

	private void Arrange(ScmGraphItem item) {
		if (Ui is null) return;

		float scale = Scale;
		float border = MathF.Max(1f, scale);
		float pointer = PointerSize * scale;
		float pad = PaddingX * scale;
		float viewWidth = Ui.GetViewportWidth();
		float viewHeight = Ui.GetViewportHeight();
		float wrap = MathF.Min(MaxWidth * scale, viewWidth - (pointer * 2f)) - (pad * 2f) - (border * 2f);
		IFontSet fonts = Ui.GetFonts();
		List<string> hrefs = [];

		_selection.Clear();
		_pills.Clear();
		_markdown = new HoverMarkdownLayout(fonts, scale, _selection) { FontSize = FontSize, LineHeight = LineHeight, BlockMargin = Margin, RuleMarginBottom = Margin };

		float y = PaddingTop * scale;
		float widest = 0f;

		if (IsSynthetic(item.Commit)) y = _markdown.Layout(HoverMarkdown.Parse(item.Commit.Message), pad, wrap, y, 0f, hrefs);
		else {
			(string Owner, string Repository)? remote = Remote();
			bool published = remote is not null && Published?.Invoke(item.Commit) != false;
			y = _markdown.Layout(HoverMarkdown.Parse(Markdown(item.Commit, remote, DateTimeOffset.UtcNow.ToUnixTimeSeconds())), pad, wrap, y, 0f, hrefs);

			if (_stats.TryGetValue(item.Commit.Id, out (int Files, int Insertions, int Deletions)? found) && found is { } stats) y = Rule(ArrangeStats(fonts, stats, pad, y, ref widest), scale, border);

			if (item.References.Length > 0) y = Rule(ArrangeReferences(fonts, item, pad, wrap, y, scale, ref widest), scale, border);

			string commands = $"[$(git-commit) {item.Commit.ShortId}]({ViewCommand})\u00A0[$(copy)]({CopyCommand})";

			if (published || _graph is not null) commands += "\u00A0\u00A0|\u00A0\u00A0";

			if (published) commands += $"[$(github) Open on GitHub]({RemoteCommand})";

			y = _markdown.Layout(HoverMarkdown.Parse(commands), pad, wrap, y, 0f, hrefs);
		}

		_cardWidth = MathF.Ceiling(MathF.Max(widest, _markdown.Widest) + pad + (border * 2f));
		_cardHeight = MathF.Min(MathF.Ceiling(y + (PaddingBottom * scale) + (border * 2f)), viewHeight);

		if (_graph is null) {
			_onLeft = false;
			_below = true;
			SetBounds(Math.Clamp(_anchorX, 0f, MathF.Max(0f, viewWidth - _cardWidth)), _rowTop >= _cardHeight ? _rowTop - _cardHeight : MathF.Min(_rowTop + _rowHeight, viewHeight - _cardHeight), _cardWidth, _cardHeight);
			return;
		}

		(float left, _) = _graph.GetAbsPos();
		float right = left + _graph.Wide;
		float centre = _rowTop + (_rowHeight / 2f);

		_onLeft = viewWidth - right < _cardWidth + pointer && left >= _cardWidth + pointer;
		_below = !_onLeft && viewWidth - right < _cardWidth + pointer;

		if (_below) {
			float belowX = Math.Clamp(left + (_graph.Wide / 2f) - (_cardWidth / 2f), 0f, MathF.Max(0f, viewWidth - _cardWidth));
			float belowY = _rowTop + _rowHeight + _cardHeight <= viewHeight ? _rowTop + _rowHeight : MathF.Max(0f, _rowTop - _cardHeight);
			SetBounds(belowX, belowY, _cardWidth, _cardHeight);
			return;
		}

		float top = Math.Clamp(centre - (_cardHeight / 2f), 0f, MathF.Max(0f, viewHeight - _cardHeight));
		_pointerY = centre - top;
		SetBounds(_onLeft ? left - _cardWidth - pointer : right, top, _cardWidth + pointer, _cardHeight);
	}

	private float Rule(float y, float scale, float border) {
		y += Margin * scale;
		_markdown!.Rules.Add(new HoverMarkdownLayout.RuleDraw(y));
		return y + border + (Margin * scale);
	}

	private float ArrangeStats(IFontSet fonts, (int Files, int Insertions, int Deletions) stats, float x, float y, ref float widest) {
		ITextFont font = fonts.GetUi(FontSize);
		float line = MathF.Round(LineHeight * Scale);
		float top = y + ((line - font.GetLineHeight()) / 2f);
		bool joined = false;

		void Add(string text, Color color) {
			_selection.Add(new TextRun(x, top, text, font, color, joined));
			x += font.Measure(text);
			joined = true;
		}

		Add(stats.Files == 1 ? "1 file changed" : $"{stats.Files} files changed", Theme.EditorHoverForeground);

		if (stats.Insertions > 0) {
			Add(",\u00A0", Theme.EditorHoverForeground);
			Add(stats.Insertions == 1 ? "1 insertion(+)" : $"{stats.Insertions} insertions(+)", Theme.GraphHoverAdditionsForeground);
		}

		if (stats.Deletions > 0) {
			Add(",\u00A0", Theme.EditorHoverForeground);
			Add(stats.Deletions == 1 ? "1 deletion(-)" : $"{stats.Deletions} deletions(-)", Theme.GraphHoverDeletionsForeground);
		}

		widest = MathF.Max(widest, x);
		return y + line;
	}

	private float ArrangeReferences(IFontSet fonts, ScmGraphItem item, float left, float wrap, float y, float scale, ref float widest) {
		ITextFont font = fonts.GetUi(FontSize);
		float line = MathF.Round(LineHeight * scale);
		float space = font.Measure("\u00A0");
		float x = left;

		foreach (ScmGraphReference reference in item.References) {
			Codicon icon = ScmGraphView.IconOf(reference.Ref.Kind);
			float iconSize = (icon == Codicon.GitBranch ? 12f : 14f) * scale;
			float width = (space * 4f) + iconSize + font.Measure(reference.Ref.Name);

			if (x > left && x + width > left + wrap) {
				x = left;
				y += line + (PillGap * scale);
			}

			_pills.Add(new Pill(x, y, width, line, icon, iconSize, reference.Ref.Name, x + (space * 2f) + iconSize, reference.Color ?? Theme.BadgeBackground, reference.Color is null ? Theme.Foreground : Theme.PanelBackground));
			x += width;
			widest = MathF.Max(widest, x);
			x += PillGap * scale;
		}

		return y + line;
	}

	#endregion

	#region Painting

	private float CardOffset => _onLeft || _below ? 0f : PointerSize * Scale;

	public override void Paint(IPainter painter) {
		if (_markdown is not { } markdown) return;

		float scale = Scale;
		float border = MathF.Max(1f, scale);
		float radius = Radius * scale;
		float blur = ShadowBlur * scale;
		float cardX = ScreenX + CardOffset;

		for (int step = ShadowSteps; step >= 1; step--) {
			float spread = blur * step / ShadowSteps;
			painter.FillRoundedRectangle(cardX - spread, ScreenY - spread, _cardWidth + (spread * 2f), _cardHeight + (spread * 2f), radius + spread, Theme.HoverShadow.Transparency(1f / ShadowSteps));
		}

		painter.FillRoundedRectangle(cardX, ScreenY, _cardWidth, _cardHeight, radius, Theme.EditorHoverBackground);
		painter.StrokeRoundedRectangle(cardX, ScreenY, _cardWidth, _cardHeight, radius, border, Theme.EditorHoverBorder);

		if (!_below) PaintPointer(painter, cardX, scale, border);

		float originX = cardX + border;
		float originY = ScreenY + border;

		painter.PushClip(originX, originY, _cardWidth - (border * 2f), _cardHeight - (border * 2f));

		foreach (HoverMarkdownLayout.BoxDraw box in markdown.Boxes) painter.FillRoundedRectangle(originX + box.X, originY + box.Y, box.Width, box.Height, box.Radius, box.Color);

		_selection.Paint(painter, originX, originY, ScreenY, ScreenY + Tall, HasFocus);

		foreach (HoverMarkdownLayout.LinkText link in markdown.LinkTexts) painter.DrawText(link.Font, link.Text, originX + link.X, originY + link.Y + link.Font.GetBaseline(), link.Href == _hoveredHref ? Theme.TextLinkActiveForeground : Theme.TextLinkForeground);

		foreach (HoverMarkdownLayout.IconDraw icon in markdown.Icons) painter.DrawIcon(icon.Icon, originX + icon.X + (icon.Size / 2f), originY + icon.Y + (icon.Size / 2f), icon.Size, icon.Href is not null && icon.Href == _hoveredHref ? Theme.TextLinkActiveForeground : icon.Color);

		foreach (HoverMarkdownLayout.RuleDraw rule in markdown.Rules) painter.FillRectangle(originX, originY + rule.Y, _cardWidth - (border * 2f), border, Theme.EditorHoverBorder.Transparency(0.5f));

		ITextFont font = painter.GetUi(FontSize);

		foreach (Pill pill in _pills) {
			painter.FillRoundedRectangle(originX + pill.X, originY + pill.Y, pill.Width, pill.Height, MathF.Min(PillRadius * scale, pill.Height / 2f), pill.Background);
			painter.DrawIcon(pill.Icon, originX + pill.TextX - (font.Measure("\u00A0") + (pill.IconSize / 2f)), originY + pill.Y + (pill.Height / 2f), pill.IconSize, pill.Foreground);
			painter.DrawText(font, pill.Name, originX + pill.TextX, originY + pill.Y + ((pill.Height - font.GetLineHeight()) / 2f) + font.GetBaseline(), pill.Foreground);
		}

		painter.PopClip();
	}

	private void PaintPointer(IPainter painter, float cardX, float scale, float border) {
		float size = PointerSize * scale;
		float edge = _onLeft ? cardX + _cardWidth - border : cardX + border;
		float tip = _onLeft ? edge + size : edge - size;
		float y = ScreenY + Math.Clamp(_pointerY, size * 2f, MathF.Max(size * 2f, _cardHeight - (size * 2f)));
		Span<Vector2> points = [new(edge, y - size), new(tip, y), new(edge, y + size)];

		painter.FillTriangle(edge, y - size, tip, y, edge, y + size, Theme.EditorHoverBackground);
		painter.StrokePolyline(points, border, Theme.EditorHoverBorder);
	}

	#endregion

	#region Input

	private (float X, float Y) Content(float x, float y) {
		float border = MathF.Max(1f, Scale);
		return (x - CardOffset - border, y - border);
	}

	private string? HrefAt(float x, float y) {
		if (_markdown is null) return null;

		foreach (HoverMarkdownLayout.LinkBox link in _markdown.Links)
			if (x >= link.X && x < link.X + link.Width && y >= link.Y && y < link.Y + link.Height) return link.Href;

		return null;
	}

	public override void OnCursorEntered() {
		_over = true;
		_hideAt = 0;
	}

	public override void OnCursorExited() {
		_over = false;
		_hideAt = Environment.TickCount64 + HideDelay;

		if (_hoveredHref is null) return;

		_hoveredHref = null;
		Repaint();
	}

	public override void OnCursorMoved(float x, float y) {
		(float cx, float cy) = Content(x, y);

		if (_selecting) {
			_selection.Extend(cx, cy);
			Repaint();
			return;
		}

		string? href = HrefAt(cx, cy);
		Cursor = href is not null ? CursorCode.Hand : _selection.OverText(cx, cy) ? CursorCode.IBeam : CursorCode.Arrow;

		if (href == _hoveredHref) return;

		_hoveredHref = href;
		Repaint();
	}

	public override bool OnMousePressed(MouseButton button, float x, float y) {
		if (button != MouseButton.Left || _shown is not { } item) return true;

		(float cx, float cy) = Content(x, y);

		if (HrefAt(cx, cy) is { } href) {
			Follow(href, item.Commit);
			return true;
		}

		RequestFocus();
		_selecting = true;
		_selection.Begin(cx, cy, (Ui?.GetModifiers() & KeyModifiers.Shift) != 0);
		Ui?.SetMouseCapture(this);
		Repaint();
		return true;
	}

	public override bool OnMouseReleased(MouseButton button, float x, float y) {
		if (!_selecting) return true;

		_selecting = false;
		Ui?.SetMouseCapture(null);
		return true;
	}

	public override void OnMouseCaptureLost() => _selecting = false;

	public override bool OnKeyCodePressed(uint key, KeyModifiers modifiers) {
		if (key == VirtualKey.C && (modifiers & KeyModifiers.Control) != 0 && _selection.HasSelection) {
			Clipboard.SetText(_selection.SelectedText());
			return true;
		}

		if (key != VirtualKey.Escape) return false;

		Close();
		return true;
	}

	private void Follow(string href, GitCommit commit) {
		switch (href) {
			case ViewCommand:
				Close();
				_open(commit);
				return;

			case CopyCommand:
				Clipboard.SetText(commit.Id);
				return;

			case RemoteCommand:
				if (Remote() is { } remote) Launch($"https://github.com/{remote.Owner}/{remote.Repository}/commit/{commit.Id}");

				return;

			default:
				if (Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) && uri.Scheme is ("http" or "https" or "mailto")) Launch(uri.AbsoluteUri);

				return;
		}
	}

	internal static void Launch(string target) {
		try {
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
		}
		catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException) {
		}
	}

	#endregion
}
