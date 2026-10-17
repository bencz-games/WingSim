using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Everything the lit shaders (<c>Lighting.fxh</c>) need for one frame: shadow-map rows and textures,
/// the IBL's SH coefficients and prefiltered map, the AO map and the screen mapping. Filled by
/// <see cref="SceneLighting"/> before any scene pass and uploaded into each effect by
/// <see cref="LightingUniforms"/> (through <see cref="SceneUniforms"/>). The arrays are reused every
/// frame: nothing here allocates per frame.
/// </summary>
public sealed class LightingState
{
    public const int ViewCascadeCount = 3;

    // ---- Screen mapping ----
    public Vector4 ScreenRowX { get; internal set; }
    public Vector4 ScreenRowY { get; internal set; }
    public Vector4 ScreenRowW { get; internal set; }
    public Vector2 ScreenSize { get; internal set; }

    // ---- Shadows ----
    public Texture2D? FocusMap { get; internal set; }
    public Texture2D? ViewMap { get; internal set; }
    public Vector4 FocusU { get; internal set; }
    public Vector4 FocusV { get; internal set; }
    public Vector4 FocusZ { get; internal set; }

    /// <summary>x: texel (m), y: depth range (m), z: 1 / size, w: enabled.</summary>
    public Vector4 FocusParams { get; internal set; }

    internal Vector4[] ViewU { get; } = new Vector4[ViewCascadeCount];
    internal Vector4[] ViewV { get; } = new Vector4[ViewCascadeCount];
    internal Vector4[] ViewZ { get; } = new Vector4[ViewCascadeCount];
    internal Vector4[] ViewParams { get; } = new Vector4[ViewCascadeCount];

    /// <summary>x: tan(sun angular radius), y: view cascades enabled, z: max filter radius (texels).</summary>
    public Vector4 CsmSettings { get; internal set; }

    /// <summary>Unit vector towards the light the shadow maps were rendered for.</summary>
    public Vector3 ShadowLightDirection { get; internal set; } = Vector3.Up;

    /// <summary>x: ground height (camera-relative y, m), y: enabled.</summary>
    public Vector4 GroundBounce { get; internal set; }
    public Vector3 GroundShadowFactor { get; internal set; } = Vector3.One;

    // ---- Image-based lighting ----
    public Texture2D? IblSpecular { get; internal set; }
    public Texture2D? DfgLut { get; internal set; }
    internal Vector3[] ShSky { get; } = new Vector3[ShL2.CoefficientCount];
    internal Vector3[] ShGround { get; } = new Vector3[ShL2.CoefficientCount];

    /// <summary>x: specular map scale (pre-exposure now / at build), y: enabled.</summary>
    public Vector4 IblParams { get; internal set; }

    /// <summary>
    /// The aircraft's specular atlas: <see cref="IblSpecular"/> plus the night's local light layer (pools, airport
    /// lights) seen from the aircraft; the same atlas when there is no layer.
    /// </summary>
    public Texture2D? IblSpecularLocal { get; internal set; }

    /// <summary>Scale of <see cref="IblSpecularLocal"/>, as <see cref="IblParams"/>.</summary>
    public Vector4 IblParamsLocal { get; internal set; }

    // ---- Ambient occlusion ----
    public Texture2D? AoMap { get; internal set; }

    /// <summary>xy: AO map size, zw: 1 / size.</summary>
    public Vector4 AoParams { get; internal set; }
    public bool AoEnabled { get; internal set; }

    /// <summary>The AO map's y channel holds the half-resolution pre-pass depth (also with AO off).</summary>
    public bool PrepassDepth { get; internal set; }

    /// <summary>Debug view selector (<see cref="LightingDebugView"/>).</summary>
    public float Debug { get; internal set; }

    /// <summary>Cloud renderer whose shadow map multiplies the direct sun (null = clear sky).</summary>
    public IVolumetricRenderer? CloudShadows { get; internal set; }

    /// <summary>The weather medium (fog, rain, shafts) the environment sees the sky through (null = clear air).</summary>
    public IVolumetricRenderer? Medium { get; internal set; }

    // ---- Local lights (Lights.LocalLightBudget, LocalLightGrid; Shading.hlsli, AddLocalLights) ----
    /// <summary>The per-tile light masks (<see cref="Lighting.LocalLightGrid"/>), null before the first frame.</summary>
    public Texture2D? LocalLightData { get; internal set; }

    /// <summary>(tiles across, tile size px, tiles down, texture rows) of <see cref="LocalLightData"/>.</summary>
    public Vector4 LocalLightGrid { get; internal set; }

    /// <summary>xyz camera-relative position (m), w source radius² (m²).</summary>
    internal Vector4[] LocalLightPosition { get; } = new Vector4[Lights.LocalLightBudget.MaxLights];

    /// <summary>rgb peak intensity × PreExposure (cd), w cosine of the cutoff angle.</summary>
    internal Vector4[] LocalLightColor { get; } = new Vector4[Lights.LocalLightBudget.MaxLights];

    /// <summary>xyz unit lobe axis, w core sharpness.</summary>
    internal Vector4[] LocalLightAxis { get; } = new Vector4[Lights.LocalLightBudget.MaxLights];

    /// <summary>x core weight, y spill sharpness, z spill weight, w cutoff fade.</summary>
    internal Vector4[] LocalLightLobe { get; } = new Vector4[Lights.LocalLightBudget.MaxLights];

    /// <summary>Shadow plane: xyz normal towards the lit side, w offset (camera-relative).</summary>
    internal Vector4[] LocalLightClip { get; } = new Vector4[Lights.LocalLightBudget.MaxLights];

    /// <summary>Number of valid entries in the local-light arrays.</summary>
    public int LocalLightCount { get; internal set; }

    /// <summary>
    /// Leading entries that are not apron floodlights (which come last): the pavement evaluates only these, its
    /// floodlighting being per vertex.
    /// </summary>
    public int LocalLightCountExceptFloodlights { get; internal set; }

    /// <summary>Leading entries before the floodlit pools' bounce lights (which come last): what the terrain evaluates.</summary>
    public int LocalLightCountExceptBounces { get; internal set; }

    // ---- Local light shadow maps (LocalShadows; Lighting.fxh, LOCAL_LIGHT_SHADOWS) ----
    /// <summary>Atlas of the local lights' perspective maps (R32F linear depth, one tile per slot), null = none.</summary>
    public Texture2D? LocalShadowMap { get; internal set; }

    /// <summary>xy: per slot, index of its light in the local-light arrays (−1 = unused); z: floodlight core sharpness.</summary>
    public Vector4 LocalShadowLights { get; internal set; } = new(-1);

    /// <summary>Per slot: (position, 1/tan(half angle)), (view axis, near), (right axis, 1/(far − near)); camera-relative.</summary>
    internal Vector4[] LocalShadowSlots { get; } = new Vector4[LocalShadows.MaxSlots * 3];

    /// <summary>xy: per slot, the floodlight's peak intensity (cd, not pre-exposed; 0 = not a floodlight); z cos(cutoff), w cutoff fade.</summary>
    public Vector4 LocalShadowFlood { get; internal set; }
}
