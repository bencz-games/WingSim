using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Clouds;

/// <summary>How <see cref="CloudRenderer.Composite"/> blends the clouds over the frame.</summary>
public enum CloudCompositeMode
{
    /// <summary>
    /// Current LDR back buffer whose opaque shaders already tone map per pixel: the cloud's mean radiance is
    /// tone mapped with the same curve and alpha-blended. Temporary, until the HDR pipeline lands.
    /// </summary>
    ToneMappedLdr,

    /// <summary>Linear HDR target: <c>scene · T + L</c> (premultiplied in-scatter, alpha = transmittance).</summary>
    LinearHdr,
}

/// <summary>Quality and look settings of <see cref="CloudRenderer"/>.</summary>
public sealed class CloudRendererSettings
{
    /// <summary>Ray-march steps across one layer segment (before the minimum step clamps it).</summary>
    public float StepsPerLayer { get; set; } = 48;

    /// <summary>Smallest march step near the camera, m (grows by 0.4 % of the distance).</summary>
    public float MinStep { get; set; } = 20;

    /// <summary>Beyond this distance the detail erosion noise is skipped, m.</summary>
    public float DetailDistance { get; set; } = 25_000;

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
    /// replaces the visible map when complete (amortises its cost; clouds and sun move slowly).
    /// </summary>
    public int ShadowBands { get; set; } = 4;

    /// <summary>Droplet diameter for the HG + Draine phase function, µm (Jendersie &amp; d'Eon 2023: 5–50).</summary>
    public double DropletDiameter { get; set; } = 15;

    /// <summary>Scale of the isotropic sky/ground ambient term.</summary>
    public float AmbientScale { get; set; } = 1.0f;

    /// <summary>Strength of the Beer-Powder darkening of sunlit edges seen away from the sun (0–1).</summary>
    public float PowderStrength { get; set; } = 0.35f;

    /// <summary>
    /// Scale of the multiple-scattering octaves. Three octaves of single-scattering-shaped lobes miss most of
    /// the energy a thick cloud diffuses back (albedo ≈ 0.8 for τ ≫ 10), so they are boosted.
    /// </summary>
    public float ScatteringScale { get; set; } = 2.0f;

    /// <summary>Octave weight a (Wrenninge 2017 multiple-scattering approximation).</summary>
    public float OctaveWeight { get; set; } = 0.75f;

    /// <summary>Octave extinction factor b: deeper octaves see less optical depth.</summary>
    public float OctaveExtinction { get; set; } = 0.4f;

    /// <summary>Octave anisotropy factor c: deeper octaves are more isotropic.</summary>
    public float OctaveAnisotropy { get; set; } = 0.45f;

    /// <summary>Weight of a freshly marched sample against the reprojected history (0–1).</summary>
    public float TemporalBlend { get; set; } = 0.4f;

    /// <summary>Detail-noise tile size relative to the shape tile.</summary>
    public float DetailScaleRatio { get; set; } = 0.12f;

    /// <summary>Curl-noise domain warp amplitude, as a fraction of the shape-noise tile.</summary>
    public float WarpAmplitude { get; set; } = 0.06f;

    /// <summary>Shape-noise tile size divided by the curl-noise tile size.</summary>
    public float CurlRatio { get; set; } = 1.5f;

    /// <summary>How far the curl lookup slides (in curl tiles) from the base to the top of a layer.</summary>
    public float CurlHeightShift { get; set; } = 0.8f;

    /// <summary>Downwind lean of the layer top, as a fraction of the layer thickness (at most 3 km of it).</summary>
    public float ShearFraction { get; set; } = 0.2f;

    /// <summary>Seed of the 3D noise volumes.</summary>
    public int NoiseSeed { get; set; } = 1;

    /// <summary>Where generated noise volumes are cached (null: <see cref="CloudNoiseCache.DefaultDirectory"/>).</summary>
    public string? CacheDirectory { get; set; }
}

