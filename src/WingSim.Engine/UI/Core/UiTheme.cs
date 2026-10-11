using Microsoft.Xna.Framework;
using WingSim.Engine.UI.Text;

namespace WingSim.Engine.UI.Core;

/// <summary>
/// Visual language of the menus: dark translucent glass over the live scene, one blue accent, Inter at a small
/// set of sizes. Sizes are design units (1/900 of the screen height at UI scale 1).
/// </summary>
public static class UiTheme
{
    // ---- Colours ----------------------------------------------------------------------------------------
    public static readonly Color GlassTint = new(9, 14, 24);
    public const float GlassAmount = 0.74f;
    public static readonly Color GlassTintDeep = new(6, 9, 16);
    public const float GlassAmountDeep = 0.86f;

    public static readonly Color PanelBorder = new(255, 255, 255, 22);
    public static readonly Color Divider = new(255, 255, 255, 18);
    public static readonly Color Surface = new(255, 255, 255, 10);
    public static readonly Color SurfaceHover = new(255, 255, 255, 22);
    public static readonly Color SurfacePressed = new(255, 255, 255, 30);
    public static readonly Color Field = new(0, 0, 0, 70);
    public static readonly Color FieldBorder = new(255, 255, 255, 30);

    public static readonly Color Accent = new(64, 150, 255);
    public static readonly Color AccentBright = new(110, 182, 255);
    public static readonly Color AccentDeep = new(34, 104, 230);
    public static readonly Color AccentSoft = new(64, 150, 255, 46);
    public static readonly Color Success = new(56, 211, 140);
    public static readonly Color Warning = new(255, 184, 64);
    public static readonly Color Danger = new(255, 92, 92);

    public static readonly Color Text = new(240, 244, 250);
    public static readonly Color TextSecondary = new(170, 182, 200);
    public static readonly Color TextMuted = new(112, 124, 144);
    public static readonly Color TextOnAccent = new(255, 255, 255);
    public static readonly Color Shadow = new(0, 0, 0, 110);
    public static readonly Color Scrim = new(2, 4, 8, 150);

    // ---- Type scale ---------------------------------------------------------------------------------------
    public const float Display = 34;
    public const float Title = 24;
    public const float Heading = 17;
    public const float Body = 14.5f;
    public const float Small = 12.5f;
    public const float Caption = 11f;

    /// <summary>Letter spacing of all-caps captions, em.</summary>
    public const float CaptionTracking = 0.09f;

    public const FontFace Regular = FontFace.Regular;
    public const FontFace Medium = FontFace.SemiBold;
    public const FontFace Strong = FontFace.Bold;

    // ---- Geometry ---------------------------------------------------------------------------------------
    public const float PanelRadius = 14;
    public const float ControlRadius = 8;
    public const float ControlHeight = 38;
    public const float RowHeight = 44;
    public const float Gap = 10;
    public const float Padding = 22;

    /// <summary>Colour with its alpha multiplied by <paramref name="a"/>.</summary>
    public static Color Fade(Color c, float a) => new(c.R, c.G, c.B, (byte)Math.Clamp(c.A * a + 0.5f, 0, 255));

    /// <summary>Linear blend of two colours (alpha included).</summary>
    public static Color Mix(Color a, Color b, float t) => Color.Lerp(a, b, Math.Clamp(t, 0, 1));
}
