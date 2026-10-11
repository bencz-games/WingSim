namespace WingSim.Engine.UI.Text;

/// <summary>The four faces of the UI font set; the value is also the atlas channel (R, G, B, A).</summary>
public enum FontFace
{
    Regular = 0,
    SemiBold = 1,
    Bold = 2,
    Icons = 3,
}

/// <summary>One glyph: pen advance and quad in em units (y down from the baseline), atlas rectangle in texels.</summary>
public readonly record struct SdfGlyph(float Advance, float X0, float Y0, float X1, float Y1, short U, short V, short W, short H)
{
    public bool HasQuad => W > 0 && H > 0;
}

/// <summary>
/// Metrics and glyph lookup of one face of the SDF atlas. Layout measures in em units; callers multiply by the
/// font size in pixels. Lookups are array indexing (two-level page table), kerning a dictionary probe: text
/// layout allocates nothing.
/// </summary>
public sealed class SdfFont
{
    private readonly SdfGlyph[] _glyphs;
    private readonly short[]?[] _pages = new short[]?[0x110];
    private readonly Dictionary<int, float> _kerning;
    private readonly int _fallback;

    internal SdfFont(FontFace face, float ascent, float descent, float lineGap, float capHeight,
        IReadOnlyList<(int Codepoint, SdfGlyph Glyph)> glyphs, Dictionary<int, float> kerning)
    {
        Face = face;
        Ascent = ascent;
        Descent = descent;
        LineGap = lineGap;
        CapHeight = capHeight;
        _glyphs = new SdfGlyph[glyphs.Count];
        for (int i = 0; i < glyphs.Count; i++)
        {
            var (cp, g) = glyphs[i];
            _glyphs[i] = g;
            int page = cp >> 8;
            if (page >= _pages.Length)
                continue;
            var p = _pages[page] ??= CreatePage();
            p[cp & 0xFF] = (short)i;
        }
        _kerning = kerning;
        _fallback = Index('?');
        if (_fallback < 0)
            _fallback = 0;
    }

    private static short[] CreatePage()
    {
        var p = new short[256];
        Array.Fill(p, (short)-1);
        return p;
    }

    public FontFace Face { get; }

    /// <summary>Ascender above the baseline, em.</summary>
    public float Ascent { get; }

    /// <summary>Descender below the baseline (positive), em.</summary>
    public float Descent { get; }

    public float LineGap { get; }

    /// <summary>Height of capital letters, em (vertical centring of labels).</summary>
    public float CapHeight { get; }

    /// <summary>Recommended line height, em.</summary>
    public float LineHeight => Ascent + Descent + LineGap;

    /// <summary>Glyph index of a code point, −1 if the face lacks it.</summary>
    public int Index(int codepoint)
    {
        int page = codepoint >> 8;
        if ((uint)page >= (uint)_pages.Length || _pages[page] is not { } p)
            return -1;
        return p[codepoint & 0xFF];
    }

    /// <summary>Glyph index with the '?' fallback.</summary>
    public int IndexOrFallback(int codepoint)
    {
        int i = Index(codepoint);
        return i >= 0 ? i : _fallback;
    }

    public ref readonly SdfGlyph Glyph(int index) => ref _glyphs[index];

    /// <summary>Kerning between two glyph indices, em.</summary>
    public float Kerning(int left, int right) =>
        left >= 0 && _kerning.Count > 0 && _kerning.TryGetValue((left << 16) | right, out float k) ? k : 0f;

    /// <summary>Advance width of a single line of text, em.</summary>
    public float Measure(ReadOnlySpan<char> text)
    {
        float x = 0, best = 0;
        int previous = -1;
        foreach (char c in text)
        {
            if (c == '\n')
            {
                best = Math.Max(best, x);
                x = 0;
                previous = -1;
                continue;
            }
            int g = IndexOrFallback(c);
            x += Kerning(previous, g) + _glyphs[g].Advance;
            previous = g;
        }
        return Math.Max(best, x);
    }
}
