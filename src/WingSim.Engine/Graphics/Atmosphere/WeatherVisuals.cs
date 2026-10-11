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
/// above the camera (shadows fade in fog);</item>
/// <item>the sky's response to cloud cover: the overcast part of the dome (<see cref="RenderContext.Overcast"/>)
/// and the ambient radiances, so light under a deck is grey and dim instead of clear-sky blue.</item>
/// </list>
/// </summary>
public static class WeatherVisuals
{
    /// <summary>Asymmetry of cloud droplets for the diffuse transmission of a layer.</summary>
    private const double CloudAsymmetry = 0.85;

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
        ApplyCloudCover(ctx, weather.Clouds);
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

    /// <summary>
    /// Cover and diffuse transmission of the cloud layers above the camera. A layer of optical depth τ (mean
    /// over its cells, σ_max·thickness·0.6) transmits T = 1/(1 + 0.75·τ·(1 − g)) of the light diffusely (two-
    /// stream, g ≈ 0.85; ≈ 0.25 for a 1 km stratocumulus deck, ≈ 0.05 under a cumulonimbus); its cells hide
    /// a share c of the dome, the thin ones only partly. The overcast part of the sky is a CIE overcast
    /// distribution whose illuminance is the clear-sky global illuminance times the transmission.
    /// </summary>
    public static void ApplyCloudCover(RenderContext ctx, CloudLayers? clouds)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        double clearSky = 1, transmission = 1;
        if (clouds is not null)
        {
            foreach (var l in clouds.Volumetric)
            {
                if (l.TopMsl < ctx.CameraAltitude)
                    continue; // below: it is the ground's business (cloud shadow), not the sky's
                double tau = CloudLayers.Profile(l.Type).SigmaMax * l.Thickness * 0.6;
                double t = 1 / (1 + 0.75 * tau * (1 - CloudAsymmetry));
                double opaque = l.Coverage * Math.Min(1, tau / 5);
                clearSky *= 1 - opaque;
                transmission *= 1 - l.Coverage + l.Coverage * t;
            }
            if (clouds.Cirrus is { } ci && ci.BaseMsl > ctx.CameraAltitude)
                clearSky *= 1 - 0.3 * ci.Coverage; // a veil whitens the sky a little
        }
        double cover = 1 - clearSky;
        if (cover < 1e-3)
        {
            ctx.Overcast = Vector4.Zero;
            return;
        }
        // Clear-sky global illuminance (pre-exposed, lux) → what the deck lets through, neutral white.
        double global = (ctx.DirectHorizontalIlluminance + ctx.DiffuseHorizontalIlluminance) * ctx.PreExposure;
        double under = global * transmission;
        // CIE overcast sky: E = (7π/9)·L_z.
        float zenith = (float)(under * 9 / (7 * Math.PI));
        var white = new Vector3(0.97f, 1.0f, 1.04f); // clouds scatter neutrally; a little cooler than the sun
        ctx.Overcast = new Vector4(white * zenith, (float)cover);
        var overcastAmbient = white * (float)(under / Math.PI);
        ctx.SkyAmbient = Vector3.Lerp(ctx.SkyAmbient, overcastAmbient, (float)cover);
        ctx.GroundAmbient = Vector3.Lerp(ctx.GroundAmbient, overcastAmbient * (float)SkyLighting.GroundAlbedo, (float)cover);
    }
}