/// <summary>
/// Self-contained volumetric cloud renderer (docs/research/05 §4): ray marches the <see cref="CloudLayers"/>
/// at quarter resolution — one quarter of those pixels per frame in a 2×2 pattern, as in Horizon Zero Dawn
/// (Schneider &amp; Vos 2015) — reprojects the rest temporally, and returns a quarter-resolution target with
/// premultiplied in-scattered radiance (rgb) and transmittance (a), plus a mean-depth target, for any frame
/// organisation to composite. It also renders a Beer shadow map of the clouds along the sun for terrain and
/// aircraft lighting (see <c>CloudsShadow.fxh</c>).
/// </summary>
/// <remarks>
/// Lighting: Beer–Powder, HG + Draine phase (Jendersie &amp; d'Eon 2023), multiple-scattering octaves
/// (Hillaire 2016), sun illuminance per altitude from the atmosphere model and ambient from the sky. The
/// per-frame path allocates nothing.
/// </remarks>
public sealed class CloudRenderer : IDisposable
{
    private const int SunLutSize = 64;
    private const float SunLutMaxAltitude = 20_000f;
    private const int BlueNoiseSize = 64;
    private const int CurlSize = 128;
    private const int CoverageLutSize = 64;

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

    private static readonly BlendState MultiplyBlend = new()
    {
        Name = "CloudMultiply",
        ColorSourceBlend = Blend.Zero,
        ColorDestinationBlend = Blend.SourceColor,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    private static readonly BlendState DepthOnlyBlend = new()
    {
        Name = "CloudDepthOnly",
        ColorWriteChannels = ColorWriteChannels.None,
    };

    private static readonly DepthStencilState DepthWrite = new()
    {
        Name = "CloudDepthWrite",
        DepthBufferEnable = true,
        DepthBufferWriteEnable = true,
        DepthBufferFunction = CompareFunction.LessEqual,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly CloudRendererSettings _settings;
    private readonly Texture3D _shape;
    private readonly Texture3D _shapeLow;
    private readonly Texture3D _detail;
    private readonly Texture2D _blueNoise;
    private readonly Texture2D _curl;
    private readonly Texture2D _coverageLut;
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
    private readonly Vector4[] _shapeOffset = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _detailParams = new Vector4[CloudLayers.MaxVolumetricLayers];
    private readonly Vector4[] _warp = new Vector4[CloudLayers.MaxVolumetricLayers];
    // Draw order by altitude: volumetric layer index, or -1 for the cirrus sheet.
    private readonly int[] _order = new int[CloudLayers.MaxVolumetricLayers + 1];
    private int _orderCount;

    private readonly RenderTargetBinding[] _marchBindings = new RenderTargetBinding[2];
    private readonly RenderTargetBinding[][] _historyBindings = [new RenderTargetBinding[2], new RenderTargetBinding[2]];
    private RenderTarget2D? _march, _marchDepth;
    private readonly RenderTarget2D?[] _history = new RenderTarget2D?[2];
    private readonly RenderTarget2D?[] _historyDepth = new RenderTarget2D?[2];
    private int _historyIndex;
    private bool _historyValid;

    private Texture2D? _weatherTexture;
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
        var lut = new HalfVector4[CoverageLutSize];
        for (int i = 0; i < lut.Length; i++)
            lut[i] = new HalfVector4(thresholds[i], 0, 0, 1);
        _coverageLut = new Texture2D(device, CoverageLutSize, 1, false, SurfaceFormat.HalfVector4);
        _coverageLut.SetData(lut);
        for (int i = 0; i < 2; i++)
            _shadowMaps[i] = new RenderTarget2D(device, _settings.ShadowSize, _settings.ShadowSize, false, SurfaceFormat.HalfVector4,
                DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
    }

    /// <summary>Cloud state to draw; null draws nothing. Setting a new instance re-uploads the weather map.</summary>
    public CloudLayers? Layers
    {
        get => _layers;
        set
        {
            if (ReferenceEquals(value, _layers)) return;
            _layers = value;
            _historyValid = false;
            _weatherTexture?.Dispose();
            _weatherTexture = null;
            if (value is null) return;
            _weatherTexture = new Texture2D(_device, CloudWeatherMap.Size, CloudWeatherMap.Size, false, SurfaceFormat.Color);
            _weatherTexture.SetData(value.WeatherMap.Rgba.ToArray());
        }
    }

    /// <summary>
    /// Direct-sun illuminance after the atmosphere, in the renderer's light units, as a function of altitude
    /// (m MSL) and sun elevation (rad). Gives pink sunsets and lit cloud tops after ground sunset. When
    /// null, <see cref="RenderContext.SunColor"/> is used at every altitude.
    /// </summary>
    public Func<double, double, Vector3>? SunIlluminance { get; set; }

    /// <summary>Ground elevation, m MSL: rays end on this sphere (until a scene depth is supplied).</summary>
    public float GroundAltitude { get; set; }

    /// <summary>Multiplier applied to the output radiance (pre-exposure of an HDR pipeline).</summary>
    public float OutputScale { get; set; } = 1f;

    /// <summary>Sky radiance table layout (columns × rows) used for aerial perspective on the clouds.</summary>
    public Vector2 SkyLutSize { get; set; } = new(SkyLighting.Columns, SkyLighting.Rows);

    /// <summary>Quarter-resolution result of the last <see cref="Render"/>: rgb in-scatter, a transmittance.</summary>
    public RenderTarget2D? Result => _history[_historyIndex];

    /// <summary>Quarter-resolution mean cloud distance along the view ray (m, R channel).</summary>
    public RenderTarget2D? ResultDepth => _historyDepth[_historyIndex];

    /// <summary>Beer shadow map (R: distance to first cloud, km; G: mean extinction, 1/km; B: max optical depth).</summary>
    public Texture2D ShadowMap => _shadowMaps[_shadowFront];

    /// <summary>Whether the shadow map holds valid data (sun above the horizon, volumetric layers present).</summary>
    public bool ShadowValid => _shadowFrontValid && _sunUp && _layers is { Volumetric.Length: > 0 };

    /// <summary>
    /// Renders the clouds for this frame into <see cref="Result"/>. Call before drawing to the back buffer
    /// (it switches render targets). <paramref name="time"/> (s) drifts the layers with their wind.
    /// <paramref name="sceneLinearDepth"/>, if given, is the opaque scene's view-space depth in metres at
    /// any resolution (rays stop there); otherwise rays stop on the ground sphere.
    /// </summary>
    public RenderTarget2D? Render(RenderContext ctx, double time, Texture2D? sceneLinearDepth = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _camera = ctx.CameraPosition;
        if (_layers is null || (_layers.Volumetric.Length == 0 && _layers.Cirrus is null))
            return null;

        EnsureTargets();
        UploadLayers(ctx, time);
        UpdateSunLut(ctx);
        SetFrameParameters(ctx, sceneLinearDepth);

        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;

        RenderShadowMap(ctx);
        RenderMarch(ctx);
        RenderTemporal(ctx);

        _device.SetRenderTarget(null);
        _device.RasterizerState = rasterizer;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.BlendState = BlendState.Opaque;

        _previousViewProjection = ctx.ViewProjection;
        _previousCamera = ctx.CameraPosition;
        _frame++;
        return Result;
    }

    /// <summary>
    /// Blends the last <see cref="Result"/> over the current render target (full-screen, bilinear upsample).
    /// With <paramref name="writeDepth"/>, dense cloud (T &lt; 0.5) also writes its logarithmic depth so that
    /// geometry drawn afterwards is hidden behind it.
    /// </summary>
    public void Composite(RenderContext ctx, CloudCompositeMode mode, bool writeDepth)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (Result is null || _layers is null)
            return;
        var p = _effect.Parameters;
        SetCorners(ctx, Vector2.Zero);
        p["HistoryTexture"]?.SetValue(Result);
        p["HistoryDepthTexture"]?.SetValue(ResultDepth);
        p["Exposure"]?.SetValue(ctx.Exposure);
        p["LogDepthFactor"]?.SetValue(ctx.LogDepthFactor);

        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;
        _device.BlendState = CompositeBlend;
        Draw(mode == CloudCompositeMode.LinearHdr ? "CompositeHdr" : "CompositeLdr");
        if (writeDepth)
        {
            _device.BlendState = DepthOnlyBlend;
            _device.DepthStencilState = DepthWrite;
            Draw("CloudDepth");
        }
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = rasterizer;
    }

    /// <summary>
    /// Verification helper until terrain shaders sample <see cref="ShadowMap"/>: darkens the analytic ground
    /// sphere by the cloud shadow. <paramref name="directFraction"/> is the share of direct sun in the ground
    /// lighting (the ambient part is not shadowed).
    /// </summary>
    public void DrawGroundShadow(RenderContext ctx, float directFraction)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!ShadowValid)
            return;
        SetCorners(ctx, Vector2.Zero);
        ApplyShadowParameters(_effect);
        _effect.Parameters["DirectFraction"]?.SetValue(directFraction);
        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;
        _device.BlendState = MultiplyBlend;
        Draw("GroundShadow");
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = rasterizer;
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
        p["CloudShadowParams"]?.SetValue(new Vector4(1f / _settings.ShadowExtent, _front.Start, ShadowValid ? 1f : 0f, 0f));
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
            float top = (float)_layers.Volumetric[^1].TopMsl;
            _back.Start = Math.Clamp((top - ctx.CameraAltitude + 1000f) / MathF.Max(sun.Y, 0.1f), 1000f, 150_000f);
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

