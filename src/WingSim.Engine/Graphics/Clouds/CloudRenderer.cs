using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Clouds;

/// <summary>Quality and look settings of <see cref="CloudRenderer"/>.</summary>
public sealed class CloudRendererSettings
{
    /// <summary>Ray-march steps across one layer segment (before the minimum step clamps it).</summary>
    public float StepsPerLayer { get; set; } = 64;

    /// <summary>
    /// Largest step growth with distance (step ≤ MinStep + StepGrowth · t). Rays grazing a layer top cross
    /// kilometres of it; coarser steps than ~1 % of the distance alias into ripples and haze.
    /// </summary>
    public float StepGrowth { get; set; } = 0.012f;

    /// <summary>Smallest march step near the camera, m (grows by at least 0.4 % of the distance).</summary>
    public float MinStep { get; set; } = 10;

    /// <summary>Clouds farther than this are not marched, m.</summary>
    public float MaxDistance { get; set; } = 150_000;

    /// <summary>Side of the cloud shadow map, texels.</summary>
    public int ShadowSize { get; set; } = 384;

    /// <summary>Ground width covered by the cloud shadow map, m.</summary>
    public float ShadowExtent { get; set; } = 50_000;

    /// <summary>Samples per shadow-map texel along the sun ray.</summary>
    public float ShadowSteps { get; set; } = 16;

    /// <summary>
    /// The shadow map is rebuilt in this many horizontal bands, one per frame, into a back buffer that
    /// replaces the visible map when complete (amortises its cost; clouds and sun move slowly). Eight bands: a map
    /// 133 ms old at 60 fps (9 m of approach at 70 m/s against 130 m texels) for half the GPU time of four.
    /// </summary>
    public int ShadowBands { get; set; } = 8;

    /// <summary>Droplet diameter for the HG + Draine phase function, µm (Jendersie &amp; d'Eon 2023: 5–50).</summary>
    public double DropletDiameter { get; set; } = 15;

    /// <summary>Scale of the isotropic sky/ground ambient term.</summary>
    public float AmbientScale { get; set; } = 0.8f;

    /// <summary>Strength of the Beer-Powder darkening of sunlit edges seen away from the sun (0–1).</summary>
    public float PowderStrength { get; set; } = 0.35f;

    /// <summary>
    /// Scale of the multiple-scattering octaves. Three octaves of single-scattering-shaped lobes miss most of
    /// the energy a thick cloud diffuses back, so they are boosted. Calibrated on a uniform stratocumulus deck
    /// (1 km, τ ≈ 30, sun 60° up; tools/parity/cloudstats, research 12): the two-stream reflectance
    /// R = (1 − g)τ / (2 + (1 − g)τ) ≈ 0.70 and transmittance ≈ 0.25–0.30 (g = 0.85), R + T ≈ 1 for a conservative
    /// scatterer. At 2 the deck reflected πL/E = 0.37 and transmitted 0.18 (45 % of the energy lost: grey clouds); at 4,
    /// 0.68 and 0.28. Lighting each cloud entry from just under its surface (no step shells) then darkened the base to
    /// 0.14: the deepest octave now diffuses (<see cref="OctaveDiffusion"/>), and at 3.7 the deck gives ≈ 0.68 / 0.28.
    /// </summary>
    public float ScatteringScale { get; set; } = 3.7f;

    /// <summary>
    /// Density contrast: the remapped noise density is multiplied by this before saturating (Clouds.fx
    /// Contrast), which gives cumulus their sharp edges and the optical depth that shades their flanks (1 = the
    /// soft raw remap, which read as uniformly lit cotton wool).
    /// </summary>
    public float DensityContrast { get; set; } = 4f;

    /// <summary>Octave weight a (Wrenninge 2017 multiple-scattering approximation).</summary>
    public float OctaveWeight { get; set; } = 0.75f;

    /// <summary>Octave extinction factor b: deeper octaves see less optical depth.</summary>
    public float OctaveExtinction { get; set; } = 0.4f;

    /// <summary>Octave anisotropy factor c: deeper octaves are more isotropic.</summary>
    public float OctaveAnisotropy { get; set; } = 0.45f;

    /// <summary>
    /// Diffusion coefficient of the deepest octave, k in 1 / (1 + k·τ) (two-stream transmittance, ¾(1 − g)): it carries
    /// the light diffused through a thick cloud to its base.
    /// </summary>
    public float OctaveDiffusion { get; set; } = 0.14f;

    /// <summary>
    /// Reconstruction pixels (half resolution) per march sample along each axis: 1 marches every pixel each
    /// frame; 2 marches one in four in a rotating 2×2 pattern (Horizon Zero Dawn) at a quarter of the cost.
    /// </summary>
    public int MarchStride { get; set; } = 2;

    /// <summary>
    /// Screen pixels per reconstruction pixel along each axis: 2 (half resolution, the game) or 1 (full resolution). With
    /// <see cref="MarchStride"/> 1 the full-resolution setting marches every pixel every frame: the reference the
    /// reconstruction is measured against (<c>--cloud-reference</c>, tools/parity/cloudedges.py), at about 16 times the
    /// march cost.
    /// </summary>
    public int ResolutionDivisor { get; set; } = 2;

    /// <summary>
    /// Screen rows the noise level of detail is chosen for (the angle one march texel covers: coarse volume, faded erosion
    /// and softened contrast where the fine noise would alias); 0 = the rows of the march target. The full-resolution
    /// reference sets the game's march rows so it draws the same clouds.
    /// </summary>
    public int DetailRows { get; set; }

    /// <summary>
    /// Whether the reconstruction keeps a history (always in the game). The full-resolution reference turns it off: every
    /// pixel is marched every frame, and a history would lag behind the motion by its memory (more at the reference's own
    /// resolution than at the game's, its blend growing with the motion in pixels), so the reference would not be one.
    /// </summary>
    public bool TemporalHistory { get; set; } = true;

    /// <summary>Weight of a fresh march sample against the clipped history (≈ 1/frames to converge).</summary>
    public float TemporalBlend { get; set; } = 0.2f;

    /// <summary>Half width of the YCoCg history clip box, in standard deviations of the fresh samples.</summary>
    public float ClipGamma { get; set; } = 1.25f;

    /// <summary>
    /// History blend added per pixel of screen motion (fast motion trusts fresh samples more). Kept small: the
    /// samples between the fresh ones of a frame are interpolated from the quarter-resolution march, and trusting
    /// them under motion turned hard cloud edges into stair steps of the march grid (the YCoCg clip box already
    /// keeps a moving history from ghosting).
    /// </summary>
    public float MotionBlend { get; set; } = 0.015f;

    /// <summary>
    /// Cloud closer than this (m) and in front of an opaque surface is integrated per pixel at full
    /// resolution (near pass): flying in or along a layer, the aircraft stays crisp and is only veiled.
    /// </summary>
    public float NearDistance { get; set; } = 600;

    /// <summary>Samples of the full-resolution near / edge segment.</summary>
    public float NearSteps { get; set; } = 8;

    /// <summary>Longest segment marched at full resolution on silhouette pixels with no matching low-res sample, m.</summary>
    public float EdgeMaxDistance { get; set; } = 30_000;

    /// <summary>Detail-noise tile size relative to the shape tile.</summary>
    public float DetailScaleRatio { get; set; } = 0.12f;

    /// <summary>Curl-noise domain warp amplitude, as a fraction of the shape-noise tile.</summary>
    public float WarpAmplitude { get; set; } = 0.06f;

    /// <summary>Shape-noise tile size divided by the curl-noise tile size.</summary>
    public float CurlRatio { get; set; } = 1.5f;

    /// <summary>How far the curl lookup slides (in curl tiles) from the base to the top of a layer.</summary>
    public float CurlHeightShift { get; set; } = 0.12f;

    /// <summary>Downwind lean of the layer top, as a fraction of the layer thickness (at most 3 km of it).</summary>
    public float ShearFraction { get; set; } = 0.2f;

    /// <summary>Seed of the 3D noise volumes.</summary>
    public int NoiseSeed { get; set; } = 1;

    /// <summary>Where generated noise volumes are cached (null: <see cref="CloudNoiseCache.DefaultDirectory"/>).</summary>
    public string? CacheDirectory { get; set; }
}

