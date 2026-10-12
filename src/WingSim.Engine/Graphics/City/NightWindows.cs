using Microsoft.Xna.Framework;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.City;

/// <summary>
/// Share of lit windows by local time and occupancy class (City.fx <c>CityLights</c>). Residential follows the
/// shape of measured household lighting load profiles — low overnight (4–5 %), a morning shoulder (6–8 h), low by
/// day, the evening peak of 19–22 h with about 38 % of the windows visibly lit (curtains and unlit rooms take the rest;
/// counts of lit windows in night photographs of residential blocks give 25–45 %), falling after 23 h (the residential
/// lighting curves of EN 15193 and of household metering studies such as the UK Household Electricity Survey,
/// 2012); offices and shops are lit through working hours (≈ 60–65 %), a cleaning and late-work tail until 22 h and
/// a security floor of ≈ 6 % at night; industrial and civic buildings keep a flatter 8–35 %. A lit window is
/// <see cref="ApronFloodlighting.WindowLuminance"/> (25 cd/m², the airport facades' value) in offices and shops, half of it in homes (curtains and blinds; City.fx): interior lights are
/// left on by day too, where a sunlit facade outshines them by two orders of magnitude, so nothing switches.
/// </summary>
public static class NightWindows
{
    private static readonly (double Hour, double Residential, double Commercial, double Other)[] Table =
    [
        (0, 0.12, 0.06, 0.08), (1, 0.08, 0.06, 0.08), (2, 0.05, 0.05, 0.07), (4, 0.04, 0.05, 0.07), (5, 0.07, 0.06, 0.08),
        (6, 0.16, 0.10, 0.12), (7, 0.20, 0.30, 0.25), (8, 0.10, 0.60, 0.35), (12, 0.06, 0.65, 0.35), (17, 0.12, 0.62, 0.35),
        (18, 0.26, 0.45, 0.25), (19, 0.34, 0.28, 0.16), (20, 0.38, 0.18, 0.12), (21, 0.38, 0.12, 0.10), (22, 0.30, 0.08, 0.09),
        (23, 0.20, 0.07, 0.08), (24, 0.12, 0.06, 0.08),
    ];

    /// <summary>Lit share of the windows of an occupancy class (0 residential, 1 commercial, 2 other) at a local hour.</summary>
    public static double LitShare(int occupancy, double localHour)
    {
        double h = localHour - 24 * Math.Floor(localHour / 24);
        for (int i = 1; i < Table.Length; i++)
        {
            if (h > Table[i].Hour)
                continue;
            var a = Table[i - 1];
            var b = Table[i];
            double t = (h - a.Hour) / (b.Hour - a.Hour);
            double va = occupancy == 0 ? a.Residential : occupancy == 1 ? a.Commercial : a.Other;
            double vb = occupancy == 0 ? b.Residential : occupancy == 1 ? b.Commercial : b.Other;
            return va + (vb - va) * t;
        }
        return Table[0].Residential;
    }

    /// <summary>City.fx <c>CityLights</c>: lit shares of the three classes and the lit-window luminance (cd/m²).</summary>
    public static Vector4 Uniform(double localHour, double sunElevation)
    {
        _ = sunElevation; // interiors are lit by day too (see the class remarks); kept for a later daylight-dimming model
        return new Vector4((float)LitShare(0, localHour), (float)LitShare(1, localHour), (float)LitShare(2, localHour), (float)ApronFloodlighting.WindowLuminance);
    }
}
