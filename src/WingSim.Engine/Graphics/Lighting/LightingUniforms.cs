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
    // The SM 6.0 library (Vulkan, Lighting/LightingDecl.hlsli) takes matrices and arrays where the DesktopGL shaders take
    // rows and numbered vectors (ps_3_0 register workarounds); each build finds only its own form, the other is null.
    private readonly EffectParameter? _screenViewProj, _focusTransform, _viewTransform, _viewParamsArray, _shSkyArray, _shGroundArray;
    private readonly Matrix[] _viewTransforms = new Matrix[LightingState.ViewCascadeCount];
    private readonly Vector4[] _shSkyScratch = new Vector4[ShL2.CoefficientCount], _shGroundScratch = new Vector4[ShL2.CoefficientCount];

    public LightingUniforms(Effect effect)
    {
        _effect = effect;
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
        _screenViewProj = p["ScreenViewProj"];
        _focusTransform = p["CsmFocusTransform"];
        _viewTransform = p["CsmViewTransform"];
        _viewParamsArray = p["CsmViewParams"];
        _shSkyArray = p["IblShSky"];
        _shGroundArray = p["IblShGround"];
        int elements = _localPosition?.Elements.Count ?? 0;
        if (elements > 0 && elements < Lights.LocalLightBudget.MaxLights)
            _localScratch = new Vector4[elements];
        Used = _focusParams is not null || _iblParams is not null || _aoParams is not null || _rowW is not null || _screenViewProj is not null;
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

    /// <summary>The affine map whose output components are dot(float4(p, 1), x), dot(…, y), dot(…, z), dot(…, w).</summary>
    private static Matrix FromColumns(Vector4 x, Vector4 y, Vector4 z, Vector4 w) =>
        new(x.X, y.X, z.X, w.X, x.Y, y.Y, z.Y, w.Y, x.Z, y.Z, z.Z, w.Z, x.W, y.W, z.W, w.W);

    private static void ToVector4(Vector3[] source, Vector4[] destination)
    {
        for (int i = 0; i < source.Length; i++)
            destination[i] = new Vector4(source[i], 0f);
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
        _screenViewProj?.SetValue(FromColumns(s.ScreenRowX, s.ScreenRowY, Vector4.Zero, s.ScreenRowW));
        _focusTransform?.SetValue(FromColumns(s.FocusU, s.FocusV, s.FocusZ, Vector4.UnitW));
        if (_viewTransform is not null)
        {
            for (int i = 0; i < LightingState.ViewCascadeCount; i++)
                _viewTransforms[i] = FromColumns(s.ViewU[i], s.ViewV[i], s.ViewZ[i], Vector4.UnitW);
            _viewTransform.SetValue(_viewTransforms);
        }
        _viewParamsArray?.SetValue(s.ViewParams);
        _shadowLight?.SetValue(s.ShadowLightDirection);
        _groundBounce?.SetValue(s.GroundBounce);
        _groundShadow?.SetValue(s.GroundShadowFactor);
        _iblMap?.SetValue(s.IblSpecular);
        _dfg?.SetValue(s.DfgLut);
        for (int i = 0; i < ShL2.CoefficientCount; i++)
        {
            _shSky[i]?.SetValue(s.ShSky[i]);
            _shGround[i]?.SetValue(s.ShGround[i]);
        }
        if (_shSkyArray is not null)
        {
            ToVector4(s.ShSky, _shSkyScratch);
            _shSkyArray.SetValue(_shSkyScratch);
        }
        if (_shGroundArray is not null)
        {
            ToVector4(s.ShGround, _shGroundScratch);
            _shGroundArray.SetValue(_shGroundScratch);
        }
        _iblParams?.SetValue(s.IblParams);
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
