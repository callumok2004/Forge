namespace Forge.UI.Controls;

public sealed class InputHistory
{
	public const int Limit = 100;

	public List<string> Items { get; set; } = [];

	private string? _browsed;

	private int IndexOf(ReadOnlySpan<char> value) {
		for (int i = Items.Count - 1; i >= 0; i--) {
			if (value.SequenceEqual(Items[i])) return i;
		}

		return -1;
	}

	public void Add(ReadOnlySpan<char> value) {
		if (value.IsEmpty) return;

		int existing = IndexOf(value);

		if (existing >= 0 && existing == Items.Count - 1) return;

		string text = existing >= 0 ? Items[existing] : value.ToString();

		if (existing >= 0) Items.RemoveAt(existing);

		Items.Add(text);

		if (Items.Count > Limit) Items.RemoveRange(0, Items.Count - Limit);
	}

	private int Locate(ReadOnlySpan<char> current) {
		if (current.IsEmpty) return Items.Count;

		if (_browsed is not null && current.SequenceEqual(_browsed) && IndexOf(current) is >= 0 and int index) return index;

		Add(current);
		return Items.Count - 1;
	}

	public string? Previous(ReadOnlySpan<char> current) {
		int index = Locate(current);
		return index > 0 ? _browsed = Items[index - 1] : null;
	}

	public string Next(ReadOnlySpan<char> current) {
		int index = Locate(current);
		return index + 1 < Items.Count ? _browsed = Items[index + 1] : string.Empty;
	}
}
