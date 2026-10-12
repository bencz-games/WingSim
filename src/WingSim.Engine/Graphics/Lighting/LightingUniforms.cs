using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Uploads a <see cref="LightingState"/> into one effect that includes <c>Lighting.fxh</c>. Parameters
/// are looked up once; those the compiler stripped are null and skipped, so effects that do not light
/// surfaces (sky, post) pay nothing. Per-cascade and per-coefficient values are separate uniforms, not
/// arrays: MonoGame writes a whole array even when the compiler trimmed its tail, overflowing into the
/// next constants.
/// </summary>
internal sealed class LightingUniforms
{
    private readonly Effect _effect;
    private readonly EffectParameter? _rowX, _rowY, _rowW, _screenSize;
    private readonly EffectParameter? _focusMap, _viewMap, _focusU, _focusV, _focusZ, _focusParams, _csmSettings, _shadowLight;
    private readonly EffectParameter?[] _viewU, _viewV, _viewZ, _viewParams, _shSky, _shGround;
    private readonly EffectParameter? _groundBounce, _groundShadow;
    private readonly EffectParameter? _iblMap, _dfg, _iblParams;
    private readonly EffectParameter? _aoMap, _aoParams, _aoEnabled;
    private readonly EffectParameter? _cloudParams, _debug;
    private readonly EffectParameter? _localPosition, _localColor, _localAxis, _localLobe, _localClip, _localCount;
    private readonly EffectParameter? _localShadowMap, _localShadowLights, _localShadowSlots, _localShadowFlood;
    private readonly Vector4[]? _localScratch;   // an effect with fewer local lights than the budget (Pavement.fx)

    private readonly bool _localEnvironment;

    /// <param name="effect">An effect that includes Lighting.fxh.</param>
    /// <param name="localEnvironment">
    /// Binds the aircraft's specular atlas (<see cref="LightingState.IblSpecularLocal"/>, with the night's local light
    /// layer seen from the aircraft) instead of the sky-only one: for the shader of the aircraft (models).
    /// </param>
    public LightingUniforms(Effect effect, bool localEnvironment = false)
    {
        _effect = effect;
        _localEnvironment = localEnvironment;
        var p = effect.Parameters;
        _rowX = p["ScreenRowX"];
        _rowY = p["ScreenRowY"];
        _rowW = p["ScreenRowW"];
        _screenSize = p["LightScreenSize"];
        _focusMap = p["CsmFocusMap"];
        _viewMap = p["CsmViewMap"];
        _focusU = p["CsmFocusU"];
        _focusV = p["CsmFocusV"];
        _focusZ = p["CsmFocusZ"];
        _focusParams = p["CsmFocusParams"];
        _viewU = Lookup(p, "CsmViewU", LightingState.ViewCascadeCount);
        _viewV = Lookup(p, "CsmViewV", LightingState.ViewCascadeCount);
        _viewZ = Lookup(p, "CsmViewZ", LightingState.ViewCascadeCount);
        _viewParams = Lookup(p, "CsmViewParams", LightingState.ViewCascadeCount);
        _csmSettings = p["CsmSettings"];
        _shadowLight = p["ShadowLightDirection"];
        _groundBounce = p["GroundBounce"];
        _groundShadow = p["GroundShadowFactor"];
        _iblMap = p["IblSpecularMap"];
        _dfg = p["IblDfgLut"];
        _shSky = Lookup(p, "IblShSky", ShL2.CoefficientCount);
        _shGround = Lookup(p, "IblShGround", ShL2.CoefficientCount);
        _iblParams = p["IblParams"];
        _aoMap = p["AoMap"];
        _aoParams = p["AoParams"];
        _aoEnabled = p["AoEnabled"];
        _cloudParams = p["CloudShadowParams"];
        _debug = p["LightingDebug"];
        _localPosition = p["LocalLightPosition"];
        _localColor = p["LocalLightColor"];
        _localAxis = p["LocalLightAxis"];
        _localLobe = p["LocalLightLobe"];
        _localClip = p["LocalLightClip"];
        _localCount = p["LocalLightCount"];
        _localShadowMap = p["LocalShadowMap"];
        _localShadowLights = p["LocalShadowLights"];
        _localShadowSlots = p["LocalShadowSlots"];
        _localShadowFlood = p["LocalShadowFlood"];
        int elements = _localPosition?.Elements.Count ?? 0;
        if (elements > 0 && elements < Lights.LocalLightBudget.MaxLights)
            _localScratch = new Vector4[elements];
        Used = _focusParams is not null || _iblParams is not null || _aoParams is not null || _rowW is not null;
    }

