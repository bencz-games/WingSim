using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Uploads the shared lighting/atmosphere constants of <c>Common.fxh</c> from a <see cref="RenderContext"/>
/// into one effect, plus the frame's shadow/IBL/AO state of <c>Lighting.fxh</c> when
/// <see cref="RenderContext.Lighting"/> is set (so every lit renderer gets it without extra code). Parameters are looked up once; those the compiler stripped (unused by every
/// technique) are null and skipped.
/// </summary>
internal sealed class SceneUniforms
{
    private readonly EffectParameter? _preExposure, _logDepth;
    private readonly EffectParameter? _sunDir, _sunColor, _moonDir, _moonColor, _skyAmbient, _groundAmbient;
    private readonly EffectParameter? _lut, _lutSize, _scaleR, _scaleM, _horizon, _night;
    private readonly EffectParameter? _rayleighExtinction;
    private readonly EffectParameter? _fogDensity, _fogHeight, _cameraAltitude, _hazeLight;
    private readonly Lighting.LightingUniforms _lighting;

    /// <summary>Sea-level Rayleigh extinction, 1/m, from the CPU sky model (a uniform, so the shaders and the sky tables
    /// share one value).</summary>
    private static readonly Vector3 RayleighExtinction = new(
        (float)WingSim.Environment.Celestial.AtmosphericScattering.RayleighScattering.R,
        (float)WingSim.Environment.Celestial.AtmosphericScattering.RayleighScattering.G,
        (float)WingSim.Environment.Celestial.AtmosphericScattering.RayleighScattering.B);

    public SceneUniforms(Effect effect)
    {
        var p = effect.Parameters;
        _preExposure = p["PreExposure"];
        _logDepth = p["LogDepthFactor"];
        _sunDir = p["SunDirection"];
        _sunColor = p["SunColor"];
        _moonDir = p["MoonDirection"];
        _moonColor = p["MoonColor"];
        _skyAmbient = p["SkyAmbient"];
        _groundAmbient = p["GroundAmbient"];
        _lut = p["SkyLut"];
        _lutSize = p["SkyLutSize"];
        _scaleR = p["SkyRayleighScale"];
        _scaleM = p["SkyMieScale"];
        _horizon = p["SkyHorizonZenith"];
        _night = p["NightSkyRadiance"];
        _rayleighExtinction = p["RayleighExtinction"];
        _fogDensity = p["FogDensity"];
        _fogHeight = p["FogHeight"];
        _cameraAltitude = p["CameraAltitude"];
        _hazeLight = p["HazeLight"];
        _lighting = new Lighting.LightingUniforms(effect);
    }

    /// <summary>
    /// The light of the haze at the camera as shares of the clear sky's global illuminance (the shaders' <c>HazeLight</c>):
    /// x the diffuse light there (<see cref="RenderContext.DiffuseHorizontalIlluminance"/>, under the clouds the light
    /// their base sends down), y the direct sun, which the shaders multiply by the beam that reaches. The aerial
    /// perspective is the clear sky's in-scatter (Sky.hlsli) relit by them.
    /// </summary>
    public static Vector2 HazeLight(RenderContext ctx)
    {
        float global = ctx.DirectHorizontalIlluminance + ctx.ClearDiffuseHorizontalIlluminance;
        if (global <= 1e-6f)
            return new Vector2(1f, 0f);
        return new Vector2(ctx.DiffuseHorizontalIlluminance / global, ctx.DirectHorizontalIlluminance / global);
    }

    public void Apply(RenderContext ctx)
    {
        _preExposure?.SetValue(ctx.PreExposure);
        _logDepth?.SetValue(ctx.LogDepthFactor);
        _sunDir?.SetValue(ctx.SunDirection);
        _sunColor?.SetValue(ctx.SunColor);
        _moonDir?.SetValue(ctx.MoonDirection);
        _moonColor?.SetValue(ctx.MoonColor);
        _skyAmbient?.SetValue(ctx.SkyAmbient);
        _groundAmbient?.SetValue(ctx.GroundAmbient);
        _lut?.SetValue(ctx.SkyLut);
        if (ctx.SkyLut is not null)
            _lutSize?.SetValue(new Vector2(SkyLighting.LutWidth, SkyLighting.LutHeight)); // one table's texels (the texture holds the sky pair and the aerial slices)
        _scaleR?.SetValue(ctx.SkyRayleighScale);
        _scaleM?.SetValue(ctx.SkyMieScale);
        _horizon?.SetValue(ctx.SkyHorizonZenith);
        _night?.SetValue(ctx.NightSkyRadiance);
        _fogDensity?.SetValue(ctx.FogDensity);
        _fogHeight?.SetValue(ctx.FogHeight);
        _cameraAltitude?.SetValue(ctx.CameraAltitude);
        _hazeLight?.SetValue(HazeLight(ctx));
        _rayleighExtinction?.SetValue(RayleighExtinction);
        if (ctx.Lighting is { } lighting)
            _lighting.Apply(lighting);
    }
}
