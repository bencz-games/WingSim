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

    /// <summary>
    /// Clouds farther than this are not marched, m: the horizon of a cloud top seen from 12 km is 391 km away (N1 decision
    /// 7: the deck reaches the horizon). Each ray stops sooner where the haze in front lets less than 1 % through.
    /// </summary>
    public float MaxDistance { get; set; } = 400_000;

    /// <summary>
    /// Beyond this distance a stratiform layer (St, Sc, Ns, As, Ac) is integrated as a slab with its column's optical
    /// depth and diffuse light instead of marched (N1 decision 7), m; convective layers are marched with coarse steps.
    /// </summary>
    public float SlabDistance { get; set; } = 60_000;

    /// <summary>
    /// Texels whose first cloud (in their history) is closer than this are marched every frame, m (N1 decision 5): the
    /// cloud the aircraft flies through or along changes faster than the four-frame cycle of the 2×2 pattern. Beyond it
    /// the reprojection along the cloud distance carries the parallax: at 2 km (the specification's first figure) the
    /// flight deck over cumulus tops marched ~4 ms more per frame on the GTX 1050 Ti (`core-c-day-sp`).
    /// </summary>
    public float EveryFrameDistance { get; set; } = 500;

    /// <summary>Sizes of the sun's transmittance cascades (<see cref="CloudShadowCascades"/>).</summary>
    public CloudShadowSettings Shadows { get; set; } = new();

    /// <summary>Strength of the Beer-Powder darkening of sunlit edges seen away from the sun (0–1).</summary>
    public float PowderStrength { get; set; } = 0.35f;

    /// <summary>
    /// Scale of the scattering octaves 1 and 2 (Wrenninge 2017), the low orders of the lit shell; the light diffused deep
    /// inside a layer is the column transport's (<see cref="CloudColumn"/>, N1 decision 4). Calibrated on a uniform
    /// stratocumulus deck (1 km, τ ≈ 30, sun 60° up; tools/parity/cloudstats.py): its top reflects πL/E ≈ 0.68–0.70 and
    /// its base transmits ≈ 0.25–0.30 (two-stream, g = 0.85: R = (1 − g)τ / (2 + (1 − g)τ)).
    /// </summary>
    public float ScatteringScale { get; set; } = 2.5f;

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
    /// History texels per scheduled block, one of them marched each frame in a rotating order (Horizon Zero Dawn 2×2,
    /// Nubis 4×4), plus every texel near the camera or that its history cannot hold: 1 (every texel every frame, the
    /// reference), 4 (2×2), 8 (4×2, the game: 45 k rays a frame at 1600×900, research 14 N1 criterion 10) or 16 (4×4).
    /// </summary>
    public int MarchBlockTexels { get; set; } = 8;

    /// <summary>
    /// Screen pixels per march and history texel along each axis: 2 (half resolution, the game) or 1 (full resolution).
    /// With <see cref="MarchBlockTexels"/> 1 the full-resolution setting marches every pixel every frame: the reference the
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

    /// <summary>
    /// Weight of a marched sample against the clipped history, per four frames of the schedule (the blend at a visit is
    /// this × <see cref="MarchBlockTexels"/> / 4, so the history is resampled as often between its corrections at any
    /// schedule); the floor of 1/(n+1) (≈ 1/frames to converge).
    /// </summary>
    public float TemporalBlend { get; set; } = 0.2f;

    /// <summary>Half width of the YCoCg history clip box, in standard deviations of the fresh samples.</summary>
    public float ClipGamma { get; set; } = 1.25f;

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
/// Volumetric cloud renderer (research 14 N1, the rewrite of docs/research/05 §4), plugged into the HDR frame through
/// <see cref="IVolumetricRenderer"/>. Per frame:
/// <list type="number">
/// <item>The sun's transmittance cascades (<see cref="CloudShadowCascades"/>, N1 §3.1), the discs' optical depth
/// (<see cref="BodyOpticalDepth"/>), the column map of the diffuse light (<see cref="CloudColumn"/>, §3.2).</item>
/// <item>One march per half-resolution texel (<c>Clouds.fx</c> <c>March</c>, §3.3) through every layer in the order the
/// ray meets them, up to the farthest surface of the texel's 2×2 block of screen pixels: one texel in four per frame in a
/// rotating 2×2 pattern (Horizon Zero Dawn, Nubis), and every frame the texels near the camera and those whose history
/// cannot stand for them. It stores the radiance, the total transmittance and the transmittance along the ray in four
/// nodes (<c>Atmosphere/CloudNodes.hlsli</c>).</item>
/// <item>One history (<c>Reconstruct</c>, §3.4): reprojected along the cloud distance and the wind's drift, blended at
/// 1/(n+1), clipped to the YCoCg + T box of the texels marched this frame.</item>
/// <item>The composite at full resolution (§3.5): each pixel takes the clouds in front of its own depth from the four
/// texels around it, with no depth matching and no edge march; it writes the clouds' motion for the TAA.</item>
/// </list>
/// Output is premultiplied pre-exposed in-scatter (rgb) and transmittance (a), <c>scene · T + L</c>.
/// </summary>
/// <remarks>
/// Lighting: HG + Draine phase (Jendersie &amp; d'Eon 2023), single scattering and two Wrenninge octaves for the lit
/// shell with the sun through the cone and the cascades, the column's diffuse light inside and under the layers, the
/// sun's illuminance per altitude from the atmosphere model. The history uses its own un-jittered matrices, independent
/// of any TAA projection jitter. The per-frame path allocates nothing.
/// </remarks>
public sealed class CloudRenderer : IVolumetricRenderer, IDisposable
{
    private const int SunLutSize = 64;
    private const float SunLutMaxAltitude = 20_000f;
    private const int BlueNoiseSize = 64;
    private const int CurlSize = 128;
    private const int CoverageLutSize = 64;   // coverage thresholds (CoverageThresholds constants)