/// <summary>
/// Volumetric cloud renderer (docs/research/05 §4), plugged into the HDR frame through
/// <see cref="IVolumetricRenderer"/>. Per frame:
/// <list type="number">
/// <item>Near segment (camera → min(surface, <see cref="CloudRendererSettings.NearDistance"/>)) marched at half
/// resolution as a medium (mean extinction and source radiance), evaluated per pixel at full resolution
/// at the surface's exact distance: an aircraft in or beside cloud keeps crisp edges and is only veiled.</item>
/// <item>Far clouds ray marched beyond it at half resolution — every pixel, or a quarter of them in a rotating
/// 2×2 pattern as in Horizon Zero Dawn (Schneider &amp; Vos 2015) — bounded by the scene's linear depth.</item>
/// <item>Temporal reconstruction: reprojection along the cloud's own depth (the layer's through a gap) and the wind,
/// a Catmull-Rom history where the coverage changes, YCoCg variance clipping in a 3×3 neighbourhood, scene-depth
/// disocclusion rejection matched where each march ray went, motion-adaptive blend.</item>
/// <item>Depth-aware composite: a low-resolution sample only lands on pixels at its own scene depth; silhouette
/// pixels with no match take the matching texels around them, and only those with none in a 4×4 block are marched at
/// full resolution. The same pass writes the clouds' motion for the TAA, blended by their opacity with the
/// background's.</item>
/// </list>
/// Output is premultiplied pre-exposed in-scatter (rgb) and transmittance (a), <c>scene · T + L</c>. It also
/// renders a Beer shadow map of the clouds along the sun (<c>CloudsShadow.fxh</c>) for the scene lighting.
/// </summary>
/// <remarks>
/// Lighting: Beer–Powder, HG + Draine phase (Jendersie &amp; d'Eon 2023), multiple-scattering octaves
/// (Hillaire 2016), sun illuminance per altitude from the atmosphere model and ambient from the sky. The
/// cloud history uses its own un-jittered matrices, independent of any TAA projection jitter. The per-frame
/// path allocates nothing.
/// </remarks>
public sealed class CloudRenderer : IVolumetricRenderer, IDisposable
{
    private const int SunLutSize = 64;
    private const float SunLutMaxAltitude = 20_000f;
    private const int BlueNoiseSize = 64;
    private const int CurlSize = 128;
    private const int CoverageLutSize = 64;   // coverage thresholds (CoverageThresholds constants)

    private static readonly Point[] SubPixelOrder = [new(0, 0), new(1, 1), new(1, 0), new(0, 1)];

    private static readonly BlendState UnderBlend = new()
    {
        Name = "CloudUnder",
        ColorSourceBlend = Blend.DestinationAlpha,
        ColorDestinationBlend = Blend.One,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.SourceAlpha,
    };

