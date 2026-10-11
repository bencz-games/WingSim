using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Atmosphere;

/// <summary>
/// Hands the weather's medium to the frame: the haze extinction drives the aerial perspective of every lit
/// shader (<c>FogDensity</c>/<c>FogHeight</c> of Common.fxh, the path the colour calibration owns: the
/// weather only sets its visibility), and the fog/precipitation is published for CPU consumers (light
/// sprites). Call after <see cref="SkyLighting.Update"/> each frame.
/// </summary>
public static class WeatherVisuals
{
    /// <summary>
    /// Applies <paramref name="medium"/> to <paramref name="ctx"/>. Inside or under fog the direct sun that
    /// reaches the camera's level is attenuated (shadows fade in fog, as they do); the unattenuated sun is
    /// returned for the medium pass, which attenuates it per sample itself.
    /// </summary>
    public static Microsoft.Xna.Framework.Vector3 Apply(RenderContext ctx, AtmosphericMedium medium)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(medium);
        // The shaders model haze as FogDensity · exp(−h/FogHeight) from sea level; the weather gives it at
        // the station with its own scale height.
        double h = medium.HazeScaleHeight;
        ctx.FogHeight = (float)h;
        ctx.FogDensity = (float)(medium.HazeExtinction * Math.Exp(medium.StationElevation / h));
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
