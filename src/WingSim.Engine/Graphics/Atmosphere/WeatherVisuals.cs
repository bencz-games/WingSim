using Microsoft.Xna.Framework;
using WingSim.Environment.Celestial;
using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Atmosphere;

/// <summary>
/// Hands the weather snapshot to the frame's lighting, after <see cref="SkyLighting.Update"/>:
/// <list type="bullet">
/// <item>the haze visibility for the sky model (<see cref="SkyLighting.VisibilityM"/>: the colour-calibrated
/// aerosol path owns the aerial perspective; the weather only says how far one sees);</item>
/// <item>the fog and precipitation for CPU consumers (light sprites), and the direct sun dimmed by fog
/// above the camera (shadows fade in fog).</item>
/// </list>
/// The light under the clouds (the ambient radiances, the diffuse illuminance at the camera, the environment) is the
/// cloud column transport's (<see cref="Clouds.CloudColumn"/>, N1 §3.2), not a blend towards a standard overcast sky.
/// </summary>
public static class WeatherVisuals
{
    /// <summary>
    /// Visibility at sea level (m, Koschmieder 3.912/β as <see cref="SkyLighting.VisibilityM"/> expects) of the
    /// medium's haze: its station extinction brought to sea level with the sky model's aerosol scale height.
    /// </summary>
    public static double SkyVisibility(AtmosphericMedium medium)
    {
        ArgumentNullException.ThrowIfNull(medium);
        double seaLevel = medium.HazeExtinction * Math.Exp(medium.StationElevation / AtmosphericScattering.MieHeight);
        return seaLevel > 1e-9 ? Environment.Atmosphere.Visibility.KoschmiederOpticalDepth / seaLevel : AtmosphericScattering.DefaultVisibility;
    }

    /// <summary>
    /// Applies the weather to <paramref name="ctx"/> (call after the sky lighting of this frame). Returns the
    /// direct sun above the weather (lux · PreExposure), for the medium pass, which attenuates it itself.
    /// </summary>
    public static Vector3 Apply(RenderContext ctx, WeatherSnapshot weather)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(weather);
        var medium = weather.Medium;
        ctx.Medium = medium.Fog is null && medium.Precipitation is null ? null : medium;
        var sun = ctx.SunColor;
        if (medium.Fog is { } fog)
        {
            // Vertical optical depth of the fog above the camera's altitude (or the ground), along the sun.
            double from = Math.Max(ctx.CameraAltitude, fog.GroundMsl + 1);
            double up = fog.TopMsl + 4 * fog.ScaleHeight - from;
            if (up > 0)
            {
                double sinSun = Math.Max(ctx.SunDirection.Y, 0.03);
                double tau = fog.OpticalDepth(from, from + up, up) / sinSun;
                ctx.SunColor = sun * (float)Math.Exp(-tau);
            }
        }
        return sun;
    }
}
