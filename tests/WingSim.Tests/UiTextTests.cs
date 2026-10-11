using WingSim.Engine.UI.Core;

namespace WingSim.Tests;

/// <summary>The UI formats every number and date each frame: it must be right and allocation free.</summary>
public class UiTextTests
{
    [Theory]
    [InlineData(12.0, "0", "kt", "12 kt")]
    [InlineData(-0.2, "0", "", "0")]
    [InlineData(12345.6, "#,0", "kg", "12,346 kg")]
    [InlineData(7.0, "000", "°", "007 °")]
    [InlineData(-3.0, "+0;−0;0", "", "−3")]
    [InlineData(29.921, "0.00", "inHg", "29.92 inHg")]
    public void NumbersFormatInvariant(double value, string format, string unit, string expected) =>
        Assert.Equal(expected, new UiText().Number(value, format, unit).ToString());

    [Fact]
    public void FormattingAllocatesNothing()
    {
        var text = new UiText();
        var date = new DateTime(2026, 10, 10, 15, 37, 0, DateTimeKind.Utc);
        string[] formats = ["0", "0.0", "0.00", "#,0", "000", "+0;−0;0", "+0.#;−0.#;±0", "+0.00;-0.00"];
        long bytes = AllocationAssert.SteadyState(() =>
        {
            text.BeginFrame();
            for (int i = 0; i < 50; i++)
            {
                foreach (string f in formats)
                    _ = text.Number(i * 1.37 - 20, f, "kt");
                _ = text.Date(date, "ddd d MMM yyyy");
                _ = text.Date(date, "dddd, d MMMM yyyy");
                _ = text.Date(date, "HH:mm");
                _ = text.Clock(date.TimeOfDay);
                _ = text.Concat("a", "b", "c", "d");
                _ = text.Upper("Your flight");
            }
        });
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void TextBufferEditsAtTheCaret()
    {
        var b = new TextBuffer(8);
        foreach (char c in "XWSF")
            b.Insert(c);
        b.Caret = 2;
        b.Backspace();
        b.Insert('Z');
        Assert.Equal("XZSF", b.ToString());
        b.Caret = 0;
        b.Delete();
        Assert.Equal("ZSF", b.ToString());
        b.Set("123456789");
        Assert.Equal(8, b.Length);
    }
}
