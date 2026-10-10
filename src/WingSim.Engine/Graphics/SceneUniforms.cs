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
    private readonly EffectParameter? _altitude, _fogDensity, _fogHeight;
    private readonly Lighting.LightingUniforms _lighting;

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
        _lutR = p["SkyLutRayleigh"];
        _lutM = p["SkyLutMie"];
        _lutSize = p["SkyLutSize"];
        _scaleR = p["SkyRayleighScale"];
        _scaleM = p["SkyMieScale"];
        _horizon = p["SkyHorizonZenith"];
        _night = p["NightSkyRadiance"];
        _altitude = p["CameraAltitude"];
        _fogDensity = p["FogDensity"];
        _fogHeight = p["FogHeight"];
        _lighting = new Lighting.LightingUniforms(effect);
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
        _altitude?.SetValue(ctx.CameraAltitude);
        _fogDensity?.SetValue(ctx.FogDensity);
        _fogHeight?.SetValue(ctx.FogHeight);
        if (ctx.Lighting is { } lighting)
            _lighting.Apply(lighting);
    }
}
