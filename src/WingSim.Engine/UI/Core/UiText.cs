using System.Globalization;

namespace WingSim.Engine.UI.Core;

/// <summary>
/// Allocation-free number and text formatting for the UI: results live in a ring of scratch buffers and are
/// valid until the ring wraps (a few hundred formats later), i.e. for the widget call that consumes them.
/// </summary>
public sealed class UiText
{
    private const int RingSize = 64 * 1024;
    private readonly char[] _ring = new char[RingSize];
    private int _head;

    private Span<char> Reserve(int length)
    {
        if (_head + length > RingSize)
            _head = 0;
        var s = _ring.AsSpan(_head, length);
        _head += length;
        return s;
    }

    /// <summary>Called once per frame; nothing needs to survive frames.</summary>
    public void BeginFrame() => _head = 0;

    /// <summary>A number with a .NET format (invariant culture), optionally followed by a unit.</summary>
    public ReadOnlySpan<char> Number(double value, string format, ReadOnlySpan<char> unit = default)
    {
        var s = Reserve(32 + unit.Length + 1);
        if (!value.TryFormat(s, out int n, format, CultureInfo.InvariantCulture))
        {
            s[0] = '#';
            n = 1;
        }
        // "-0" → "0"
        if (n >= 2 && s[0] == '-' && IsZero(s[1..n]))
        {
            s[1..n].CopyTo(s);
            n--;
        }
        if (unit.Length > 0)
        {
            s[n++] = ' '; // thin space between value and unit
            unit.CopyTo(s[n..]);
            n += unit.Length;
        }
        return s[..n];
    }

    private static bool IsZero(ReadOnlySpan<char> digits)
    {
        foreach (char c in digits)
        {
            if (c is not ('0' or '.'))
                return false;
        }
        return true;
    }

    /// <summary>Concatenation of up to four parts.</summary>
    public ReadOnlySpan<char> Concat(ReadOnlySpan<char> a, ReadOnlySpan<char> b, ReadOnlySpan<char> c = default, ReadOnlySpan<char> d = default)
    {
        var s = Reserve(a.Length + b.Length + c.Length + d.Length);
        a.CopyTo(s);
        b.CopyTo(s[a.Length..]);
        c.CopyTo(s[(a.Length + b.Length)..]);
        d.CopyTo(s[(a.Length + b.Length + c.Length)..]);
        return s;
    }

    /// <summary>hh:mm of a time of day.</summary>
    public ReadOnlySpan<char> Clock(TimeSpan t)
    {
        var s = Reserve(5);
        int h = t.Hours, m = t.Minutes;
        s[0] = (char)('0' + h / 10);
        s[1] = (char)('0' + h % 10);
        s[2] = ':';
        s[3] = (char)('0' + m / 10);
        s[4] = (char)('0' + m % 10);
        return s;
    }

    /// <summary>A date and time with a .NET format.</summary>
    public ReadOnlySpan<char> Date(DateTime t, string format)
    {
        var s = Reserve(48);
        return t.TryFormat(s, out int n, format, CultureInfo.InvariantCulture) ? s[..n] : "".AsSpan();
    }

    /// <summary>Upper-case copy (captions).</summary>
    public ReadOnlySpan<char> Upper(ReadOnlySpan<char> text)
    {
        var s = Reserve(text.Length);
        text.ToUpperInvariant(s);
        return s;
    }
}

/// <summary>An editable line of text owned by a screen (search boxes, numeric fields).</summary>
public sealed class TextBuffer(int capacity = 64)
{
    private readonly char[] _chars = new char[capacity];

    public int Length { get; private set; }
    public int Caret { get; set; }

    /// <summary>Incremented on every edit (callers react to changes without comparing strings).</summary>
    public int Version { get; private set; }

    public ReadOnlySpan<char> Span => _chars.AsSpan(0, Length);

    public override string ToString() => new(_chars, 0, Length);

    public void Set(ReadOnlySpan<char> text)
    {
        Length = Math.Min(text.Length, _chars.Length);
        text[..Length].CopyTo(_chars);
        Caret = Length;
        Version++;
    }

    public void Clear() => Set([]);

    public void Insert(char c)
    {
        if (Length >= _chars.Length || char.IsControl(c))
            return;
        Array.Copy(_chars, Caret, _chars, Caret + 1, Length - Caret);
        _chars[Caret++] = c;
        Length++;
        Version++;
    }

    public void Backspace()
    {
        if (Caret == 0)
            return;
        Array.Copy(_chars, Caret, _chars, Caret - 1, Length - Caret);
        Caret--;
        Length--;
        Version++;
    }

    public void Delete()
    {
        if (Caret >= Length)
            return;
        Array.Copy(_chars, Caret + 1, _chars, Caret, Length - Caret - 1);
        Length--;
        Version++;
    }
}
