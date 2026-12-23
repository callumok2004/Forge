using System.Buffers;

using Forge.Common.Render;

using DWrite = Vortice.DirectWrite;

namespace Forge.Render;

internal sealed class Ligatures(DWrite.IDWriteTextAnalyzer analyzer, DWrite.IDWriteFontFace face)
{
	private const int CacheLimit = 1024;
	private const int LongestSequence = 32;

	private static readonly SearchValues<char> Symbols = SearchValues.Create("!#$%&*+-./:;<=>?@\\^_|~[](){}");

	private readonly Dictionary<string, ushort[]?> _shaped = [];

	public static int NextSequence(ReadOnlySpan<char> text, int from, out int length) {
		length = 0;

		while (from < text.Length) {
			int start = text[from..].IndexOfAny(Symbols);

			if (start < 0) return -1;

			start += from;
			int count = text[start..].IndexOfAnyExcept(Symbols);
			length = count < 0 ? text.Length - start : count;

			if (length > 1) return start;

			from = start + length;
		}

		return -1;
	}

	public ReadOnlySpan<ushort> Shape(ReadOnlySpan<char> sequence) {
		if (sequence.Length > LongestSequence) return default;

		Dictionary<string, ushort[]?>.AlternateLookup<ReadOnlySpan<char>> lookup = _shaped.GetAlternateLookup<ReadOnlySpan<char>>();

		if (lookup.TryGetValue(sequence, out ushort[]? glyphs)) return glyphs;

		if (_shaped.Count >= CacheLimit) _shaped.Clear();

		string text = sequence.ToString();
		glyphs = ShapeCore(text);
		_shaped[text] = glyphs;
		return glyphs;
	}

	private ushort[]? ShapeCore(string text) {
		uint capacity = (uint)((text.Length * 3 / 2) + 16);
		ushort[] glyphs = new ushort[capacity];

		try {
			analyzer.GetGlyphs(text, (uint)text.Length, face, false, false, default, null!, null!, null, null!, 0, capacity, new ushort[text.Length], new DWrite.ShapingTextProperties[text.Length], glyphs, new DWrite.ShapingGlyphProperties[capacity], out uint count);
			return count == text.Length ? glyphs[..text.Length] : null;
		}
		catch (Exception exception) when (exception is SharpGen.Runtime.SharpGenException or ArgumentException) {
			return null;
		}
	}
}