    private void RenderMarch(RenderContext ctx)
    {
        var sub = SubPixelOrder[_frame & 3];
        var target = _history[0]!;
        // March texel q stands for quarter-res pixel 2q + sub: shift the rays accordingly.
        SetCorners(ctx, new Vector2((sub.X - 0.5f) / target.Width, (sub.Y - 0.5f) / target.Height));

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
                p["MarchShapeOffset"]?.SetValue(_shapeOffset[layer]);
                p["MarchDetail"]?.SetValue(_detailParams[layer]);
                p["MarchWarp"]?.SetValue(_warp[layer]);
                Draw("MarchLayer");
            }
        }
    }

    private void RenderTemporal(RenderContext ctx)
    {
        var sub = SubPixelOrder[_frame & 3];
        int previous = _historyIndex;
        _historyIndex ^= 1;
        var target = _history[_historyIndex]!;

        var delta = ctx.CameraPosition - _previousCamera;
        bool valid = _historyValid && delta.Length < 2_000;
        var p = _effect.Parameters;
        SetCorners(ctx, Vector2.Zero);
        p["MarchTexture"]?.SetValue(_march);
        p["MarchDepthTexture"]?.SetValue(_marchDepth);
        p["HistoryTexture"]?.SetValue(_history[previous]);
        p["HistoryDepthTexture"]?.SetValue(_historyDepth[previous]);
        var m = _previousViewProjection;
        p["PrevClipX"]?.SetValue(new Vector4(m.M11, m.M21, m.M31, m.M41));
        p["PrevClipY"]?.SetValue(new Vector4(m.M12, m.M22, m.M32, m.M42));
        p["PrevClipW"]?.SetValue(new Vector4(m.M14, m.M24, m.M34, m.M44));
        p["CameraDelta"]?.SetValue(new Vector3((float)delta.X, (float)delta.Y, (float)delta.Z));
        p["TemporalParams"]?.SetValue(new Vector4(sub.X, sub.Y, valid ? 1f : 0f, _settings.TemporalBlend));
        p["MarchSize"]?.SetValue(new Vector4(_march!.Width, _march.Height, 1f / _march.Width, 1f / _march.Height));
        p["TargetSize"]?.SetValue(new Vector4(target.Width, target.Height, 1f / target.Width, 1f / target.Height));

        _device.SetRenderTargets(_historyBindings[_historyIndex]);
        _device.BlendState = BlendState.Opaque;
        Draw("Temporal");
        _historyValid = true;
    }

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
        p["SunDirection"]?.SetValue(ctx.SunDirection);
        p["CameraAltitude"]?.SetValue(ctx.CameraAltitude);
        p["GroundAltitude"]?.SetValue(GroundAltitude);
        p["MaxDistance"]?.SetValue(_settings.MaxDistance);
        // Golden-ratio sequence decorrelates the blue-noise jitter between frames.
        float temporalOffset = (float)(_frame * 0.61803398875 % 1.0);
        p["MarchParams"]?.SetValue(new Vector4(temporalOffset, _settings.StepsPerLayer, _settings.MinStep, _settings.DetailDistance));
        p["BlueNoiseScale"]?.SetValue(new Vector2(_march!.Width / (float)BlueNoiseSize, _march.Height / (float)BlueNoiseSize));
        p["UseSceneDepth"]?.SetValue(sceneLinearDepth is null ? 0f : 1f);
        if (sceneLinearDepth is not null)
            p["SceneDepthTexture"]?.SetValue(sceneLinearDepth);

        p["SkyAmbient"]?.SetValue(ctx.SkyAmbient);
        p["GroundAmbient"]?.SetValue(ctx.GroundAmbient);
        p["PhaseParams"]?.SetValue(PhaseParameters(_settings.DropletDiameter));
        p["LightParams"]?.SetValue(new Vector4(_settings.AmbientScale, _settings.PowderStrength, _settings.ScatteringScale, OutputScale));
        p["OctaveParams"]?.SetValue(new Vector4(_settings.OctaveWeight, _settings.OctaveExtinction, _settings.OctaveAnisotropy, 0));
        p["HazeParams"]?.SetValue(new Vector4(ctx.FogDensity, ctx.FogHeight, SkyLutSize.X, SkyLutSize.Y));
        p["SkyLutTexture"]?.SetValue(ctx.SkyLut);
        p["SunLutTexture"]?.SetValue(_sunLut);
        p["SunLutParams"]?.SetValue(new Vector4(1f / SunLutMaxAltitude, SunLutMaxAltitude, (SunLutSize - 1f) / SunLutSize, 0.5f / SunLutSize));

        p["ShapeTexture"]?.SetValue(_shape);
        p["ShapeLowTexture"]?.SetValue(_shapeLow);
        p["DetailTexture"]?.SetValue(_detail);
        p["WeatherTexture"]?.SetValue(_weatherTexture);
        p["BlueNoiseTexture"]?.SetValue(_blueNoise);
        p["CurlTexture"]?.SetValue(_curl);
        p["CoverageLutTexture"]?.SetValue(_coverageLut);
        p["CoverageLutParams"]?.SetValue(new Vector4((CoverageLutSize - 1f) / CoverageLutSize, 0.5f / CoverageLutSize, 0, 0));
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
        var cam = ctx.CameraPosition; // render space: x east, y up, z south
        var volumetric = layers.Volumetric;
        for (int i = 0; i < CloudLayers.MaxVolumetricLayers; i++)
        {
            if (i >= volumetric.Length)
            {
                // Unused slots sit far above everything so the shadow pass never selects them.
                _geom[i] = new Vector4(1e6f, 1e6f + 1, 1, 0);
                continue;
            }
            var l = volumetric[i];
            var prof = CloudLayers.Profile(l.Type);
            double tile = CloudLayers.WeatherTileSize(prof);
            var (offU, offV) = CloudWeatherMap.LayerOffset(i);
            double u0 = (cam.X - l.WindEast * time) / tile + offU;
            double v0 = (-cam.Z - l.WindNorth * time) / tile + offV;
            double shapeScale = prof.ShapeScale;
            double detailScale = shapeScale * _settings.DetailScaleRatio;
            double ex = cam.X - l.WindEast * time, sz = cam.Z + l.WindNorth * time;

            _geom[i] = new Vector4((float)l.BaseMsl, (float)l.TopMsl, (float)(1.0 / l.Thickness), (float)prof.SigmaMax);
            _profile[i] = new Vector4((float)prof.ProfileA, (float)prof.ProfileB, (float)prof.ProfileC, (float)prof.ProfileD);
            _shapeParams[i] = new Vector4((float)prof.Erosion, (float)prof.Cellularity, (float)prof.Anvil, (float)l.Coverage);
            _weather[i] = new Vector4((float)(1.0 / tile), (float)layers.FieldMedian(i), (float)layers.FieldGain(i), (float)(1.0 / shapeScale));
            _weatherUv[i] = new Vector4(Frac(u0), Frac(v0),
                Frac(u0 * CloudWeatherMap.LargeScale + 0.31), Frac(v0 * CloudWeatherMap.LargeScale + 0.73));
            // Noise coordinates are rotated (CloudNoise.ShapeRotation): the camera part of the offset is the
            // rotated, drifted camera position modulo the tile, computed in double.
            _shapeOffset[i] = RotatedOffset(CloudNoise.ShapeRotation, ex, sz, shapeScale, 0);
            _detailParams[i] = RotatedOffset(CloudNoise.DetailRotation, ex, sz, detailScale, (float)(1.0 / detailScale));
            // Wind shear leans the tops downwind (calm: a light westerly so towers are never perfectly upright).
            double windLength = Math.Sqrt(l.WindEast * l.WindEast + l.WindNorth * l.WindNorth);
            double dirE = windLength > 0.1 ? l.WindEast / windLength : 0.94, dirN = windLength > 0.1 ? l.WindNorth / windLength : 0.34;
            double shear = _settings.ShearFraction * Math.Min(l.Thickness, 3000.0);
            double curlScale = shapeScale / _settings.CurlRatio;
            _warp[i] = new Vector4((float)(dirE * shear), (float)(-dirN * shear), Frac(ex / curlScale), Frac(sz / curlScale));
        }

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
        p["LayerShapeOffset"]?.SetValue(_shapeOffset);
        p["LayerDetail"]?.SetValue(_detailParams);
        p["LayerWarp"]?.SetValue(_warp);

        if (layers.Cirrus is { } ci)
        {
            var cp = CloudLayers.Profile(CloudType.Cirrus);
            double scale = cp.ShapeScale;
            // Streaks along the wind (default: west-east when calm).
            double windLength = Math.Sqrt(ci.WindEast * ci.WindEast + ci.WindNorth * ci.WindNorth);
            double dirE = windLength > 0.1 ? ci.WindEast / windLength : 0.94, dirN = windLength > 0.1 ? ci.WindNorth / windLength : 0.34;
            p["CirrusGeom"]?.SetValue(new Vector4((float)cirrusAltitude, (float)(cp.SigmaMax * ci.Thickness * 2.0),
                (float)(1.0 / scale), (float)ci.Coverage));
            p["CirrusUv"]?.SetValue(new Vector4(Frac((cam.X - ci.WindEast * time) / scale), Frac((-cam.Z - ci.WindNorth * time) / scale),
                (float)dirE, (float)dirN));
        }
        else
        {
            p["CirrusGeom"]?.SetValue(new Vector4(1e6f, 0, 0, 0));
        }
    }

    private void UpdateSunLut(RenderContext ctx)
    {
        double elevation = Math.Asin(Math.Clamp(ctx.SunDirection.Y, -1f, 1f));
        if (SunIlluminance is null)
        {
            if (ctx.SunColor == _sunLutFallback && double.IsNaN(_sunLutElevation))
                return;
            _sunLutFallback = ctx.SunColor;
            _sunLutElevation = double.NaN;
            for (int i = 0; i < SunLutSize; i++)
                _sunLutData[i] = new HalfVector4(ctx.SunColor.X, ctx.SunColor.Y, ctx.SunColor.Z, 1);
            _sunLut.SetData(_sunLutData);
            return;
        }
        if (Math.Abs(elevation - _sunLutElevation) < 0.05 * Math.PI / 180)
            return;
        _sunLutElevation = elevation;
        for (int i = 0; i < SunLutSize; i++)
        {
            double altitude = i / (SunLutSize - 1.0) * SunLutMaxAltitude;
            var e = SunIlluminance(altitude, elevation);
            _sunLutData[i] = new HalfVector4(e.X, e.Y, e.Z, 1);
        }
        _sunLut.SetData(_sunLutData);
    }

    // ---- Resources -----------------------------------------------------------------------------------

    private void EnsureTargets()
    {
        var pp = _device.PresentationParameters;
        int marchW = Math.Max(1, (pp.BackBufferWidth + 3) / 4), marchH = Math.Max(1, (pp.BackBufferHeight + 3) / 4);
        if (_march is not null && _march.Width == marchW && _march.Height == marchH)
            return;

        DisposeTargets();
        _march = new RenderTarget2D(_device, marchW, marchH, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        _marchDepth = new RenderTarget2D(_device, marchW, marchH, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        _marchBindings[0] = new RenderTargetBinding(_march);
        _marchBindings[1] = new RenderTargetBinding(_marchDepth);
        for (int i = 0; i < 2; i++)
        {
            _history[i] = new RenderTarget2D(_device, marchW * 2, marchH * 2, false, SurfaceFormat.HalfVector4,
                DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _historyDepth[i] = new RenderTarget2D(_device, marchW * 2, marchH * 2, false, SurfaceFormat.Single,
                DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
            _historyBindings[i][0] = new RenderTargetBinding(_history[i]);
            _historyBindings[i][1] = new RenderTargetBinding(_historyDepth[i]);
        }
        _historyValid = false;
    }

    private void DisposeTargets()
    {
        _march?.Dispose();
        _marchDepth?.Dispose();
        for (int i = 0; i < 2; i++)
        {
            _history[i]?.Dispose();
            _historyDepth[i]?.Dispose();
            _history[i] = null;
            _historyDepth[i] = null;
        }
    }

    // MonoGame 3.8 DesktopGL cannot create mipmapped Texture3D ("does not yet support mipmaps"), so the
    // coarse level the far field and the light march need is a separate volume (see ShapeDensity in Clouds.fx).
    private static Texture3D CreateVolume(GraphicsDevice device, byte[] data, int size)
    {
        var texture = new Texture3D(device, size, size, size, false, SurfaceFormat.Color);
        texture.SetData(0, 0, 0, size, size, 0, size, data, 0, data.Length);
        return texture;
    }

    private static float Frac(double v) => (float)(v - Math.Floor(v));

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
        _coverageLut.Dispose();
        _sunLut.Dispose();
        _shadowMaps[0].Dispose();
        _shadowMaps[1].Dispose();
        _weatherTexture?.Dispose();
    }
}
