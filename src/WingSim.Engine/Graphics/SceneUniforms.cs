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
    private readonly EffectParameter? _lutR, _lutM, _lutSize, _scaleR, _scaleM, _horizon, _night;
    private readonly EffectParameter? _aerialHaze, _rayleighExtinction, _overcast;
    private readonly Lighting.LightingUniforms _lighting;

    /// <summary>Sea-level Rayleigh extinction, 1/m (a uniform: MojoShader would round the literal to one digit).</summary>
    private static readonly Vector3 RayleighExtinction = new(
        (float)WingSim.Environment.Celestial.AtmosphericScattering.RayleighScattering.R,
        (float)WingSim.Environment.Celestial.AtmosphericScattering.RayleighScattering.G,
        (float)WingSim.Environment.Celestial.AtmosphericScattering.RayleighScattering.B);

    /// <param name="effect">The effect whose scene uniforms are uploaded.</param>
    /// <param name="localEnvironment">The aircraft's shader: bind the IBL atlas with the night's local light layer (LightingUniforms).</param>
    public SceneUniforms(Effect effect, bool localEnvironment = false)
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
        _lutR = p["SkyLutRayleigh"];
        _lutM = p["SkyLutMie"];
        _lutSize = p["SkyLutSize"];
        _scaleR = p["SkyRayleighScale"];
        _scaleM = p["SkyMieScale"];
        _horizon = p["SkyHorizonZenith"];
        _night = p["NightSkyRadiance"];
        _aerialHaze = p["AerialHaze"];
        _rayleighExtinction = p["RayleighExtinction"];
        _overcast = p["Overcast"];
        _lighting = new Lighting.LightingUniforms(effect, localEnvironment);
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
        _lutR?.SetValue(ctx.SkyLutRayleigh);
        _lutM?.SetValue(ctx.SkyLutMie);
        if (ctx.SkyLutRayleigh is { } lut)
            _lutSize?.SetValue(new Vector2(lut.Width, lut.Height));
        _scaleR?.SetValue(ctx.SkyRayleighScale);
        _scaleM?.SetValue(ctx.SkyMieScale);
        _horizon?.SetValue(ctx.SkyHorizonZenith);
        _night?.SetValue(ctx.NightSkyRadiance);
        float global = ctx.DirectHorizontalIlluminance + ctx.DiffuseHorizontalIlluminance;
        float diffuseShare = global > 1e-6f ? ctx.DiffuseHorizontalIlluminance / global : 1f;
        _aerialHaze?.SetValue(new Vector4(ctx.FogDensity, ctx.FogHeight, ctx.CameraAltitude, diffuseShare));
        _rayleighExtinction?.SetValue(RayleighExtinction);
        _overcast?.SetValue(ctx.Overcast);
        if (ctx.Lighting is { } lighting)
            _lighting.Apply(lighting);
    }
}
