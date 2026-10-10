using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Per-frame camera and lighting state. The camera always sits at the origin of the GPU coordinate
/// system: world positions (double) are converted to camera-relative floats with <see cref="Relative"/>,
/// which keeps sub-millimetre precision anywhere on the planet.
/// <para>
/// Lighting is photometric (lux, cd/m², linear Rec.709). Every light and radiance value stored here is
/// already multiplied by <see cref="PreExposure"/>, which keeps the RGBA16F scene target inside fp16
/// range from starlight to the solar disc; the final post pass divides it out again. Consumers that
/// render into the HDR scene (e.g. the volumetric cloud renderer) must follow the same rule.
/// </para>
/// </summary>
public sealed class RenderContext
{
    public Vec3d CameraPosition { get; set; }

    /// <summary>Rotation-only view matrix (camera at the origin).</summary>
    public Matrix View { get; set; } = Matrix.Identity;

    public Matrix Projection { get; private set; } = Matrix.Identity;
    public Matrix ViewProjection { get; private set; } = Matrix.Identity;

    public float FieldOfView { get; private set; } = MathHelper.ToRadians(55);
    public float AspectRatio { get; private set; } = 16f / 9f;
    public float NearPlane { get; private set; } = 0.1f;
    public float FarPlane { get; private set; } = 200_000f;

    /// <summary>Render target size in pixels (set by <see cref="FrameRenderer"/>).</summary>
    public Point ViewportSize { get; set; } = new(1600, 900);

    /// <summary>Angle subtended by one pixel at the screen centre, rad.</summary>
    public float PixelAngle => MathF.Atan(2f * MathF.Tan(FieldOfView * 0.5f) / ViewportSize.Y);

    /// <summary>1 / log2(far + 1), for logarithmic depth.</summary>
    public float LogDepthFactor => 1f / MathF.Log2(FarPlane + 1f);

    /// <summary>Seconds since start (scintillation, dithering).</summary>
    public float Time { get; set; }

    // ---- Exposure -------------------------------------------------------------------------------

    /// <summary>Scale applied to every radiance written into the HDR target (1 / L_max of the analytic estimate).</summary>
    public float PreExposure { get; set; } = 1f;

    /// <summary>Analytic EV100 estimate of the scene (CPU), for display and pre-exposure.</summary>
    public float EstimatedEv100 { get; set; }

    // ---- Sun, Moon, sky (all × PreExposure) -------------------------------------------------------

    public Vector3 SunDirection { get; set; } = Vector3.Normalize(new Vector3(0.4f, 0.6f, -0.5f));

    /// <summary>Solar illuminance after atmospheric extinction (lux · PreExposure).</summary>
    public Vector3 SunColor { get; set; }

    /// <summary>Mean luminance of the solar disc, E·T/Ω (cd/m² · PreExposure).</summary>
    public Vector3 SunDiscRadiance { get; set; }

    /// <summary>Apparent angular radius of the solar disc, rad.</summary>
    public float SunAngularRadius { get; set; } = 0.004653f;

    public Vector3 MoonDirection { get; set; } = -Vector3.UnitY;

    /// <summary>Lunar illuminance after extinction (lux · PreExposure).</summary>
    public Vector3 MoonColor { get; set; }

    /// <summary>Mean luminance of a full lunar disc at the current distance, before extinction (cd/m² · PreExposure).</summary>
    public Vector3 MoonDiscRadiance { get; set; }

    /// <summary>Apparent angular radius of the Moon, rad.</summary>
    public float MoonAngularRadius { get; set; } = 0.0045f;

    /// <summary>Cosine-weighted mean sky radiance, E_sky / π (cd/m² · PreExposure).</summary>
    public Vector3 SkyAmbient { get; set; }

    /// <summary>Radiance of the ground seen from above (cd/m² · PreExposure).</summary>
    public Vector3 GroundAmbient { get; set; }

    /// <summary>Airglow + unresolved starlight background (cd/m² · PreExposure).</summary>
    public Vector3 NightSkyRadiance { get; set; }

    /// <summary>Sky-view tables (see <see cref="SkyLighting"/>): Rayleigh + multiple scattering, and Mie without phase.</summary>
    public Texture2D? SkyLutRayleigh { get; set; }
    public Texture2D? SkyLutMie { get; set; }

    /// <summary>
    /// CPU copies of the normalised sky-view tables currently on the GPU (RGB float triplets, row-major,
    /// same layout as <see cref="SkyLutRayleigh"/>/<see cref="SkyLutMie"/>), for CPU-side lighting such as
    /// the IBL's spherical harmonics. Valid for this frame only: copy them when
    /// <see cref="SkyTableVersion"/> changes.
    /// </summary>
    public ReadOnlyMemory<float> SkyTableRayleighData { get; set; }
    public ReadOnlyMemory<float> SkyTableMieData { get; set; }

    /// <summary>Incremented whenever new sky tables are uploaded.</summary>
    public int SkyTableVersion { get; set; }

    /// <summary>Per-frame lighting resources (shadow maps, IBL, AO) set up by <see cref="FrameRenderer"/>; null outside a frame.</summary>
    public Lighting.LightingState? Lighting { get; set; }

    /// <summary>Scales that turn the normalised tables into cd/m² · PreExposure.</summary>
    public float SkyRayleighScale { get; set; }
    public float SkyMieScale { get; set; }

    /// <summary>Zenith angle of the geometric horizon at the camera altitude, rad.</summary>
    public float SkyHorizonZenith { get; set; } = MathF.PI / 2;

    /// <summary>J2000 equatorial direction → render direction (rotation; row-vector convention).</summary>
    public Matrix CelestialToRender { get; set; } = Matrix.Identity;

    /// <summary>Vertical optical depth above the camera, per channel (star and Moon extinction).</summary>
    public Vector3 StarOpticalDepth { get; set; }

    /// <summary>Fraction of the lit-ground radiance left in shadow (direct sun removed), per channel.</summary>
    public Vector3 ShadowFactor { get; set; } = Vector3.One;

    /// <summary>Partial chromatic adaptation applied by the final pass (row-vector convention).</summary>
    public Matrix WhiteBalance { get; set; } = Matrix.Identity;

    /// <summary>Camera height above mean sea level, m (aerial perspective).</summary>
    public float CameraAltitude { get; set; }

    /// <summary>Sea-level haze extinction, 1/m (Koschmieder: 3.912 / visibility).</summary>
    public float FogDensity { get; set; } = 3.912f / 40_000f;

    /// <summary>Scale height of the haze layer, m.</summary>
    public float FogHeight { get; set; } = 1_400f;

    public void SetProjection(float fieldOfViewRad, float aspect, float near, float far)
    {
        FieldOfView = fieldOfViewRad;
        AspectRatio = aspect;
        NearPlane = near;
        FarPlane = far;
        Projection = Matrix.CreatePerspectiveFieldOfView(fieldOfViewRad, aspect, near, far);
        ViewProjection = View * Projection;
    }

    /// <summary>Camera looking from <paramref name="position"/> along <paramref name="forward"/> (render axes).</summary>
    public void SetCamera(Vec3d position, Vector3 forward, Vector3 up)
    {
        CameraPosition = position;
        View = Matrix.CreateLookAt(Vector3.Zero, forward, up);
        ViewProjection = View * Projection;
    }

    /// <summary>World position → camera-relative GPU position.</summary>
    public Vector3 Relative(Vec3d worldPosition)
    {
        var d = worldPosition - CameraPosition; // subtract in double, then narrow
        return new Vector3((float)d.X, (float)d.Y, (float)d.Z);
    }
}