    /// <summary>Whether the effect uses any lighting parameter at all.</summary>
    public bool Used { get; }

    private static EffectParameter?[] Lookup(EffectParameterCollection p, string prefix, int count)
    {
        var result = new EffectParameter?[count];
        for (int i = 0; i < count; i++)
            result[i] = p[prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture)];
        return result;
    }

    /// <summary>A local-light array, cut to the effect's own length (MonoGame would write past a shorter array).</summary>
    private void SetLocal(EffectParameter? parameter, Vector4[] values)
    {
        if (parameter is null)
            return;
        if (_localScratch is null)
        {
            parameter.SetValue(values);
            return;
        }
        Array.Copy(values, _localScratch, _localScratch.Length);
        parameter.SetValue(_localScratch);
    }

    public void Apply(LightingState s)
    {
        if (!Used)
            return;
        _rowX?.SetValue(s.ScreenRowX);
        _rowY?.SetValue(s.ScreenRowY);
        _rowW?.SetValue(s.ScreenRowW);
        _screenSize?.SetValue(s.ScreenSize);
        _focusMap?.SetValue(s.FocusMap);
        _viewMap?.SetValue(s.ViewMap);
        _focusU?.SetValue(s.FocusU);
        _focusV?.SetValue(s.FocusV);
        _focusZ?.SetValue(s.FocusZ);
        _focusParams?.SetValue(s.FocusParams);
        for (int i = 0; i < LightingState.ViewCascadeCount; i++)
        {
            _viewU[i]?.SetValue(s.ViewU[i]);
            _viewV[i]?.SetValue(s.ViewV[i]);
            _viewZ[i]?.SetValue(s.ViewZ[i]);
            _viewParams[i]?.SetValue(s.ViewParams[i]);
        }
        _csmSettings?.SetValue(s.CsmSettings);
        _shadowLight?.SetValue(s.ShadowLightDirection);
        _groundBounce?.SetValue(s.GroundBounce);
        _groundShadow?.SetValue(s.GroundShadowFactor);
        _iblMap?.SetValue(_localEnvironment && s.IblSpecularLocal is not null ? s.IblSpecularLocal : s.IblSpecular);
        _dfg?.SetValue(s.DfgLut);
        for (int i = 0; i < ShL2.CoefficientCount; i++)
        {
            _shSky[i]?.SetValue(s.ShSky[i]);
            _shGround[i]?.SetValue(s.ShGround[i]);
        }
        _iblParams?.SetValue(_localEnvironment && s.IblSpecularLocal is not null ? s.IblParamsLocal : s.IblParams);
        _aoMap?.SetValue(s.AoMap);
        _aoParams?.SetValue(s.AoParams);
        _aoEnabled?.SetValue(s.AoEnabled ? 1f : s.PrepassDepth ? 0.25f : 0f); // Lighting.fxh, AoEnabled
        _debug?.SetValue(s.Debug);
        // The shader indexes the arrays in a loop, so the compiler keeps them whole (no trimmed tail).
        SetLocal(_localPosition, s.LocalLightPosition);
        SetLocal(_localColor, s.LocalLightColor);
        SetLocal(_localAxis, s.LocalLightAxis);
        SetLocal(_localLobe, s.LocalLightLobe);
        SetLocal(_localClip, s.LocalLightClip);
        _localCount?.SetValue((float)s.LocalLightCount);
        // Local shadow maps (only effects compiled with LOCAL_LIGHT_SHADOWS have them; every slot is read, so the
        // arrays are whole). No map: every slot is marked unused.
        if (_localShadowLights is not null)
        {
            _localShadowMap?.SetValue(s.LocalShadowMap);
            _localShadowLights.SetValue(s.LocalShadowMap is null ? new Vector4(-1) : s.LocalShadowLights);
            _localShadowSlots?.SetValue(s.LocalShadowSlots);
            _localShadowFlood?.SetValue(s.LocalShadowFlood);
        }
        if (_cloudParams is not null)
        {
            if (s.CloudShadows is { } clouds)
                clouds.ApplyShadowParameters(_effect);
            else
                _cloudParams.SetValue(Vector4.Zero);
        }
    }
}
