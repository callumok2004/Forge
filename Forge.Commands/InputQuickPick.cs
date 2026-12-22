using Forge.Common.Render;
using Forge.Common.UI;

namespace Forge.Commands;

public sealed class InputQuickPick(string placeholder, string prompt, string value, Action<string?> accepted) : IQuickPickProvider
{
	private readonly string _initial = value;
	private string _text = value;

	public string GetPlaceholder() => placeholder;

	public string GetEmptyMessage() => prompt.Length == 0 ? "Press 'Enter' to confirm your input or 'Escape' to cancel" : $"{prompt} (Press 'Enter' to confirm or 'Escape' to cancel)";

	public string GetInitialText() => _initial;

	public bool AcceptsText() => true;

	public int GetCount() => 0;

	public void Filter(ReadOnlySpan<char> query) => _text = new string(query);

	public void PaintItem(IPainter painter, int index, float left, float top, float width, float height, bool selected) { }

	public void Accept(int index) => accepted(_text);

	public void Cancel() => accepted(null);
}