    // The order a block's texels are marched in: consecutive frames far apart inside the block (2×2 and 4×2).
    private static readonly Point[] SubPixelOrder4 = [new(0, 0), new(1, 1), new(1, 0), new(0, 1)];
    private static readonly Point[] SubPixelOrder8 = [new(0, 0), new(2, 1), new(1, 0), new(3, 1), new(2, 0), new(0, 1), new(3, 0), new(1, 1)];
    private static readonly Point[] SubPixelOrder16 = [new(0, 0), new(2, 2), new(2, 0), new(0, 2), new(1, 1), new(3, 3), new(3, 1), new(1, 3), new(1, 0), new(3, 2), new(3, 0), new(1, 2), new(0, 1), new(2, 3), new(2, 1), new(0, 3)];   // the 4×4 Bayer order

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
        var depth = blend[2];
        depth.ColorSourceBlend = Blend.One;
        depth.ColorDestinationBlend = Blend.Zero;
        depth.AlphaSourceBlend = Blend.One;
        depth.AlphaDestinationBlend = Blend.Zero;
        depth.ColorWriteChannels = ColorWriteChannels.All;
        return blend;
    }

    private readonly RenderTargetBinding[] _compositeTargets = new RenderTargetBinding[3];

    // The extra march (Clouds.fx PS_MarchNeed, PS_MarchExtra): texels marked in the stencil, then marched where marked.
    private static readonly BlendState NoColorWrites = new()
    {
        Name = "CloudMarchNeed",
        ColorWriteChannels = ColorWriteChannels.None,
        ColorWriteChannels1 = ColorWriteChannels.None,
        ColorWriteChannels2 = ColorWriteChannels.None,
        ColorWriteChannels3 = ColorWriteChannels.None,
    };

    private static readonly DepthStencilState MarkNeeded = new()
    {
        Name = "CloudMarkNeeded",
        DepthBufferEnable = false,
        DepthBufferWriteEnable = false,
        StencilEnable = true,
        StencilFunction = CompareFunction.Always,
        StencilPass = StencilOperation.Replace,
        ReferenceStencil = 1,
    };

    private static readonly DepthStencilState MarchNeeded = new()
    {
        Name = "CloudMarchNeeded",
        DepthBufferEnable = false,
        DepthBufferWriteEnable = false,
        StencilEnable = true,
        StencilFunction = CompareFunction.Equal,
        StencilPass = StencilOperation.Keep,
        StencilFail = StencilOperation.Keep,
        ReferenceStencil = 1,
    };
    // The clouds' TAA view depth per screen pixel, written by the composite and merged into the linear depth by MergeDepth
    // (after the weather medium); pending from the composite to the merge.
    private RenderTarget2D? _taaDepth;
    private bool _depthPending;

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
    private readonly CloudShadowCascades _shadow;
    // The discs' optical depth (Clouds.fx PS_BodySlices): BodySlices slices of the path per disc, rows the sun and the
    // Moon; the discs' pixels sum them (BodyTransmittance.hlsli BODY_SLICES).
    private const int BodySlices = 64;
    private readonly RenderTarget2D _bodySlices;
    private bool _bodyValid;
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
    private readonly Vector4[] _phase = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _kind = new Vector4[CloudLayers.MaxVolumetricLayers];

    // The march of this frame (the scheduled texels on the block grid, the extra ones in place) and the history
    // (ping-pong), each four targets (Clouds.fx CloudTexel): the age (R16F), colour and total transmittance, the
    // transmittance function's nodes and its span (RGBA16F, CloudNodes.hlsli: 26 bytes a texel, 42 in fp32).
    private const int TexelTargets = 4;
    // Their order in Clouds.fx CloudTexel: the age first, which carries the extra march's stencil (MonoGame takes the
    // depth-stencil buffer of the first target), so clearing it alone resets the marks.
    private const int AgeTarget = 0, ColorTarget = 1, NodesTarget = 2, SpanTarget = 3;
    private readonly RenderTarget2D?[] _scheduled = new RenderTarget2D?[TexelTargets];
    private readonly RenderTargetBinding[] _scheduledBindings = new RenderTargetBinding[TexelTargets];
    private readonly RenderTarget2D?[] _march = new RenderTarget2D?[TexelTargets];
    private readonly RenderTarget2D?[][] _history = [new RenderTarget2D?[TexelTargets], new RenderTarget2D?[TexelTargets]];
    private readonly RenderTargetBinding[] _marchBindings = new RenderTargetBinding[TexelTargets];
    private readonly RenderTargetBinding[][] _historyBindings = [new RenderTargetBinding[TexelTargets], new RenderTargetBinding[TexelTargets]];
    private int _historyIndex;
    private bool _historyValid;
    private Vector2 _marchJitter;   // offset of this frame's march rays inside their texel (texels)

    private Texture2D? _weatherTexture;
    private readonly Texture2D _skyDepth;
    private double _jitterPhase, _previousTime = double.NaN;
    private (double East, double North) _previousDrift;
    private int _previousLeadSlot = int.MinValue;
    private CloudLayers? _layers;
    private int _frame;
    private Matrix _previousViewProjection;
    private WingSim.Core.Mathematics.Vec3d _previousCamera;
    private Vector3 _previousForward, _previousUp;
    private double _sunLutElevation = double.NaN;
    private Vector3 _sunLutFallback;
    private WingSim.Core.Mathematics.Vec3d _camera;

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
        _skyDepth.SetData([1e9f]);
        _shadow = new CloudShadowCascades(device, cloudsEffect, _settings.Shadows);
        _bodySlices = new RenderTarget2D(device, BodySlices, 2, false, SurfaceFormat.Single, DepthFormat.None);
        _column = new CloudColumn(device, cloudsEffect);
    }

    private readonly CloudColumn _column;

    /// <inheritdoc />
    public CloudColumn Column => _column;

    // The column model's view of this frame: the camera in weather space, the drift time, the clear sun per altitude.
    private void UpdateColumn(RenderContext ctx)
    {
        _column.Layers = _layers;
        _column.CameraWeather = ctx.CameraPosition + WeatherOrigin;
        _column.Time = Time;
        _column.SunIlluminance = SunIlluminance;
    }

    /// <summary>
    /// The light under the clouds at the camera's column for the whole scene (<see cref="CloudColumn.ApplyAmbient"/>):
    /// call after the sky lighting of the frame and once <see cref="Layers"/> holds this frame's weather.
    /// </summary>
    public void ApplyAmbient(RenderContext ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        UpdateColumn(ctx);
        _column.ApplyAmbient(ctx);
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
            _shadow.Invalidate();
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

    // This frame's history (after Render): colour, nodes, span, age.
    private RenderTarget2D?[] Current => _history[_historyIndex];

    /// <summary>Whether the transmittance cascades hold this weather's layers for a sun that lights them.</summary>
    public bool ShadowValid => _shadow.Valid && _layers is { Volumetric.Length: > 0 };

    /// <inheritdoc />
    public Texture2D? BodyOpticalDepth => _bodyValid ? _bodySlices : null;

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
        var current = Current;
        if (current[ColorTarget] is null || _layers is null)
            return;
        Profiler?.Begin(GpuSection.CloudComposite);
        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;
        var p = _effect.Parameters;
        SetCorners(ctx);
        p["CloudColorTexture"]?.SetValue(current[ColorTarget]);
        p["CloudNodesTexture"]?.SetValue(current[NodesTarget]);
        p["CloudSpanTexture"]?.SetValue(current[SpanTarget]);
        p["SceneDepthTexture"]?.SetValue(inputs.LinearDepth);
        // The clouds over the scene and, with the TAA, their own screen motion (camera and wind) where they hide the scene
        // (the TAA otherwise reprojects them as static at their depth and smears them as they drift, research 08 9.3).
        bool merged = WriteDepthForTaa && inputs.Motion is not null && inputs.SceneColor is not null;
        if (merged)
        {
            var sceneColor = inputs.SceneColor!;
            if (_taaDepth is null || _taaDepth.Width != sceneColor.Width || _taaDepth.Height != sceneColor.Height)
            {
                _taaDepth?.Dispose();
                _taaDepth = new RenderTarget2D(_device, sceneColor.Width, sceneColor.Height, false, SurfaceFormat.Single, DepthFormat.None);
            }
            _compositeTargets[0] = new RenderTargetBinding(sceneColor);
            _compositeTargets[1] = new RenderTargetBinding(inputs.Motion);
            _compositeTargets[2] = new RenderTargetBinding(_taaDepth);
            _device.SetRenderTargets(_compositeTargets);
            _device.BlendState = CompositeMotionBlend;
            Draw("CompositeMotion");
        }
        else
        {
            _device.BlendState = CompositeBlend;
            Draw("Composite");
        }

        _depthPending = merged;
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = rasterizer;
        Profiler?.End(GpuSection.CloudComposite);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The clouds' TAA depth (written by the composite where they hide more than half of what is behind them) into the
    /// frame's linear depth, for the resolve's reprojection; after the weather medium, which integrates over the opaque
    /// scene's depth and sees the clouds through their transmittance function.
    /// </remarks>
    public void MergeDepth(in VolumetricFrameInputs inputs)
    {
        if (!_depthPending || inputs.LinearDepth is not RenderTarget2D linearDepth)
            return;
        _depthPending = false;
        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;
        _device.SetRenderTarget(linearDepth);
        _device.BlendState = MinBlend;
        SetCorners(inputs.Context);
        _effect.Parameters["CloudTaaDepthTexture"]?.SetValue(_taaDepth);
        Profiler?.Begin(GpuSection.CloudDepthMerge);
        Draw("DepthMerge");
        Profiler?.End(GpuSection.CloudDepthMerge);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = rasterizer;
    }

    /// <summary>
    /// Renders the clouds for this frame into the history the composite reads (switches render targets); returns its colour.
    /// <paramref name="time"/> (s) drifts the layers with their wind. <paramref name="sceneLinearDepth"/>, if
    /// given, is the opaque scene's view depth in metres (≥ 1e8 = sky) at any resolution: rays stop there.
    /// </summary>
    public RenderTarget2D? Render(RenderContext ctx, double time, Texture2D? sceneLinearDepth = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _camera = ctx.CameraPosition;
        _bodyValid = false;
        if (_layers is null || (_layers.Volumetric.Length == 0 && _layers.Cirrus is null))
            return null;

        int sceneWidth = sceneLinearDepth?.Width ?? ctx.ViewportSize.X, sceneHeight = sceneLinearDepth?.Height ?? ctx.ViewportSize.Y;
        EnsureTargets(sceneWidth, sceneHeight);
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
        SetFrameParameters(ctx, sceneLinearDepth, sceneWidth, sceneHeight);

        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;

        var profiler = Profiler;
        profiler?.Begin(GpuSection.CloudShadowCascades);
        _shadow.Update(ctx, ctx.CameraPosition, _layers.Volumetric.Length);
        ApplyShadowParameters(_effect);
        profiler?.End(GpuSection.CloudShadowCascades);
        profiler?.Begin(GpuSection.CloudBodyTransmittance);
        RenderBodyTransmittance();
        profiler?.End(GpuSection.CloudBodyTransmittance);
        profiler?.Begin(GpuSection.CloudColumn);
        UpdateColumn(ctx);
        _column.Update(ctx, new Vector4(ctx.ClearSkyAmbient * MathF.PI, (float)CloudColumn.GroundAlbedo));
        _column.ApplyParameters(_effect);
        profiler?.End(GpuSection.CloudColumn);
        profiler?.Begin(GpuSection.CloudMarch);
        RenderMarch(ctx);
        profiler?.End(GpuSection.CloudMarch);
        profiler?.Begin(GpuSection.CloudReconstruction);
        RenderReconstruction();
        profiler?.End(GpuSection.CloudReconstruction);

        _device.SetRenderTarget(null);
        _device.RasterizerState = rasterizer;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.BlendState = BlendState.Opaque;

        _previousViewProjection = ctx.UnjitteredViewProjection;
        _previousCamera = ctx.CameraPosition;
        _previousForward = Forward(ctx);
        _previousUp = Up(ctx);
        _previousTime = time;
        _frame++;
        // Golden-ratio (R1) sequence accumulated in double: well distributed and never wraps.
        _jitterPhase = (_jitterPhase + 0.6180339887498949) % 1.0;
        return Current[ColorTarget];
    }

    /// <summary>
    /// Sets the <c>CloudShadow*</c> parameters of <c>Atmosphere/CloudShadow.hlsli</c> on another effect (terrain, aircraft)
    /// so it can call <c>CloudShadow(cameraRelativePosition)</c>. Valid for the camera of the last <see cref="Render"/>.
    /// </summary>
    public void ApplyShadowParameters(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        _shadow.Apply(effect, _camera);
        if (!ShadowValid)
            effect.Parameters["CloudShadowParams"]?.SetValue(Vector4.Zero);
    }

    /// <inheritdoc />
    public void ApplyTransmittanceParameters(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        var current = Current;
        bool valid = _layers is not null && (_layers.Volumetric.Length > 0 || _layers.Cirrus is not null) && current[ColorTarget] is not null;
        p["CloudTransmittanceColor"]?.SetValue(valid ? current[ColorTarget] : null);
        p["CloudTransmittanceNodes"]?.SetValue(valid ? current[NodesTarget] : null);
        p["CloudTransmittanceSpan"]?.SetValue(valid ? current[SpanTarget] : null);
        p["CloudTransmittanceParams"]?.SetValue(new Vector4(valid ? 1f : 0f, 0f, 0f, 0f));
    }

    // ---- Passes --------------------------------------------------------------------------------------

    // The discs' optical depth: BodySlices pixels per disc each integrate a slice of every layer at full detail (Clouds.fx
    // PS_BodySlices); the discs' pixels sum them. Needs this frame's layer and noise parameters.
    private void RenderBodyTransmittance()
    {
        _device.BlendState = BlendState.Opaque;
        _device.SetRenderTarget(_bodySlices);
        Draw("BodySlices");
        _bodyValid = true;
    }

    private void RenderMarch(RenderContext ctx)
    {
        // This frame's texel of each block, and an offset of the rays inside their texel (R2 sequence over the visits of
        // that texel) so the history integrates each texel's area instead of point-sampling its centre.
        int texels = BlockTexels;
        var sub = texels switch
        {
            1 => Point.Zero,
            4 => SubPixelOrder4[_frame & 3],
            8 => SubPixelOrder8[_frame & 7],
            _ => SubPixelOrder16[_frame & 15],
        };
        long visit = _frame / texels;
        float jx = (float)((0.5 + visit * 0.7548776662466927) % 1.0) - 0.5f;
        float jy = (float)((0.5 + visit * 0.5698402909980532) % 1.0) - 0.5f;
        _marchJitter = new Vector2(jx, jy);
        var p = _effect.Parameters;
        SetCorners(ctx);
        p["MarchJitter"]?.SetValue(_marchJitter);
        bool valid = HistoryUsable(ctx);
        bool extra = ExtraMarchNeeded(ctx, valid);
        p["Schedule"]?.SetValue(new Vector4(sub.X, sub.Y, extra ? texels : -texels, _settings.EveryFrameDistance));
        p["TemporalParams"]?.SetValue(new Vector4(valid ? 1f : 0f, MathF.Min(1f, _settings.TemporalBlend * texels / 4f), _settings.ClipGamma, 0f));
        SetReprojection(ctx);
        p["PreviousSpanTexture"]?.SetValue(_history[_historyIndex][SpanTarget]);
        _device.BlendState = BlendState.Opaque;
        // The scheduled texels on their own grid (full warps), then the others that must be marched now, in place.
        _device.SetRenderTargets(_scheduledBindings);
        // The steps' jitter of a scheduled texel advances by the golden ratio per visit of that texel, not per frame: with
        // eight frames between visits the per-frame sequence moved it by 8φ mod 1 = 0.944, nearly the same offset at every
        // visit (sixteen: 0.888), so the visits of a texel did not average the step noise out. The extra march (every
        // frame) keeps the per-frame phase.
        p["MarchParams"]?.SetValue(new Vector4((float)(visit * 0.6180339887498949 % 1.0), _settings.StepsPerLayer, _settings.MinStep, _settings.StepGrowth));
        Draw("March");
        p["MarchParams"]?.SetValue(new Vector4((float)_jitterPhase, _settings.StepsPerLayer, _settings.MinStep, _settings.StepGrowth));
        // No cloud within reach of the camera and a view that did not turn: the history and the scheduled texels hold
        // every texel (the few a sliding silhouette uncovers are filled from the scheduled ones around them), and the
        // reconstruction reads no extra march (Schedule.z < 0).
        if (!extra)
            return;
        Profiler?.Begin(GpuSection.CloudMarchExtra);
        // Only the age (and its stencil) is cleared: the reconstruction reads the other targets where the age says marched.
        Profiler?.Begin(GpuSection.CloudMarchNeed);
        _device.SetRenderTarget(_march[AgeTarget]);
        _device.Clear(ClearOptions.Target | ClearOptions.Stencil, Vector4.Zero, 1f, 0);
        _device.BlendState = NoColorWrites;
        _device.DepthStencilState = MarkNeeded;
        Draw("MarchNeed");
        Profiler?.End(GpuSection.CloudMarchNeed);
        _device.SetRenderTargets(_marchBindings);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = MarchNeeded;
        Draw("MarchExtra");
        _device.DepthStencilState = DepthStencilState.None;
        Profiler?.End(GpuSection.CloudMarchExtra);
    }

    private void RenderReconstruction()
    {
        int previous = _historyIndex;
        _historyIndex ^= 1;
        var p = _effect.Parameters;
        p["FreshColorTexture"]?.SetValue(_march[ColorTarget]);
        p["FreshNodesTexture"]?.SetValue(_march[NodesTarget]);
        p["FreshSpanTexture"]?.SetValue(_march[SpanTarget]);
        p["FreshAgeTexture"]?.SetValue(_march[AgeTarget]);
        p["ScheduledColorTexture"]?.SetValue(_scheduled[ColorTarget]);
        p["ScheduledNodesTexture"]?.SetValue(_scheduled[NodesTarget]);
        p["ScheduledSpanTexture"]?.SetValue(_scheduled[SpanTarget]);
        p["ScheduledAgeTexture"]?.SetValue(_scheduled[AgeTarget]);
        p["HistoryColorTexture"]?.SetValue(_history[previous][ColorTarget]);
        p["HistoryNodesTexture"]?.SetValue(_history[previous][NodesTarget]);
        p["HistorySpanTexture"]?.SetValue(_history[previous][SpanTarget]);
        p["HistoryAgeTexture"]?.SetValue(_history[previous][AgeTarget]);
        _device.SetRenderTargets(_historyBindings[_historyIndex]);
        _device.BlendState = BlendState.Opaque;
        Draw("Reconstruct");
        _historyValid = true;
    }

    // Whether the texels outside this frame's schedule may need a march now (PS_MarchNeed): no history; a cloud layer within
    // EveryFrameDistance of the camera (the cloud the aircraft flies through or along, N1 decision 5); or a view that
    // turned by more than a few hundredths of a degree since the last frame (orbiting cameras uncover the clouds behind
    // a silhouette faster than the schedule visits them). A camera flying straight leaves silhouettes where they are on
    // screen, and the parallax of distant clouds is a fraction of a texel per frame: the pass (≈ 0.2 ms on the GTX 1050 Ti
    // for the 800 × 450 history) is skipped.
    private bool ExtraMarchNeeded(RenderContext ctx, bool valid)
    {
        if (!valid || _layers is null)
            return true;
        double reach = _settings.EveryFrameDistance;
        foreach (var l in _layers.Volumetric)
        {
            if (ctx.CameraAltitude > l.BaseMsl - reach && ctx.CameraAltitude < l.TopMsl + reach)
                return true;
        }
        // A jump of the camera (a new position, the first frames of a flight) leaves the history beside the texels.
        if ((ctx.CameraPosition - _previousCamera).Length > 20)
            return true;
        const float TurnCos = 0.9999997f;   // cos 0.045°
        return Vector3.Dot(Forward(ctx), _previousForward) < TurnCos || Vector3.Dot(Up(ctx), _previousUp) < TurnCos;
    }

    private static Vector3 Forward(RenderContext ctx) => -new Vector3(ctx.View.M13, ctx.View.M23, ctx.View.M33);

    private static Vector3 Up(RenderContext ctx) => new(ctx.View.M12, ctx.View.M22, ctx.View.M32);

    // Whether last frame's history may be reprojected into this one (not after a cut or a teleport, nor in the reference).
    private bool HistoryUsable(RenderContext ctx) =>
        _historyValid && _settings.TemporalHistory && (ctx.CameraPosition - _previousCamera).Length < 2_000;

    // The previous frame's camera, rotation and the wind's drift of the field, for the reprojection.
    private void SetReprojection(RenderContext ctx)
    {
        var p = _effect.Parameters;
        var delta = ctx.CameraPosition - _previousCamera;
        p["PreviousViewProjection"]?.SetValue(_previousViewProjection);
        p["CameraDelta"]?.SetValue(new Vector3((float)delta.X, (float)delta.Y, (float)delta.Z));
    }

    /// <inheritdoc />
    public void InvalidateHistory()
    {
        _historyValid = false;
    }

    /// <inheritdoc />
    public void RestartSequences()
    {
        InvalidateHistory();
        _frame = 0;
        _jitterPhase = 0;
    }

    private int BlockTexels => _settings.MarchBlockTexels >= 16 ? 16 : _settings.MarchBlockTexels >= 8 ? 8 : _settings.MarchBlockTexels >= 4 ? 4 : 1;

    // A block's size in history texels.
    private Point BlockSize => BlockTexels switch { 16 => new Point(4, 4), 8 => new Point(4, 2), 4 => new Point(2, 2), _ => new Point(1, 1) };

    private void Draw(string technique)
    {
        _effect.CurrentTechnique = _effect.Techniques[technique];
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserPrimitives(PrimitiveType.TriangleList, _triangle, 0, 1);
        }
        if (PipelineStatistics is { } report && _statisticsReported.Add(technique))
        {
            var statistics = _device.GetPipelineStatistics(false);
            if (statistics is not null)
                report(technique, statistics);
        }
    }

    private readonly HashSet<string> _statisticsReported = [];

    /// <summary>
    /// When set, receives once per technique the driver's statistics of the pipeline its first draw used (registers,
    /// instructions, spills: monogame/issues/012; the runtime must have them on, <c>MG_PIPELINE_STATISTICS=1</c>).
    /// A measurement facility (<c>--pipeline-statistics</c>).
    /// </summary>
    public Action<string, IReadOnlyList<PipelineStatistic>>? PipelineStatistics { get; set; }

    // ---- Parameters ----------------------------------------------------------------------------------

    private void SetCorners(RenderContext ctx)
    {
        float ty = MathF.Tan(ctx.FieldOfView * 0.5f);
        float tx = ty * ctx.AspectRatio;
        var cameraToWorld = Matrix.Transpose(ctx.View); // rotation-only view: inverse == transpose
        var p = _effect.Parameters;
        p["CornerTopLeft"]?.SetValue(Vector3.TransformNormal(new Vector3(-tx, ty, -1f), cameraToWorld));
        p["CornerTopRight"]?.SetValue(Vector3.TransformNormal(new Vector3(tx, ty, -1f), cameraToWorld));
        p["CornerBottomLeft"]?.SetValue(Vector3.TransformNormal(new Vector3(-tx, -ty, -1f), cameraToWorld));
        p["CornerBottomRight"]?.SetValue(Vector3.TransformNormal(new Vector3(tx, -ty, -1f), cameraToWorld));
    }

    private void SetFrameParameters(RenderContext ctx, Texture2D? sceneLinearDepth, int sceneWidth, int sceneHeight)
    {
        var p = _effect.Parameters;
        _uniforms.Apply(ctx); // Common.fxh: sun, ambient, sky-view tables, haze, pre-exposure
        p["GroundAltitude"]?.SetValue(GroundAltitude);
        // The march reaches the horizon; each ray stops at the first layer behind which the haze lets less than 1 % through
        // (Clouds.fx). A distance from the haze at the camera's altitude (the former 4 / σ, ≥ 30 km) cut the layers above,
        // where the air is clearer, along a circle: a hard horizontal edge on every deck near the horizon (FECHA 4.15).
        p["MaxDistance"]?.SetValue(_settings.MaxDistance);
        // Golden-ratio sequence decorrelates the blue-noise jitter between frames.
        p["MarchParams"]?.SetValue(new Vector4((float)_jitterPhase, _settings.StepsPerLayer, _settings.MinStep, _settings.StepGrowth));
        var march = _march[ColorTarget]!;
        p["MarchGrid"]?.SetValue(new Vector4(march.Width, march.Height, 1f / march.Width, 1f / march.Height));
        var block = _scheduled[ColorTarget]!;
        p["BlockGrid"]?.SetValue(new Vector4(block.Width, block.Height, 1f / block.Width, 1f / block.Height));
        var size = BlockSize;
        p["BlockDims"]?.SetValue(new Vector4(size.X, size.Y, 1f / size.X, 1f / size.Y));
        p["SceneGrid"]?.SetValue(new Vector4(sceneWidth, sceneHeight, 1f / sceneWidth, 1f / sceneHeight));
        p["BlueNoiseScale"]?.SetValue(new Vector2(march.Width / (float)BlueNoiseSize, march.Height / (float)BlueNoiseSize));
        p["UseSceneDepth"]?.SetValue(sceneLinearDepth is null ? 0f : 1f);
        p["FootprintAngle"]?.SetValue(2f * MathF.Tan(ctx.FieldOfView * 0.5f) / (_settings.DetailRows > 0 ? _settings.DetailRows : march.Height));
        p["SceneDepthTexture"]?.SetValue(sceneLinearDepth ?? _skyDepth);

        p["LightParams"]?.SetValue(new Vector4(_settings.PowderStrength, _settings.ScatteringScale, _settings.SlabDistance, 0f));
        p["OctaveParams"]?.SetValue(new Vector4(_settings.OctaveWeight, _settings.OctaveExtinction, _settings.OctaveAnisotropy, 0f));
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
                // Unused slots sit far above everything so no pass selects them.
                _geom[i] = new Vector4(1e6f, 1e6f + 1, 1, 0);
                _kind[i] = Vector4.Zero;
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
            _kind[i] = new Vector4(CloudLayers.IsConvective(l.Type) ? 0f : 1f, 0, 0, 0);
            // The phase function of the layer's own droplets: the diameter is twice the genus' effective radius, the one
            // the extinction is built from (CloudTypeProfile, σ = 3·LWC/(2·ρw·rₑ)), so the forward lobe and the glory
            // follow the cloud: stratus 12 µm, cumulus 16, cumulonimbus 20.
            _phase[i] = PhaseParameters(2e6 * prof.EffectiveRadius);
        }

        double cirrusAltitude = layers.Cirrus is { } c ? 0.5 * (c.BaseMsl + c.TopMsl) : 0;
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
        p["LayerKind"]?.SetValue(_kind);
        p["LayerPhase"]?.SetValue(_phase);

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
        int div = Math.Clamp(_settings.ResolutionDivisor, 1, 2);
        int w = Math.Max(1, (width + div - 1) / div), h = Math.Max(1, (height + div - 1) / div);
        var size = BlockSize;
        int bw = (w + size.X - 1) / size.X, bh = (h + size.Y - 1) / size.Y;
        if (_march[ColorTarget] is not null && _march[ColorTarget]!.Width == w && _march[ColorTarget]!.Height == h && _scheduled[ColorTarget]!.Width == bw && _scheduled[ColorTarget]!.Height == bh)
            return;

        DisposeTargets();
        for (int t = 0; t < TexelTargets; t++)
        {
            _march[t] = CreateTexelTarget(w, h, t, RenderTargetUsage.DiscardContents, t == AgeTarget ? DepthFormat.Depth24Stencil8 : DepthFormat.None);
            _marchBindings[t] = new RenderTargetBinding(_march[t]);
            _scheduled[t] = CreateTexelTarget(bw, bh, t, RenderTargetUsage.DiscardContents, DepthFormat.None);
            _scheduledBindings[t] = new RenderTargetBinding(_scheduled[t]);
            for (int i = 0; i < 2; i++)
            {
                _history[i][t] = CreateTexelTarget(w, h, t, RenderTargetUsage.PreserveContents, DepthFormat.None);
                _historyBindings[i][t] = new RenderTargetBinding(_history[i][t]);
            }
        }
        _historyValid = false;
    }

    // Target t of a texel (Clouds.fx CloudTexel): age R16F (the extra march's carries the stencil that marks its texels),
    // colour, nodes (fractions of the span) and span (km) RGBA16F (Atmosphere/CloudNodes.hlsli).
    private RenderTarget2D CreateTexelTarget(int width, int height, int t, RenderTargetUsage usage, DepthFormat depth) =>
        new(_device, width, height, false, t == AgeTarget ? SurfaceFormat.HalfSingle : SurfaceFormat.HalfVector4,
            depth, 0, usage);

    private void DisposeTargets()
    {
        for (int t = 0; t < TexelTargets; t++)
        {
            _march[t]?.Dispose();
            _march[t] = null;
            _scheduled[t]?.Dispose();
            _scheduled[t] = null;
            for (int i = 0; i < 2; i++)
            {
                _history[i][t]?.Dispose();
                _history[i][t] = null;
            }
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
        _skyDepth.Dispose();
        _taaDepth?.Dispose();
        _sunLut.Dispose();
        _column.Dispose();
        _shadow.Dispose();
        _bodySlices.Dispose();
        _weatherTexture?.Dispose();
    }
}
