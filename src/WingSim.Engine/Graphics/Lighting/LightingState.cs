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

    // ---- Ambient occlusion ----
    public Texture2D? AoMap { get; internal set; }

    /// <summary>xy: AO map size, zw: 1 / size.</summary>
    public Vector4 AoParams { get; internal set; }
    public bool AoEnabled { get; internal set; }

    /// <summary>Debug view selector (<see cref="LightingDebugView"/>).</summary>
    public float Debug { get; internal set; }

    /// <summary>Cloud renderer whose shadow map multiplies the direct sun (null = clear sky).</summary>
    public IVolumetricRenderer? CloudShadows { get; internal set; }
}