    private static readonly BlendState CompositeBlend = new()
    {
        Name = "CloudComposite",
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.SourceAlpha,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    // Composite onto the scene colour (target 0) and the clouds' motion into the TAA motion target (target 1), written
    // where the shader's alpha is 1 and kept where it is 0.
    private static readonly BlendState CompositeMotionBlend = CreateCompositeMotionBlend();

    private static BlendState CreateCompositeMotionBlend()
    {
        var blend = new BlendState
        {
            Name = "CloudCompositeMotion",
            IndependentBlendEnable = true,
            ColorSourceBlend = Blend.One,
            ColorDestinationBlend = Blend.SourceAlpha,
            AlphaSourceBlend = Blend.Zero,
            AlphaDestinationBlend = Blend.One,
        };
        var motion = blend[1];
        motion.ColorSourceBlend = Blend.SourceAlpha;
        motion.ColorDestinationBlend = Blend.InverseSourceAlpha;
        motion.AlphaSourceBlend = Blend.Zero;
        motion.AlphaDestinationBlend = Blend.One;
        motion.ColorWriteChannels = ColorWriteChannels.All;
        return blend;
    }

    private readonly RenderTargetBinding[] _compositeTargets = new RenderTargetBinding[2];

    private static readonly BlendState MinBlend = new()
    {
        Name = "CloudDepthMin",
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.One,
        ColorBlendFunction = BlendFunction.Min,
        AlphaSourceBlend = Blend.One,
        AlphaDestinationBlend = Blend.One,
        AlphaBlendFunction = BlendFunction.Min,
    };

    private static readonly BlendState MultiplyBlend = new()
    {
        Name = "CloudMultiply",
        ColorSourceBlend = Blend.Zero,
        ColorDestinationBlend = Blend.SourceColor,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly CloudRendererSettings _settings;
    private readonly Texture3D _shape;
    private readonly Texture3D _shapeLow;
    private readonly Texture3D _detail;
    private readonly Texture2D _blueNoise;
    private readonly Texture2D _curl;
    private readonly float _baseCloudMean;
    private readonly Vector4[] _coverageThresholds = new Vector4[CoverageLutSize / 4];
    private readonly Texture2D _sunLut;
    private readonly HalfVector4[] _sunLutData = new HalfVector4[SunLutSize];
    private readonly RenderTarget2D[] _shadowMaps = new RenderTarget2D[2];
    private readonly VertexPositionTexture[] _triangle =
    [
        new(new Vector3(-1, 1, 0), new Vector2(0, 0)),
        new(new Vector3(3, 1, 0), new Vector2(2, 0)),
        new(new Vector3(-1, -3, 0), new Vector2(0, 2)),
    ];

    // Layer uniforms: [layer] for the shadow pass, also copied into the March* scalars per draw.
    private readonly Vector4[] _geom = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _profile = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _shapeParams = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _weather = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _weatherUv = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _hex = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _detailParams = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _warp = new Vector4[CloudLayers.MaxVolumetricLayers];
    // Draw order by altitude: volumetric layer index, or -1 for the cirrus sheet.
    private readonly int[] _order = new int[CloudLayers.MaxVolumetricLayers + 1];
    private int _orderCount;

    private readonly RenderTargetBinding[] _marchBindings = new RenderTargetBinding[2];
    private readonly RenderTargetBinding[][] _historyBindings = [new RenderTargetBinding[2], new RenderTargetBinding[2]];
    private RenderTarget2D? _march, _marchDepth, _nearMedium;
    private RenderTarget2D? _environment;
    private RenderTarget2D? _nearBlur; // near medium after the horizontal blur pass
    // Near medium accumulated over frames (Clouds.fx PS_NearTemporal), ping-pong; _nearResult is this frame's.
    private readonly RenderTarget2D?[] _nearHistory = new RenderTarget2D?[2];
    private RenderTarget2D? _nearResult;
    // Stands for the near medium when no view ray reaches a layer within NearDistance (cruise above the clouds, a
    // deck high above the runway): the near passes are skipped and their readers see clear air.
    private readonly Texture2D _nearClear;
    private bool _nearSkipped;
    private Rectangle _nearScissor;
    private static readonly RasterizerState ScissorRasterizer = new() { Name = "CloudNearBand", CullMode = CullMode.None, ScissorTestEnable = true };
    private int _nearIndex;
    private bool _nearHistoryValid;

    /// <summary>Texels across the cloud environment map (the IBL source's resolution).</summary>
    private const int EnvironmentSize = 128;

    /// <summary>Frames between cloud environment updates (clouds drift slowly; each update rebuilds the IBL).</summary>
    private const int EnvironmentInterval = 30;

    /// <summary>Steps per layer of the environment march.</summary>
    private const float EnvironmentSteps = 64;

    /// <summary>Longest environment ray, m (beyond it the clouds are a few pixels of the prefiltered map).</summary>
    private const float EnvironmentDistance = 60_000;
    private readonly RenderTarget2D?[] _history = new RenderTarget2D?[2];
    private readonly RenderTarget2D?[] _historyDepth = new RenderTarget2D?[2];
    private int _historyIndex;
    private bool _historyValid;
    private Vector2 _marchJitter;   // sub-texel offset of this frame's march rays (RenderMarch), for the reconstruction

    private Texture2D? _weatherTexture;
    private readonly Texture2D _skyDepth;
    private double _jitterPhase, _previousTime = double.NaN;
    private (double East, double North) _previousDrift;
    private int _previousLeadSlot = int.MinValue;
    private CloudLayers? _layers;
    private int _frame;
    private Matrix _previousViewProjection;
    private WingSim.Core.Mathematics.Vec3d _previousCamera;
    private double _sunLutElevation = double.NaN;
    private Vector3 _sunLutFallback;
    private WingSim.Core.Mathematics.Vec3d _camera;
    // Shadow map being sampled ("front") and being built band by band ("back"); centres are world positions.
    private int _shadowFront, _shadowBand;
    private bool _shadowFrontValid, _sunUp;
    // The layers' analytic sun transmittance (Atmosphere/CloudShadow.hlsli CloudShadowAnalytic): base, top, mean in-cloud
    // extinction and coverage per volumetric layer, this frame's sun and camera altitude.
    private readonly Vector4[] _shadowLayers = new Vector4[CloudLayers.MaxVolumetricLayers];
    private int _shadowLayerCount;
    private Vector4 _shadowSunNow;
    private ShadowFrame _front, _back;

    private struct ShadowFrame
    {
        public WingSim.Core.Mathematics.Vec3d Center;
        public Vector3 Right, Up, Sun;
        public float Start;
    }

    /// <summary>Loads (or generates and caches) the noise volumes and creates the GPU resources.</summary>
    /// <param name="device">Graphics device.</param>
    /// <param name="cloudsEffect">The compiled <c>Shaders/Clouds</c> effect.</param>
    /// <param name="settings">Quality settings (defaults when null).</param>
    public CloudRenderer(GraphicsDevice device, Effect cloudsEffect, CloudRendererSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(cloudsEffect);
        _device = device;
        _effect = cloudsEffect;
        _uniforms = new SceneUniforms(cloudsEffect);
        _settings = settings ?? new CloudRendererSettings();
        string cache = _settings.CacheDirectory ?? CloudNoiseCache.DefaultDirectory;

        var shape = CloudNoiseCache.LoadOrGenerate(cache, "shape", CloudNoise.ShapeSize, _settings.NoiseSeed, CloudNoise.GenerateShape);
        var detail = CloudNoiseCache.LoadOrGenerate(cache, "detail", CloudNoise.DetailSize, _settings.NoiseSeed, CloudNoise.GenerateDetail);
        _shape = CreateVolume(device, shape, CloudNoise.ShapeSize);
        var half = CloudNoise.Downsample(shape, CloudNoise.ShapeSize);
        _shapeLow = CreateVolume(device, CloudNoise.Downsample(half, CloudNoise.ShapeSize / 2), CloudNoise.ShapeSize / 4);
        _detail = CreateVolume(device, detail, CloudNoise.DetailSize);

        var blue = BlueNoise.Generate(BlueNoiseSize, _settings.NoiseSeed);
        var blueRgba = new Color[blue.Length];
        for (int i = 0; i < blue.Length; i++)
            blueRgba[i] = new Color(blue[i], blue[i], blue[i], blue[i]);
        _blueNoise = new Texture2D(device, BlueNoiseSize, BlueNoiseSize, false, SurfaceFormat.Color);
        _blueNoise.SetData(blueRgba);

        _sunLut = new Texture2D(device, SunLutSize, 1, false, SurfaceFormat.HalfVector4);

        _curl = new Texture2D(device, CurlSize, CurlSize, false, SurfaceFormat.Color);
        _curl.SetData(CloudNoise.GenerateCurl(CurlSize, _settings.NoiseSeed));
        var thresholds = CloudNoise.CoverageThresholds(shape, CoverageLutSize);
        _baseCloudMean = CloudNoise.BaseCloudMean(shape);
        for (int i = 0; i < _coverageThresholds.Length; i++)
            _coverageThresholds[i] = new Vector4(thresholds[4 * i], thresholds[4 * i + 1], thresholds[4 * i + 2], thresholds[4 * i + 3]);
        _skyDepth = new Texture2D(device, 1, 1, false, SurfaceFormat.Single);
        _nearClear = new Texture2D(device, 1, 1, false, SurfaceFormat.HalfVector4);
        _nearClear.SetData([new HalfVector4(0, 0, 0, 0)]);
        _skyDepth.SetData([1e9f]);
        for (int i = 0; i < 2; i++)
            _shadowMaps[i] = new RenderTarget2D(device, _settings.ShadowSize, _settings.ShadowSize, false, SurfaceFormat.HalfVector4,
                DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    /// <summary>Cloud state to draw; null draws nothing. A new weather field re-uploads the weather map.</summary>
    public CloudLayers? Layers
    {
        get => _layers;
        set
        {
            if (ReferenceEquals(value, _layers)) return;
            // A weather transition rebuilds the layers a few times a second over the same field: keep the
            // texture and the temporal history (only a new field or a different layer stack restarts them).
            bool sameField = value is not null && _layers is not null && ReferenceEquals(value.WeatherMap, _layers.WeatherMap)
                             && value.Volumetric.Length == _layers.Volumetric.Length && _weatherTexture is not null;
            _layers = value;
            if (sameField)
                return;
            _historyValid = false;
            _weatherTexture?.Dispose();
            _weatherTexture = null;
            if (value is null) return;
            _weatherTexture = new Texture2D(_device, CloudWeatherMap.Size, CloudWeatherMap.Size, false, SurfaceFormat.Color);
            _weatherTexture.SetData(value.WeatherMap.Rgba.ToArray());
        }
    }

    /// <summary>
    /// Direct-sun illuminance after the atmosphere (lux, not pre-exposed) as a function of altitude (m MSL)
    /// and sun elevation (rad): pink sunsets, and cloud tops still lit after ground sunset. When null,
    /// <see cref="RenderContext.SunColor"/> (the camera's) is used at every altitude.
    /// </summary>
    public Func<double, double, Vector3>? SunIlluminance { get; set; }

    /// <summary>Ground elevation, m MSL: rays also end on this sphere (outside the scene depth's reach).</summary>
    public float GroundAltitude { get; set; }

    /// <summary>
    /// Offset added to the camera's render position for the weather-map coordinates. When the render anchor
    /// moves (re-anchoring), subtract the jump of the render coordinates so the cloud field stays put on the ground.
    /// </summary>
    public WingSim.Core.Mathematics.Vec3d WeatherOrigin { get; set; }

    /// <summary>Darkens the opaque scene under the clouds (until scene shaders sample <see cref="ShadowMap"/>).</summary>
    public bool ShadowScene { get; set; } = true;

    /// <summary>
    /// Lower the frame's linear depth to the clouds' representative depth where they hide the scene, so a
    /// TAA resolve that reprojects with it moves cloud pixels with the clouds, not as infinitely far sky.
    /// The colour target is rebound by the frame afterwards.
    /// </summary>
    public bool WriteDepthForTaa { get; set; } = true;

    /// <summary>
    /// Simulation time of the frame, s: where the layers' fields have drifted to (<see cref="CloudLayers.FieldOffset"/>).
    /// The owner of the simulation clock sets it (WingSimGame: the session clock in flight, so the clouds drawn are the
    /// ones the aircraft flies through). The renderer does not advance it itself: both used to, and every cloud drifted
    /// at twice its layer's wind.
    /// </summary>
    public double Time { get; set; }

    /// <summary>Quarter-resolution result of the last <see cref="Render"/>: rgb in-scatter, a transmittance.</summary>
    public RenderTarget2D? Result => _history[_historyIndex];

    /// <summary>Quarter-resolution mean cloud distance along the view ray (m, R channel).</summary>
    public RenderTarget2D? ResultDepth => _historyDepth[_historyIndex];

    /// <summary>Beer shadow map (R: distance to first cloud, km; G: mean extinction, 1/km; B: max optical depth).</summary>
    public Texture2D ShadowMap => _shadowMaps[_shadowFront];

    /// <summary>Whether the shadow map holds valid data (sun above the horizon, volumetric layers present).</summary>
    public bool ShadowValid => _shadowFrontValid && _sunUp && _layers is { Volumetric.Length: > 0 };

    /// <summary>The weather-map texture of the current layers (rain shafts, fog), or null.</summary>
    public Texture2D? WeatherTexture => _weatherTexture;

    /// <summary>
    /// The convective layer that rains in shafts (Cb before TCu), with its weather-map uniforms of this frame
    /// (valid after <see cref="Render(in VolumetricFrameInputs)"/>): weather (1/tile, median, gain), weather uv at
    /// the camera, shape (erosion, cellularity, anvil, coverage) and the base altitude. False when there is none.
    /// </summary>
    public bool TryGetShaftLayer(out CloudType type, out Vector4 weather, out Vector4 weatherUv, out Vector4 shape, out float baseMsl)
    {
        type = default;
        weather = weatherUv = shape = default;
        baseMsl = 0;
        if (_layers is null)
            return false;
        var layers = _layers.Volumetric;
        int best = -1;
        for (int i = 0; i < layers.Length; i++)
        {
            if (layers[i].Type == CloudType.Cumulonimbus || (layers[i].Type == CloudType.ToweringCumulus && best < 0))
                best = i;
        }
        if (best < 0)
            return false;
        type = layers[best].Type;
        weather = _weather[best];
        weatherUv = _weatherUv[best];
        shape = _shapeParams[best];
        baseMsl = (float)layers[best].BaseMsl;
        return true;
    }

    /// <summary>Times the cloud passes when set (<c>--gpu-timing</c>, see <see cref="GpuProfiler"/>).</summary>
    public GpuProfiler? Profiler { get; set; }

    /// <inheritdoc />
    public void Render(in VolumetricFrameInputs inputs)
    {
        Render(inputs.Context, Time, inputs.LinearDepth);
    }

    /// <inheritdoc />
    public void Composite(in VolumetricFrameInputs inputs)
    {
        var ctx = inputs.Context;
        if (Result is null || _layers is null)
            return;
        Profiler?.Begin(GpuSection.CloudComposite);
        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;
        var p = _effect.Parameters;
        SetCorners(ctx, Vector2.Zero);
        if (ShadowScene && (ShadowValid || _shadowLayerCount > 0))
        {
            // Cloud shadow on the opaque scene, reconstructed from its linear depth: removes the direct-sun
            // share of the radiance (RenderContext.ShadowFactor), like the planar aircraft shadow does.
            ApplyShadowParameters(_effect);
            p["SceneDepthTexture"]?.SetValue(inputs.LinearDepth);
            p["ShadowFactor"]?.SetValue(ctx.ShadowFactor);
            _device.BlendState = MultiplyBlend;
            Draw("SceneShadow");
        }
        var target = Result;
        p["HistoryTexture"]?.SetValue(target);
        p["HistoryDepthTexture"]?.SetValue(ResultDepth);
        p["SceneDepthTexture"]?.SetValue(inputs.LinearDepth);
        p["TargetSize"]?.SetValue(new Vector4(target.Width, target.Height, 1f / target.Width, 1f / target.Height));
        p["NearParams"]?.SetValue(new Vector4(_settings.NearSteps, _settings.EdgeMaxDistance,
            inputs.Width / (float)BlueNoiseSize, inputs.Height / (float)BlueNoiseSize));
        p["NearMediumTexture"]?.SetValue(NearTexture);
        ApplyShadowParameters(_effect);
        // Near segment per pixel over the depth-aware far clouds, in one full-resolution pass that also marches the edge
        // pixels and, with the TAA, writes the clouds' own screen motion (camera and wind) where they hide the scene into
        // the motion target (the TAA otherwise reprojects them as static at their depth and smears them as they drift,
        // research 08 9.3).
        bool merged = WriteDepthForTaa && inputs.Motion is not null && inputs.SceneColor is not null;
        if (merged)
        {
            _compositeTargets[0] = new RenderTargetBinding(inputs.SceneColor);
            _compositeTargets[1] = new RenderTargetBinding(inputs.Motion);
            _device.SetRenderTargets(_compositeTargets);
            _device.BlendState = CompositeMotionBlend;
            Draw("CompositeMotion");
        }
        else
        {
            _device.BlendState = CompositeBlend;
            Draw("Composite");
        }

        // Representative cloud depth (from the reconstruction) into the frame's linear depth, for the TAA
        // resolve's reprojection. The frame rebinds its colour target afterwards.
        if (WriteDepthForTaa && inputs.LinearDepth is RenderTarget2D linearDepth)
        {
            _device.SetRenderTarget(linearDepth);
            _device.BlendState = MinBlend;
            Profiler?.Begin(GpuSection.CloudDepthMerge);
            Draw("DepthMerge");
            Profiler?.End(GpuSection.CloudDepthMerge);
        }
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = rasterizer;
        Profiler?.End(GpuSection.CloudComposite);
    }

    /// <summary>
    /// Renders the clouds for this frame into <see cref="Result"/> (switches render targets).
    /// <paramref name="time"/> (s) drifts the layers with their wind. <paramref name="sceneLinearDepth"/>, if
    /// given, is the opaque scene's view depth in metres (≥ 1e8 = sky) at any resolution: rays stop there.
    /// </summary>
    public RenderTarget2D? Render(RenderContext ctx, double time, Texture2D? sceneLinearDepth = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _camera = ctx.CameraPosition;
        if (_layers is null || (_layers.Volumetric.Length == 0 && _layers.Cirrus is null))
            return null;

        EnsureTargets(sceneLinearDepth?.Width ?? ctx.ViewportSize.X, sceneLinearDepth?.Height ?? ctx.ViewportSize.Y);
        UploadLayers(ctx, time);
        // Advection of the cloud field since the last frame (render axes: x east, z south), for reprojection: the
        // change of the lowest layer's integrated drift (continuous across weather updates, CloudLayers.ContinueDrift).
        // Another lead layer (one appeared or cleared below) has an unrelated field: no advection for that frame.
        var lead = _layers.Volumetric.Length > 0 ? _layers.FieldOffset(0, time) : _layers.CirrusOffset(time);
        int leadSlot = _layers.Volumetric.Length > 0 ? _layers.Volumetric[0].FieldSlot ?? 0 : -1;
        var advection = double.IsNaN(_previousTime) || leadSlot != _previousLeadSlot
            ? (0.0, 0.0) : (lead.East - _previousDrift.East, lead.North - _previousDrift.North);
        _effect.Parameters["WindDelta"]?.SetValue(new Vector3((float)advection.Item1, 0, (float)(-advection.Item2)));
        _previousDrift = lead;
        _previousLeadSlot = leadSlot;
        UpdateSunLut(ctx);
        SetFrameParameters(ctx, sceneLinearDepth);

        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;

        var profiler = Profiler;
        profiler?.Begin(GpuSection.CloudShadowMap);
        RenderShadowMap(ctx);
        profiler?.End(GpuSection.CloudShadowMap);
        // Near segment first: the far march skips pixels it already makes opaque.
        profiler?.Begin(GpuSection.CloudNear);
        RenderNearMedium(ctx);
        profiler?.End(GpuSection.CloudNear);
        profiler?.Begin(GpuSection.CloudMarch);
        RenderMarch(ctx);
        profiler?.End(GpuSection.CloudMarch);
        profiler?.Begin(GpuSection.CloudReconstruction);
        RenderTemporal(ctx);
        profiler?.End(GpuSection.CloudReconstruction);
        if (_frame % EnvironmentInterval == 0)
        {
            profiler?.Begin(GpuSection.CloudEnvironment);
            RenderEnvironment(ctx);
            profiler?.End(GpuSection.CloudEnvironment);
        }

        _device.SetRenderTarget(null);
        _device.RasterizerState = rasterizer;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.BlendState = BlendState.Opaque;

        _previousViewProjection = ctx.UnjitteredViewProjection;
        _previousCamera = ctx.CameraPosition;
        _previousTime = time;
        _frame++;
        // Golden-ratio (R1) sequence accumulated in double: well distributed and never wraps.
        _jitterPhase = (_jitterPhase + 0.6180339887498949) % 1.0;
        return Result;
    }

    /// <summary>
    /// Sets the <c>CloudShadow*</c> parameters of <c>CloudsShadow.fxh</c> on another effect (terrain, aircraft)
    /// so it can call <c>CloudShadow(cameraRelativePosition)</c>. Valid for the camera of the last <see cref="Render"/>.
    /// </summary>
    public void ApplyShadowParameters(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        var c = _front.Center - _camera;
        p["CloudShadowTexture"]?.SetValue(_shadowMaps[_shadowFront]);
        p["CloudShadowCenter"]?.SetValue(new Vector3((float)c.X, (float)c.Y, (float)c.Z));
        p["CloudShadowRight"]?.SetValue(_front.Right);
        p["CloudShadowUp"]?.SetValue(_front.Up);
        p["CloudShadowSun"]?.SetValue(_front.Sun);
        int analytic = _layers is { Volumetric.Length: > 0 } ? _shadowLayerCount : 0;
        p["CloudShadowParams"]?.SetValue(new Vector4(1f / _settings.ShadowExtent, _front.Start, ShadowValid ? 1f : 0f, analytic));
        p["CloudShadowSunNow"]?.SetValue(_shadowSunNow);
        p["CloudShadowLayer"]?.SetValue(_shadowLayers);
    }

    /// <inheritdoc />
    public void ApplyTransmittanceParameters(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        bool valid = _layers is { Volumetric.Length: > 0 } && Result is not null && ResultDepth is not null;
        p["CloudFarTexture"]?.SetValue(valid ? Result : null);
        p["CloudFarDepthTexture"]?.SetValue(valid ? ResultDepth : null);
        p["CloudNearTexture"]?.SetValue(valid ? NearTexture : null);
        p["CloudTransmittanceParams"]?.SetValue(new Vector4(_settings.NearDistance, valid ? 1f : 0f, 0f, 0f));
    }

    // ---- Passes --------------------------------------------------------------------------------------

    private void RenderShadowMap(RenderContext ctx)
    {
        var sun = ctx.SunDirection;
        _sunUp = sun.Y > 0.02f;
        if (_layers!.Volumetric.Length == 0 || !_sunUp)
        {
            _shadowFrontValid = false;
            _shadowBand = 0;
            return;
        }

        if (_shadowBand == 0)
        {
            // New build: orthographic basis along the sun, centre snapped to whole texels in that basis so
            // the map does not shimmer as the camera moves.
            var right = MathF.Abs(sun.Y) > 0.999f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(Vector3.Up, sun));
            var up = Vector3.Cross(sun, right);
            double texel = _settings.ShadowExtent / _settings.ShadowSize;
            var cam = ctx.CameraPosition;
            double cr = cam.X * right.X + cam.Y * right.Y + cam.Z * right.Z;
            double cu = cam.X * up.X + cam.Y * up.Y + cam.Z * up.Z;
            double dr = cr - Math.Floor(cr / texel) * texel, du = cu - Math.Floor(cu / texel) * texel;
            _back.Center = cam - new WingSim.Core.Mathematics.Vec3d(right.X * dr + up.X * du, right.Y * dr + up.Y * du, right.Z * dr + up.Z * du);
            _back.Right = right;
            _back.Up = up;
            _back.Sun = sun;
            _back.Start = (float)ShadowStart(ctx.CameraAltitude, _layers.Volumetric[^1].TopMsl, sun.Y);
        }

        var c = _back.Center - ctx.CameraPosition;
        var p = _effect.Parameters;
        p["ShadowCenter"]?.SetValue(new Vector3((float)c.X, (float)c.Y, (float)c.Z));
        p["ShadowRight"]?.SetValue(_back.Right);
        p["ShadowUp"]?.SetValue(_back.Up);
        p["ShadowSun"]?.SetValue(_back.Sun);
        p["ShadowParams"]?.SetValue(new Vector4(_settings.ShadowExtent, _back.Start, _settings.ShadowSteps, 0));

        // A first map (or one after the sun came up) is built in a single frame; later ones band by band.
        int bands = _shadowFrontValid ? Math.Max(1, _settings.ShadowBands) : 1;
        int size = _settings.ShadowSize;
        int y0 = _shadowBand * size / bands, y1 = (_shadowBand + 1) * size / bands;
        _device.SetRenderTarget(_shadowMaps[_shadowFront ^ 1]);
        _device.Viewport = new Viewport(0, y0, size, y1 - y0);
        p["ShadowUvRect"]?.SetValue(new Vector4(0, y0 / (float)size, 1, (y1 - y0) / (float)size));
        _device.BlendState = BlendState.Opaque;
        Draw("Shadow");

        if (++_shadowBand >= bands)
        {
            _shadowBand = 0;
            _shadowFront ^= 1;
            _front = _back;
            _shadowFrontValid = true;
        }
    }

    /// <summary>Earth radius of the cloud shells, m (Clouds.fx EarthRadius).</summary>
    private const double ShellEarthRadius = 6_360_000;

    /// <summary>
    /// Distance along the sun from the camera at which the shadow map's rays start, m: where the sun ray from the
    /// camera has risen 1 km above the highest layer top, on the spherical Earth. A grazing sun's ray climbs with the
    /// curvature as much as with its elevation (at 2° it leaves a 2.7 km deck only ≈ 60 km away): the old
    /// (top + 1 km) / max(sin h, 0.1) started the rays inside an overcast below 6° of sun, so the map missed the deck
    /// between its start and the sun (research 14 FECHA 4.12).
    /// </summary>
    internal static double ShadowStart(double cameraAltitude, double topMsl, double sinSun)
    {
        double r0 = ShellEarthRadius + cameraAltitude, rt = ShellEarthRadius + Math.Max(topMsl + 1000, cameraAltitude + 1000);
        double s = Math.Clamp(sinSun, -1, 1);
        double t = -r0 * s + Math.Sqrt(r0 * r0 * s * s + rt * rt - r0 * r0);
        return Math.Clamp(t, 1000, MaxShadowStart);
    }

    /// <summary>Farthest shadow-map start, m (the depths are stored in kilometres, half floats: 0.25 km steps at 500 km).</summary>
    private const double MaxShadowStart = 500_000;

    /// <summary>
    /// Mean extinction inside a layer's clouds, 1/m: the genus peak times the mean of its vertical profile (the analytic
    /// shadow's σ̄; CloudLayers.Extinction is σmax·P(h)·w).
    /// </summary>
    internal static double MeanInCloudExtinction(in CloudTypeProfile profile)
    {
        const int n = 32;
        double sum = 0;
        for (int k = 0; k < n; k++)
            sum += profile.Height((k + 0.5) / n);
        return profile.SigmaMax * sum / n;
    }

    private void RenderMarch(RenderContext ctx)
    {
        var sub = SubPixel();
        var target = _history[0]!;
        // March texel q stands for reconstruction pixel q·stride + sub: shift the rays (and depth reads) there,
        // plus a sub-texel jitter (R2 sequence over the visits of that pixel) so the temporal reconstruction
        // integrates each pixel's area instead of point-sampling its centre. Without it cloud edges were aliased
        // at half resolution, which the bilinear upsample turned into 2-pixel stair steps.
        float shift = 0.5f - 0.5f * Stride;
        long visit = _frame / (Stride * Stride);
        float jx = (float)((0.5 + visit * 0.7548776662466927) % 1.0) - 0.5f;
        float jy = (float)((0.5 + visit * 0.5698402909980532) % 1.0) - 0.5f;
        _marchJitter = new Vector2(jx, jy);
        SetCorners(ctx, new Vector2((sub.X + shift + jx) / target.Width, (sub.Y + shift + jy) / target.Height));

        _device.SetRenderTargets(_marchBindings);
        _device.Clear(ClearOptions.Target, new Vector4(0, 0, 0, 1), 1, 0);
        _device.BlendState = UnderBlend;

        var p = _effect.Parameters;
        // Front-to-back per pixel: upward rays meet the layers in ascending order, downward in descending.
        for (int pass = 0; pass < 2; pass++)
        {
            bool upward = pass == 0;
            p["MarchDirection"]?.SetValue(upward ? 1f : -1f);
            for (int j = 0; j < _orderCount; j++)
            {
                int layer = _order[upward ? j : _orderCount - 1 - j];
                if (layer < 0)
                {
                    Draw("MarchCirrus");
                    continue;
                }
                p["MarchGeom"]?.SetValue(_geom[layer]);
                p["MarchProfile"]?.SetValue(_profile[layer]);
                p["MarchShape"]?.SetValue(_shapeParams[layer]);
                p["MarchWeather"]?.SetValue(_weather[layer]);
                p["MarchWeatherUv"]?.SetValue(_weatherUv[layer]);
                p["MarchHex"]?.SetValue(_hex[layer]);
                p["MarchDetail"]?.SetValue(_detailParams[layer]);
                p["MarchWarp"]?.SetValue(_warp[layer]);
                Draw("MarchLayer");
            }
        }
    }

    private void RenderTemporal(RenderContext ctx)
    {
        var sub = SubPixel();
        int previous = _historyIndex;
        _historyIndex ^= 1;
        var target = _history[_historyIndex]!;

        var delta = ctx.CameraPosition - _previousCamera;
        bool valid = _historyValid && delta.Length < 2_000 && _settings.TemporalHistory;
        var p = _effect.Parameters;
        SetCorners(ctx, Vector2.Zero);
        p["MarchTexture"]?.SetValue(_march);
        p["MarchDepthTexture"]?.SetValue(_marchDepth);
        p["HistoryTexture"]?.SetValue(_history[previous]);
        p["HistoryDepthTexture"]?.SetValue(_historyDepth[previous]);
        var m = _previousViewProjection;
        p["PreviousViewProjection"]?.SetValue(m);
        p["CameraDelta"]?.SetValue(new Vector3((float)delta.X, (float)delta.Y, (float)delta.Z));
        p["TemporalParams"]?.SetValue(new Vector4(sub.X, sub.Y, valid ? 1f : 0f, _settings.TemporalBlend));
        p["TemporalParams2"]?.SetValue(new Vector4(Stride, _settings.ClipGamma, _settings.MotionBlend, 0));
        p["MarchJitter"]?.SetValue(_marchJitter);
        p["MarchSize"]?.SetValue(new Vector4(_march!.Width, _march.Height, 1f / _march.Width, 1f / _march.Height));
        p["TargetSize"]?.SetValue(new Vector4(target.Width, target.Height, 1f / target.Width, 1f / target.Height));

        _device.SetRenderTargets(_historyBindings[_historyIndex]);
        _device.BlendState = BlendState.Opaque;
        Draw("Temporal");
        _historyValid = true;
    }

    private Texture2D? NearTexture => _nearSkipped ? _nearClear : _nearResult ?? _nearMedium;

    // The bound near target: cleared to clear air and scissored to the band of rows that can see a layer (NearRows).
    private void BeginNearBand(bool band)
    {
        if (!band)
            return;
        _device.Clear(Color.Transparent);
        _device.ScissorRectangle = _nearScissor;
        _device.RasterizerState = ScissorRasterizer;
    }

    // The screen rows (0 = top … 1 = bottom) whose rays can reach a volumetric layer within NearDistance, or false when
    // none can. Each of 33 rows is tested at 5 points across the screen: the ray's vertical component bounds how far the
    // near segment climbs or descends (Earth's curvature over 600 m, 3 cm, is far inside the 5 % margin); the band is
    // widened by one row on each side.
    private bool NearRows(RenderContext ctx, out float top, out float bottom)
    {
        const int Rows = 32;
        float ty = MathF.Tan(ctx.FieldOfView * 0.5f);
        float tx = ty * ctx.AspectRatio;
        var cameraToWorld = Matrix.Transpose(ctx.View);
        float reach = _settings.NearDistance * 1.05f;
        int first = -1, last = -1;
        for (int j = 0; j <= Rows; j++)
        {
            bool needed = false;
            for (int i = 0; i <= 4 && !needed; i++)
            {
                var r = Vector3.Normalize(Vector3.TransformNormal(new Vector3(tx * (i * 0.5f - 1f), ty * (1f - 2f * j / Rows), -1f), cameraToWorld));
                float end = ctx.CameraAltitude + reach * r.Y;
                float lowest = MathF.Min(ctx.CameraAltitude, end), highest = MathF.Max(ctx.CameraAltitude, end);
                foreach (var layer in _layers!.Volumetric)
                {
                    if (highest > layer.BaseMsl && lowest < layer.TopMsl)
                    {
                        needed = true;
                        break;
                    }
                }
            }
            if (needed)
            {
                if (first < 0)
                    first = j;
                last = j;
            }
        }
        top = Math.Max(first - 1, 0) / (float)Rows;
        bottom = Math.Min(last + 1, Rows) / (float)Rows;
        return first >= 0;
    }

    private void RenderNearMedium(RenderContext ctx)
    {
        if (_layers!.Volumetric.Length == 0)
            return;
        _nearSkipped = !NearRows(ctx, out float bandTop, out float bandBottom);
        if (_nearSkipped)
        {
            _nearHistoryValid = false;
            _effect.Parameters["NearMediumTexture"]?.SetValue(_nearClear);
            return;
        }
        // Only the rows whose rays can reach a layer are drawn (a deck above the runway touches the top of the view):
        // the targets are cleared to clear air and the passes are scissored to the band.
        bool band = bandTop > 0f || bandBottom < 1f;
        if (band)
        {
            int y0 = (int)MathF.Floor(bandTop * _nearMedium!.Height), y1 = (int)MathF.Ceiling(bandBottom * _nearMedium.Height);
            _nearScissor = new Rectangle(0, y0, _nearMedium.Width, Math.Max(y1 - y0, 1));
        }
        var p = _effect.Parameters;
        SetCorners(ctx, Vector2.Zero);
        ApplyShadowParameters(_effect);
        p["NearParams"]?.SetValue(new Vector4(_settings.NearSteps, _settings.EdgeMaxDistance,
            _nearMedium!.Width / (float)BlueNoiseSize, _nearMedium.Height / (float)BlueNoiseSize));
        _device.SetRenderTarget(_nearMedium);
        _device.BlendState = BlendState.Opaque;
        BeginNearBand(band);
        Draw("NearMedium");
        // Denoise (see Clouds.fx PS_NearBlur): horizontal into _nearBlur, vertical back into _nearMedium.
        Profiler?.Begin(GpuSection.CloudNearBlur);
        p["NearBlurInput"]?.SetValue(_nearMedium);
        p["NearBlurStep"]?.SetValue(new Vector2(1f / _nearMedium!.Width, 0f));
        _device.SetRenderTarget(_nearBlur);
        BeginNearBand(band);
        Draw("NearBlur");
        p["NearBlurInput"]?.SetValue(_nearBlur);
        p["NearBlurStep"]?.SetValue(new Vector2(0f, 1f / _nearMedium!.Height));
        _device.SetRenderTarget(_nearMedium);
        BeginNearBand(band);
        Draw("NearBlur");
        Profiler?.End(GpuSection.CloudNearBlur);

        // Accumulate (see Clouds.fx PS_NearTemporal), reprojecting with last frame's camera and scene depth.
        int previous = _nearIndex;
        _nearIndex ^= 1;
        var delta = ctx.CameraPosition - _previousCamera;
        var m = _previousViewProjection;
        p["PreviousViewProjection"]?.SetValue(m);
        p["CameraDelta"]?.SetValue(new Vector3((float)delta.X, (float)delta.Y, (float)delta.Z));
        p["TargetSize"]?.SetValue(new Vector4(_nearMedium!.Width, _nearMedium.Height, 1f / _nearMedium.Width, 1f / _nearMedium.Height));
        p["NearBlurInput"]?.SetValue(_nearMedium);
        p["HistoryTexture"]?.SetValue(_nearHistory[previous]);
        p["HistoryDepthTexture"]?.SetValue(_historyDepth[_historyIndex]);
        bool valid = _nearHistoryValid && _historyValid && delta.Length < 2_000;
        p["NearTemporalParams"]?.SetValue(new Vector4(valid ? 1f : 0f, NearTemporalBlend, NearBoxWidening, 0f));
        _nearResult = _nearHistory[_nearIndex];
        _device.SetRenderTarget(_nearResult);
        BeginNearBand(band);
        Profiler?.Begin(GpuSection.CloudNearTemporal);
        Draw("NearTemporal");
        Profiler?.End(GpuSection.CloudNearTemporal);
        _device.RasterizerState = RasterizerState.CullNone;
        _nearHistoryValid = true;
        p["NearMediumTexture"]?.SetValue(_nearResult);
    }

    /// <inheritdoc />
    public void InvalidateHistory()
    {
        _historyValid = false;
        _nearHistoryValid = false;
    }

    /// <inheritdoc />
    public void RestartSequences()
    {
        InvalidateHistory();
        _frame = 0;
        _jitterPhase = 0;
    }

    /// <summary>Weight of this frame's near medium in the accumulation (≈ 1 / frames averaged).</summary>
    private const float NearTemporalBlend = 0.15f;

    /// <summary>Widening of the near history's clip box, as a share of the neighbourhood's range.</summary>
    private const float NearBoxWidening = 0.25f;

    /// <summary>
    /// The clouds seen from the camera in every direction (octahedral, rgb = in-scattered radiance pre-exposed with
    /// <see cref="EnvironmentPreExposure"/>, a = transmittance), for the image-based lighting; null without layers.
    /// </summary>
    public Texture2D? EnvironmentClouds { get; private set; }

    /// <summary>Incremented whenever <see cref="EnvironmentClouds"/> is redrawn.</summary>
    public int EnvironmentVersion { get; private set; }

    /// <summary>Pre-exposure the environment map was rendered with.</summary>
    public float EnvironmentPreExposure { get; private set; } = 1f;

    private void RenderEnvironment(RenderContext ctx)
    {
        if (_layers!.Volumetric.Length == 0)
        {
            EnvironmentClouds = null;
            return;
        }
        _environment ??= new RenderTarget2D(_device, EnvironmentSize, EnvironmentSize, false, SurfaceFormat.HalfVector4,
            DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        var p = _effect.Parameters;
        ApplyShadowParameters(_effect);
        p["NearParams"]?.SetValue(new Vector4(EnvironmentSteps, _settings.EdgeMaxDistance, 1f, 1f));
        p["EnvParams"]?.SetValue(new Vector4(EnvironmentDistance, 0f, 0f, 0f));
        _device.SetRenderTarget(_environment);
        _device.BlendState = BlendState.Opaque;
        Draw("CloudEnvironment");
        EnvironmentClouds = _environment;
        EnvironmentPreExposure = ctx.PreExposure;
        EnvironmentVersion++;
    }

    private int Stride => Math.Clamp(_settings.MarchStride, 1, 2);

    private Point SubPixel() => Stride == 1 ? Point.Zero : SubPixelOrder[_frame & 3];

    private void Draw(string technique)
    {
        _effect.CurrentTechnique = _effect.Techniques[technique];
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserPrimitives(PrimitiveType.TriangleList, _triangle, 0, 1);
        }
    }

    // ---- Parameters ----------------------------------------------------------------------------------

    private void SetCorners(RenderContext ctx, Vector2 uvOffset)
    {
        float ty = MathF.Tan(ctx.FieldOfView * 0.5f);
        float tx = ty * ctx.AspectRatio;
        var cameraToWorld = Matrix.Transpose(ctx.View); // rotation-only view: inverse == transpose
        var p = _effect.Parameters;
        p["CornerTopLeft"]?.SetValue(Vector3.TransformNormal(new Vector3(-tx, ty, -1f), cameraToWorld));
        p["CornerTopRight"]?.SetValue(Vector3.TransformNormal(new Vector3(tx, ty, -1f), cameraToWorld));
        p["CornerBottomLeft"]?.SetValue(Vector3.TransformNormal(new Vector3(-tx, -ty, -1f), cameraToWorld));
        p["CornerBottomRight"]?.SetValue(Vector3.TransformNormal(new Vector3(tx, -ty, -1f), cameraToWorld));
        p["RayUvOffset"]?.SetValue(uvOffset);
    }

    private void SetFrameParameters(RenderContext ctx, Texture2D? sceneLinearDepth)
    {
        var p = _effect.Parameters;
        _uniforms.Apply(ctx); // Common.fxh: sun, ambient, sky-view tables, haze, pre-exposure
        p["GroundAltitude"]?.SetValue(GroundAltitude);
        // March no farther than the haze lets anything through (horizontal-ray optical depth 4, i.e. 2 %
        // transmittance, at the camera altitude): low down that is ~40 km, at cruise the full distance.
        float haze = ctx.FogDensity * MathF.Exp(-MathF.Max(ctx.CameraAltitude, 0f) / ctx.FogHeight);
        float hazeLimit = haze > 0f ? 4f / haze : float.MaxValue;
        p["MaxDistance"]?.SetValue(Math.Clamp(hazeLimit, 30_000f, _settings.MaxDistance));
        // Golden-ratio sequence decorrelates the blue-noise jitter between frames.
        float temporalOffset = (float)_jitterPhase;
        p["MarchParams"]?.SetValue(new Vector4(temporalOffset, _settings.StepsPerLayer, _settings.MinStep, _settings.StepGrowth));
        p["BlueNoiseScale"]?.SetValue(new Vector2(_march!.Width / (float)BlueNoiseSize, _march.Height / (float)BlueNoiseSize));
        p["UseSceneDepth"]?.SetValue(sceneLinearDepth is null ? 0f : 1f);
        // The near passes have no history of their own: with the frame's TAA active its resolve averages a
        // per-frame jitter; without it a fixed blue-noise dither is steadier than flickering noise.
        p["NearJitterOffset"]?.SetValue(ctx.JitterPixels != Vector2.Zero ? temporalOffset : 0f);
        // No near pass without volumetric layers: the far march then starts at the camera.
        p["NearDistance"]?.SetValue(_layers!.Volumetric.Length > 0 ? _settings.NearDistance : 0f);
        p["FootprintAngle"]?.SetValue(2f * MathF.Tan(ctx.FieldOfView * 0.5f) / (_settings.DetailRows > 0 ? _settings.DetailRows : _march!.Height));
        p["SceneDepthTexture"]?.SetValue(sceneLinearDepth ?? _skyDepth);

        p["PhaseParams"]?.SetValue(PhaseParameters(_settings.DropletDiameter));
        p["LightParams"]?.SetValue(new Vector4(_settings.AmbientScale, _settings.PowderStrength, _settings.ScatteringScale, 1f));
        p["OctaveParams"]?.SetValue(new Vector4(_settings.OctaveWeight, _settings.OctaveExtinction, _settings.OctaveAnisotropy, _settings.OctaveDiffusion));
        p["DensityContrast"]?.SetValue(_settings.DensityContrast);
        // The sun table holds lux; the shader applies this frame's pre-exposure.
        p["SunLutTexture"]?.SetValue(_sunLut);
        p["SunLutParams"]?.SetValue(new Vector4(1f / SunLutMaxAltitude, _sunLit ? ctx.PreExposure * 1000f : 0f, (SunLutSize - 1f) / SunLutSize, 0.5f / SunLutSize));

        p["ShapeTexture"]?.SetValue(_shape);
        p["ShapeLowTexture"]?.SetValue(_shapeLow);
        p["DetailTexture"]?.SetValue(_detail);
        p["WeatherTexture"]?.SetValue(_weatherTexture);
        p["BlueNoiseTexture"]?.SetValue(_blueNoise);
        p["CurlTexture"]?.SetValue(_curl);
        p["CoverageThresholds"]?.SetValue(_coverageThresholds);
        p["BaseCloudMean"]?.SetValue(_baseCloudMean);
        p["WarpParams"]?.SetValue(new Vector4(_settings.WarpAmplitude, _settings.CurlRatio, 0, _settings.CurlHeightShift));
    }

    /// <summary>
    /// HG + Draine parameters for droplet diameter <paramref name="d"/> (µm), Jendersie &amp; d'Eon 2023 fit:
    /// (g_HG, g_D, α, w_D).
    /// </summary>
    public static Vector4 PhaseParameters(double d)
    {
        d = Math.Clamp(d, 5, 50);
        double gHg = Math.Exp(-0.0990567 / (d - 1.67154));
        double gD = Math.Exp(-2.20679 / (d + 3.91029) - 0.428934);
        double alpha = Math.Exp(3.62489 - 8.29288 / (d + 5.52825));
        double wD = Math.Exp(-0.599085 / (d - 0.641583) - 0.665888);
        return new Vector4((float)gHg, (float)gD, (float)alpha, (float)wD);
    }

    private void UploadLayers(RenderContext ctx, double time)
    {
        var layers = _layers!;
        var cam = ctx.CameraPosition + WeatherOrigin; // render space: x east, y up, z south; continuous across re-anchoring
        var volumetric = layers.Volumetric;
        for (int i = 0; i < CloudLayers.MaxVolumetricLayers; i++)
        {
            if (i >= volumetric.Length)
            {
                // Unused slots sit far above everything so the shadow pass never selects them.
                _geom[i] = new Vector4(1e6f, 1e6f + 1, 1, 0);
                _shadowLayers[i] = Vector4.Zero;
                continue;
            }
            var l = volumetric[i];
            var prof = CloudLayers.Profile(l.Type);
            double tile = CloudLayers.WeatherTileSize(prof);
            var (offU, offV) = CloudWeatherMap.LayerOffset(l.FieldSlot ?? i);
            // The field's drift integrated by the weather (CloudLayers.FieldOffset), the same the physics samples.
            var (driftEast, driftNorth) = layers.FieldOffset(i, time);
            double u0 = (cam.X - driftEast) / tile + offU;
            double v0 = (-cam.Z - driftNorth) / tile + offV;
            double shapeScale = prof.ShapeScale;
            double detailScale = shapeScale * _settings.DetailScaleRatio;
            double ex = cam.X - driftEast, sz = cam.Z + driftNorth;

            _geom[i] = new Vector4((float)l.BaseMsl, (float)l.TopMsl, (float)(1.0 / l.Thickness), (float)prof.SigmaMax);
            _shadowLayers[i] = new Vector4((float)l.BaseMsl, (float)l.TopMsl, (float)MeanInCloudExtinction(prof), (float)l.Coverage);
            _profile[i] = new Vector4((float)prof.ProfileA, (float)prof.ProfileB, (float)prof.ProfileC, (float)prof.ProfileD);
            _shapeParams[i] = new Vector4((float)prof.Erosion, (float)prof.Cellularity, (float)prof.Anvil, (float)l.Coverage);
            _weather[i] = new Vector4((float)(1.0 / tile), (float)layers.FieldMedian(i), (float)layers.FieldGain(i), (float)(1.0 / shapeScale));
            _weatherUv[i] = new Vector4(Frac(u0), Frac(v0),
                Frac(u0 * CloudWeatherMap.LargeScale + 0.31), Frac(v0 * CloudWeatherMap.LargeScale + 0.73));
            // The camera in the skewed triangle grid that tiles the shape noise without repeats (Clouds.fx TilingAt;
            // vertices one shape tile apart), modulo 1024 vertices so the float keeps sub-metre precision; the
            // vertex hash wraps at the same period, so the wrap is seamless. z seeds the layer's vertex hash.
            double gx = ex / shapeScale, gz = sz / shapeScale;
            _hex[i] = new Vector4(Mod1024(gx - 0.57735026918962576 * gz), Mod1024(1.1547005383792515 * gz), i, 0);
            // Detail-noise coordinates are rotated (CloudNoise.DetailRotation): the camera part of the offset is the
            // rotated, drifted camera position modulo the tile, computed in double.
            _detailParams[i] = RotatedOffset(CloudNoise.DetailRotation, ex, sz, detailScale, (float)(1.0 / detailScale));
            // Wind shear leans the tops downwind (calm: a light westerly so towers are never perfectly upright).
            double windLength = Math.Sqrt(l.WindEast * l.WindEast + l.WindNorth * l.WindNorth);
            double dirE = windLength > 0.1 ? l.WindEast / windLength : 0.94, dirN = windLength > 0.1 ? l.WindNorth / windLength : 0.34;
            double shear = _settings.ShearFraction * Math.Min(l.Thickness, 3000.0);
            double curlScale = shapeScale / _settings.CurlRatio;
            _warp[i] = new Vector4((float)(dirE * shear), (float)(-dirN * shear), Frac(ex / curlScale), Frac(sz / curlScale));
        }

        _shadowLayerCount = Math.Min(volumetric.Length, CloudLayers.MaxVolumetricLayers);
        _shadowSunNow = new Vector4(ctx.SunDirection, ctx.CameraAltitude);

        // Altitude order of the march draws (cirrus inserted at its altitude).
        _orderCount = 0;
        bool cirrusPlaced = layers.Cirrus is null;
        double cirrusAltitude = layers.Cirrus is { } c ? 0.5 * (c.BaseMsl + c.TopMsl) : 0;
        for (int i = 0; i < volumetric.Length; i++)
        {
            if (!cirrusPlaced && cirrusAltitude < volumetric[i].BaseMsl)
            {
                _order[_orderCount++] = -1;
                cirrusPlaced = true;
            }
            _order[_orderCount++] = i;
        }
        if (!cirrusPlaced)
            _order[_orderCount++] = -1;

        var p = _effect.Parameters;
        p["LayerCount"]?.SetValue((float)volumetric.Length);
        p["LayerGeom"]?.SetValue(_geom);
        p["LayerProfile"]?.SetValue(_profile);
        p["LayerShape"]?.SetValue(_shapeParams);
        p["LayerWeather"]?.SetValue(_weather);
        p["LayerWeatherUv"]?.SetValue(_weatherUv);
        p["LayerHex"]?.SetValue(_hex);
        p["LayerDetail"]?.SetValue(_detailParams);
        p["LayerWarp"]?.SetValue(_warp);

        if (layers.Cirrus is { } ci)
        {
            var cp = CloudLayers.Profile(ci.Type);
            double scale = cp.ShapeScale;
            // Genus of the sheet: fibrous cirrus, a smooth cirrostratus veil with its halo, cirrocumulus cells.
            p["CirrusStyle"]?.SetValue(ci.Type switch
            {
                CloudType.Cirrostratus => new Vector4(3f, 0.25f, 0f, 1f),
                CloudType.Cirrocumulus => new Vector4(1f, 1f, 1f, 0f),
                _ => new Vector4(1f, 1f, 0f, 0f),
            });
            // Streaks along the wind (default: west-east when calm).
            double windLength = Math.Sqrt(ci.WindEast * ci.WindEast + ci.WindNorth * ci.WindNorth);
            double dirE = windLength > 0.1 ? ci.WindEast / windLength : 0.94, dirN = windLength > 0.1 ? ci.WindNorth / windLength : 0.34;
            p["CirrusGeom"]?.SetValue(new Vector4((float)cirrusAltitude, (float)(cp.SigmaMax * ci.Thickness * 2.0),
                (float)(1.0 / scale), (float)ci.Coverage));
            var (cirrusEast, cirrusNorth) = layers.CirrusOffset(time);
            p["CirrusUv"]?.SetValue(new Vector4(Frac((cam.X - cirrusEast) / scale), Frac((-cam.Z - cirrusNorth) / scale),
                (float)dirE, (float)dirN));
        }
        else
        {
            p["CirrusGeom"]?.SetValue(new Vector4(1e6f, 0, 0, 0));
        }
    }

    // Table of the direct sun per altitude in kilolux (half-float range); SunLutParams.y = 1000 · PreExposure, or 0 when
    // the sun lights no altitude of the table (below the horizon even from 20 km): the march then skips the light march.
    private const float SunLitThreshold = 1e-6f;   // klux (1 mlx: far below moonlight)
    private bool _sunLit = true;

    private void UpdateSunLut(RenderContext ctx)
    {
        double elevation = Math.Asin(Math.Clamp(ctx.SunDirection.Y, -1f, 1f));
        if (SunIlluminance is null)
        {
            var lux = ctx.SunColor / MathF.Max(ctx.PreExposure, 1e-30f);
            if (lux == _sunLutFallback && double.IsNaN(_sunLutElevation))
                return;
            _sunLutFallback = lux;
            _sunLutElevation = double.NaN;
            for (int i = 0; i < SunLutSize; i++)
                _sunLutData[i] = new HalfVector4(lux.X * 1e-3f, lux.Y * 1e-3f, lux.Z * 1e-3f, 1);
            _sunLut.SetData(_sunLutData);
            _sunLit = MathF.Max(lux.X, MathF.Max(lux.Y, lux.Z)) * 1e-3f > SunLitThreshold;
            return;
        }
        if (Math.Abs(elevation - _sunLutElevation) < 0.05 * Math.PI / 180)
            return;
        _sunLutElevation = elevation;
        float maximum = 0f;
        for (int i = 0; i < SunLutSize; i++)
        {
            double altitude = i / (SunLutSize - 1.0) * SunLutMaxAltitude;
            var e = SunIlluminance(altitude, elevation) * 1e-3f;
            _sunLutData[i] = new HalfVector4(e.X, e.Y, e.Z, 1);
            maximum = MathF.Max(maximum, MathF.Max(e.X, MathF.Max(e.Y, e.Z)));
        }
        _sunLut.SetData(_sunLutData);
        _sunLit = maximum > SunLitThreshold;
    }

    // ---- Resources -----------------------------------------------------------------------------------

    // Sized from the scene (render scale may differ from the back buffer).
    private void EnsureTargets(int width, int height)
    {
        int div = Math.Clamp(_settings.ResolutionDivisor, 1, 2) * Stride;
        int marchW = Math.Max(1, (width + div - 1) / div), marchH = Math.Max(1, (height + div - 1) / div);
        if (_march is not null && _march.Width == marchW && _march.Height == marchH && _history[0]!.Width == marchW * Stride)
            return;

        DisposeTargets();
        _march = new RenderTarget2D(_device, marchW, marchH, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        _marchDepth = new RenderTarget2D(_device, marchW, marchH, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        _marchBindings[0] = new RenderTargetBinding(_march);
        _marchBindings[1] = new RenderTargetBinding(_marchDepth);
        for (int i = 0; i < 2; i++)
        {
            _history[i] = new RenderTarget2D(_device, marchW * Stride, marchH * Stride, false, SurfaceFormat.HalfVector4,
                DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            // R: cloud distance (reprojection), G: scene view depth the samples stop at (upsample, disocclusion),
            // B: representative cloud view depth for the frame's TAA.
            _historyDepth[i] = new RenderTarget2D(_device, marchW * Stride, marchH * Stride, false, SurfaceFormat.Vector4,
                DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _historyBindings[i][0] = new RenderTargetBinding(_history[i]);
            _historyBindings[i][1] = new RenderTargetBinding(_historyDepth[i]);
        }
        _nearMedium = new RenderTarget2D(_device, marchW * Stride, marchH * Stride, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        _nearBlur = new RenderTarget2D(_device, marchW * Stride, marchH * Stride, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        for (int i = 0; i < 2; i++)
            _nearHistory[i] = new RenderTarget2D(_device, marchW * Stride, marchH * Stride, false, SurfaceFormat.HalfVector4,
                DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _nearResult = null;
        _historyValid = false;
        _nearHistoryValid = false;
    }

    private void DisposeTargets()
    {
        _march?.Dispose();
        _marchDepth?.Dispose();
        _nearMedium?.Dispose();
        _nearBlur?.Dispose();
        for (int i = 0; i < 2; i++)
        {
            _nearHistory[i]?.Dispose();
            _nearHistory[i] = null;
        }
        _nearResult = null;
        _environment?.Dispose();
        _environment = null;
        EnvironmentClouds = null;
        for (int i = 0; i < 2; i++)
        {
            _history[i]?.Dispose();
            _historyDepth[i]?.Dispose();
            _history[i] = null;
            _historyDepth[i] = null;
        }
    }

    // The coarse level the far field and the light march read is a separate volume (Clouds.fx ShapeNoise): a mipmapped
    // volume read trilinearly between levels measured slower (research 12).
    private static Texture3D CreateVolume(GraphicsDevice device, byte[] data, int size)
    {
        var texture = new Texture3D(device, size, size, size, false, SurfaceFormat.Color);
        texture.SetData(0, 0, 0, size, size, 0, size, data, 0, data.Length);
        return texture;
    }

    private static float Frac(double v) => (float)(v - Math.Floor(v));

    private static float Mod1024(double v) => (float)(v - 1024.0 * Math.Floor(v / 1024.0));

    private static Vector4 RotatedOffset(System.Numerics.Vector3[] rotation, double east, double south, double scale, float w)
    {
        double Row(System.Numerics.Vector3 r) => (r.X * east + r.Z * south) / scale;
        return new Vector4(Frac(Row(rotation[0])), Frac(Row(rotation[1])), Frac(Row(rotation[2])), w);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        DisposeTargets();
        _shape.Dispose();
        _shapeLow.Dispose();
        _detail.Dispose();
        _blueNoise.Dispose();
        _curl.Dispose();
        _nearClear.Dispose();
        _skyDepth.Dispose();
        _sunLut.Dispose();
        _shadowMaps[0].Dispose();
        _shadowMaps[1].Dispose();
        _weatherTexture?.Dispose();
    }
}
