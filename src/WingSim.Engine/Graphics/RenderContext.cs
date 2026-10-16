using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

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

    /// <summary>
    /// Projection used to rasterise this frame, including the TAA sub-pixel <see cref="Jitter"/>. Every
    /// pass that draws scene geometry uses it (through <see cref="ViewProjection"/>), so all of them
    /// jitter together; see <see cref="UnjitteredProjection"/> for passes that must not.
    /// </summary>
    public Matrix Projection { get; private set; } = Matrix.Identity;

    /// <summary><see cref="View"/> · <see cref="Projection"/> (jittered when TAA is on).</summary>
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

    /// <summary>
    /// Clock of the flashing light signals drawn by the engine (the airport's sequenced flashers and runway guard
    /// lights), s. Follows <see cref="Time"/>; capture runs that measure the stability of a still scene hold it
    /// (<c>--still-lights</c>), so a flash is not mistaken for a blink.
    /// </summary>
    public float FlashClock { get; set; }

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

    /// <summary>
    /// Vertical over horizontal diameter of the solar disc as refraction shows it (1 high up, ≈ 0.8 on a sea-level horizon;
    /// SkyLighting from the refraction traced through the air column).
    /// </summary>
    public float SunDiscAspect { get; set; } = 1f;

    /// <summary>
    /// Refraction of the stars, rad, at 32 true elevations e_k = e_h + (90° − e_h)·(k/31)³ from <see cref="StarRefractionHorizon"/>
    /// (Celestial.fx): four per element.
    /// </summary>
    public Vector4[] StarRefraction { get; } = new Vector4[8];

    /// <summary>True elevation of the apparent horizon at the camera, rad (the first of <see cref="StarRefraction"/>).</summary>
    public float StarRefractionHorizon { get; set; }

    public Vector3 MoonDirection { get; set; } = -Vector3.UnitY;

    /// <summary>Lunar illuminance after extinction (lux · PreExposure).</summary>
    public Vector3 MoonColor { get; set; }

    /// <summary>Mean luminance of a full lunar disc at the current distance, before extinction (cd/m² · PreExposure).</summary>
    public Vector3 MoonDiscRadiance { get; set; }

    /// <summary>Apparent angular radius of the Moon, rad.</summary>
    public float MoonAngularRadius { get; set; } = 0.0045f;

    /// <summary>
    /// Cosine-weighted mean radiance of what the camera sees above it, E↓ / π (cd/m² · PreExposure): the clear sky
    /// (<see cref="SkyLighting"/>), then, with clouds, the diffuse light the layers above pass down at the camera's
    /// column (<see cref="Clouds.CloudColumn.ApplyAmbient"/>).
    /// </summary>
    public Vector3 SkyAmbient { get; set; }

    /// <summary>The clear sky's <see cref="SkyAmbient"/> at the camera, before the clouds (cd/m² · PreExposure).</summary>
    public Vector3 ClearSkyAmbient { get; set; }

    /// <summary>
    /// The ground's radiance under the clear sky (<see cref="GroundAmbient"/> before the clouds' column replaces it): with
    /// <see cref="ClearSkyAmbient"/>, the diffuse field the clear haze's in-scatter was lit by (Sky.hlsli RelitInScatter).
    /// </summary>
    public Vector3 ClearGroundAmbient { get; set; }

    /// <summary>Radiance of the ground seen from above (cd/m² · PreExposure), under the clouds' column when there are any.</summary>
    public Vector3 GroundAmbient { get; set; }

    /// <summary>
    /// City skyglow for the sky shader (<see cref="SkyglowModel"/>): colour × lights-on × PreExposure per unit of
    /// the profile, the azimuth-mean luminance profile at <see cref="SkyglowModel.ElevationsDeg"/> (x..w of Low,
    /// then High), and the lobe (xyz: horizontal render-space unit vector to the brightest horizon, w: gain).
    /// Zero colour = none.
    /// </summary>
    public Vector3 SkyglowColor { get; set; }

    public Vector4 SkyglowLow { get; set; }

    public Vector4 SkyglowHigh { get; set; }

    public Vector4 SkyglowLobe { get; set; }

    /// <summary>Airglow + unresolved starlight background (cd/m² · PreExposure).</summary>
    public Vector3 NightSkyRadiance { get; set; }

    /// <summary>
    /// Sky-view tables (see <see cref="SkyLighting"/>) side by side: the left half Rayleigh + multiple scattering, the right
    /// half Mie without phase (<c>Atmosphere/Sky.hlsli</c>).
    /// </summary>
    public Texture2D? SkyLut { get; set; }

    /// <summary>
    /// CPU copies of the normalised sky-view tables currently on the GPU (RGB float triplets, row-major,
    /// one table each, row-major, the layout of each half of <see cref="SkyLut"/>), for CPU-side lighting such as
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

    /// <summary>CIE xy of the light falling on a horizontal surface at the camera (sun + sky + Moon): the white balance's source.</summary>
    public (double X, double Y) SceneIlluminant { get; set; } = Colorimetry.D65;

    /// <summary>
    /// Share (0–1) of the light around the viewer that comes from lamps bright enough for photopic vision (a floodlit
    /// apron at 20–30 lux): the eye then adapts its white to them as it does to daylight, so the adaptive white
    /// balance raises its degree of adaptation by this much. Set every frame (0 without such lamps).
    /// </summary>
    public float LampAdaptation { get; set; }

    /// <summary>CIE xy of the clear-noon daylight the "daylight" white balance maps to D65 (fixed per atmosphere model).</summary>
    public (double X, double Y) DaylightIlluminant { get; set; } = Colorimetry.D65;

    /// <summary>Direct (sun + Moon) illuminance on a horizontal surface at the camera, before cloud shadow, lux (not pre-exposed).</summary>
    public float DirectHorizontalIlluminance { get; set; }

    /// <summary>
    /// Diffuse illuminance on a horizontal surface at the camera, lux (not pre-exposed): the clear sky's, then, with
    /// clouds, what the layers above the camera's column pass down (<see cref="Clouds.CloudColumn.ApplyAmbient"/>).
    /// </summary>
    public float DiffuseHorizontalIlluminance { get; set; }

    /// <summary>The clear sky's <see cref="DiffuseHorizontalIlluminance"/>, before the clouds, lux (the haze's diffuse share).</summary>
    public float ClearDiffuseHorizontalIlluminance { get; set; }

    /// <summary>Camera height above mean sea level, m (aerial perspective).</summary>
    public float CameraAltitude { get; set; }

    /// <summary>
    /// Sea-level aerosol (haze) extinction, grey, 1/m: the Mie part of the atmosphere model, set by
    /// <see cref="SkyLighting"/> from the visibility (Koschmieder: 3.912 / V = this + Rayleigh at 550 nm).
    /// </summary>
    public float FogDensity { get; set; } = 6.5e-5f;

    /// <summary>Scale height of the haze layer, m.</summary>
    public float FogHeight { get; set; } = 1_200f;


    /// <summary>
    /// The weather's fog and precipitation (null = none): CPU consumers such as the light sprites add its
    /// extinction to the haze's (<see cref="WingSim.Environment.Weather.AtmosphericMedium.WeatherOpticalDepth"/>).
    /// </summary>
    public WingSim.Environment.Weather.AtmosphericMedium? Medium { get; set; }

    // ---- Temporal anti-aliasing (set by FrameRenderer) -------------------------------------------------

    /// <summary>
    /// True when this frame is resolved by TAA. Passes that use a stochastic per-pixel pattern varying from frame to frame
    /// (dithered level cross-fades) need TAA to average it; without TAA they must use a pattern stable in time, or the
    /// pattern itself flickers (SMAA/FXAA have no temporal component). Set by <see cref="FrameRenderer"/>.
    /// </summary>
    public bool TemporalAntiAliasing { get; set; }

    /// <summary>
    /// This frame's sub-pixel projection offset in NDC (x right, y up); zero unless TAA is on. A pixel at
    /// screen NDC s shows what the unjittered camera sees at s − Jitter. Full-screen passes that build
    /// view rays from the frustum (sky) shift their rays by it; the volumetric clouds may ignore it (their
    /// own sub-pixel pattern is resolved by their temporal pass, and their edges are soft).
    /// </summary>
    public Vector2 Jitter { get; private set; }

    /// <summary><see cref="Jitter"/> in pixels of <see cref="ViewportSize"/> (x right, y down).</summary>
    public Vector2 JitterPixels { get; private set; }

    /// <summary>The projection without the TAA jitter (screen-space overlays drawn after the resolve, reprojection).</summary>
    public Matrix UnjitteredProjection { get; private set; } = Matrix.Identity;

    /// <summary><see cref="View"/> · <see cref="UnjitteredProjection"/>.</summary>
    public Matrix UnjitteredViewProjection { get; private set; } = Matrix.Identity;

    /// <summary>
    /// Previous frame's unjittered view-projection, relative to the previous camera position
    /// (<see cref="PreviousCameraPosition"/>): a moving object's previous camera-relative transform
    /// times this matrix gives its previous clip position (motion vectors). Equals this frame's
    /// <see cref="UnjitteredViewProjection"/> when there is no previous frame.
    /// </summary>
    public Matrix PreviousViewProjection { get; set; } = Matrix.Identity;

    /// <summary>Camera position of the previous frame (render space, double).</summary>
    public Vec3d PreviousCameraPosition { get; set; }

    /// <summary>False on the first frame and after a history reset (camera cut, mode change).</summary>
    public bool HasPreviousFrame { get; set; }

    /// <summary>
    /// Sets the TAA jitter for this frame, in pixels of <see cref="ViewportSize"/> (call after
    /// <see cref="SetProjection"/> and <see cref="SetCamera"/>, which reset it).
    /// </summary>
    public void SetJitter(Vector2 pixels)
    {
        JitterPixels = pixels;
        var ndc = Post.TemporalMath.PixelsToNdc(new System.Numerics.Vector2(pixels.X, pixels.Y), ViewportSize.X, ViewportSize.Y);
        Jitter = new Vector2(ndc.X, ndc.Y);
        Projection = Post.TemporalMath.JitterProjection(UnjitteredProjection.ToNumerics(), ndc);
        ViewProjection = View * Projection;
    }

    public void SetProjection(float fieldOfViewRad, float aspect, float near, float far)
    {
        FieldOfView = fieldOfViewRad;
        AspectRatio = aspect;
        NearPlane = near;
        FarPlane = far;
        UnjitteredProjection = Matrix.CreatePerspectiveFieldOfView(fieldOfViewRad, aspect, near, far);
        Projection = UnjitteredProjection;
        Jitter = JitterPixels = Vector2.Zero;
        ViewProjection = UnjitteredViewProjection = View * Projection;
    }

    /// <summary>Camera looking from <paramref name="position"/> along <paramref name="forward"/> (render axes).</summary>
    public void SetCamera(Vec3d position, Vector3 forward, Vector3 up)
    {
        CameraPosition = position;
        View = Matrix.CreateLookAt(Vector3.Zero, forward, up);
        Projection = UnjitteredProjection;
        Jitter = JitterPixels = Vector2.Zero;
        ViewProjection = UnjitteredViewProjection = View * Projection;
    }

    /// <summary>World position → camera-relative GPU position.</summary>
    public Vector3 Relative(Vec3d worldPosition)
    {
        var d = worldPosition - CameraPosition; // subtract in double, then narrow
        return new Vector3((float)d.X, (float)d.Y, (float)d.Z);
    }
}
