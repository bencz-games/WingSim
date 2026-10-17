using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Clouds;
using WingSim.Engine.Graphics.Lights;
using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Atmosphere;

/// <summary>Quality settings of <see cref="AtmosphereRenderer"/>.</summary>
public sealed class AtmosphereRendererSettings
{
    /// <summary>March samples per pixel (half resolution) with fog or precipitation only.</summary>
    public int Steps { get; set; } = 8;

    /// <summary>March samples when crepuscular rays or rain shafts need the long range.</summary>
    public int LongSteps { get; set; } = 16;

    /// <summary>
    /// Resolution divisor of the march (2: half, 4: quarter resolution). The medium is smooth (fog, rain, snow,
    /// shafts) and the depth-aware upsample with the edge march keeps silhouettes: at a quarter the march costs
    /// 0.29 instead of 1.08 ms on the GTX 1050 Ti (fog, snow, Cb at SBGR, 1600×900) with images within 0.7 levels
    /// on average and the same temporal stability in rain.
    /// </summary>
    public int Divisor { get; set; } = 4;

    /// <summary>How far the haze shadowing (god rays) is integrated, m.</summary>
    public float GodRayDistance { get; set; } = 30_000;

    /// <summary>How far rain shafts are marched, m (a Cb at 20 NM must show its shaft).</summary>
    public float ShaftDistance { get; set; } = 60_000;

    /// <summary>Strength of the haze shadowing behind clouds (1 = physical single scattering).</summary>
    public float HazeShadowing { get; set; } = 1f;

    /// <summary>Single-scattering albedo of fog and rain.</summary>
    public float MediumAlbedo { get; set; } = 0.97f;

    /// <summary>Forward-scattering asymmetry of fog droplets for the phase function.</summary>
    public float FogAsymmetry { get; set; } = 0.75f;

    /// <summary>Size of the fog-patch noise tile, m.</summary>
    public float PatchTile { get; set; } = 3_000f;

    /// <summary>Extinction of a rain shaft under a Cb core, 1/m (heavy shower ≈ 1.5 km visibility).</summary>
    public float CumulonimbusShaftExtinction { get; set; } = 1.0e-3f;

    /// <summary>Extinction of a shower under towering cumulus, 1/m.</summary>
    public float ToweringCumulusShaftExtinction { get; set; } = 5e-4f;
}

/// <summary>
/// Weather medium of the HDR frame (docs/research/05 §3.4, §4.10, §6.4): fog and mist with height falloff
/// and patches, precipitation below the cloud base and in shafts under Cb/TCu, crepuscular rays (the haze's
/// sun light removed in the clouds' shadows) and the beams of the aircraft's lights. Runs after the clouds
/// have been composited, over the opaque scene's depth, as a quarter-resolution ray march whose samples are seen
/// through the clouds' transmittance function (the medium behind a cloud is hidden by it as much as it is opaque:
/// no step where a cloud crosses half opacity) plus a full-resolution composite whose transmittance is recomputed per
/// pixel, so silhouettes in fog stay sharp. It draws the
/// <see cref="AtmosphericMedium"/> of the weather snapshot: the extinctions are the physics' own, so the
/// runway lights fade out at the reported RVR. Allocation free per frame.
/// </summary>
public sealed class AtmosphereRenderer : IVolumetricRenderer, IDisposable
{
    private const int NoiseSize = 128;
    private const int BlueNoiseSize = 64;
    private const int MaxBeams = 4;

    private static readonly BlendState CompositeBlend = new()
    {
        Name = "AtmosphereComposite",
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.SourceAlpha,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly Post.FullScreenTriangle _triangle;
    private readonly Texture2D _noise;
    private readonly Texture2D _blueNoise;
    private readonly RenderTargetBinding[] _bindings = new RenderTargetBinding[2];
    private readonly Vector4[] _beamPosition = new Vector4[MaxBeams], _beamAxis = new Vector4[MaxBeams], _beamColor = new Vector4[MaxBeams], _beamLobe = new Vector4[MaxBeams];
    private readonly int[] _selected = new int[16];
    private RenderTarget2D? _march, _marchDepth, _blurred;
    private bool _active;
    private double _jitterPhase;

    public AtmosphereRenderer(GraphicsDevice device, Effect effect, AtmosphereRendererSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(effect);
        _device = device;
        _effect = effect;
        _uniforms = new SceneUniforms(effect);
        _triangle = new Post.FullScreenTriangle(device);
        Settings = settings ?? new AtmosphereRendererSettings();

        // Tileable two-octave patch noise (R, G: independent fields).
        var texels = new Color[NoiseSize * NoiseSize];
        for (int y = 0; y < NoiseSize; y++)
        for (int x = 0; x < NoiseSize; x++)
        {
            float u = (x + 0.5f) / NoiseSize * 4, v = (y + 0.5f) / NoiseSize * 4;
            float r = 0.5f + 0.5f * (CloudNoise.Perlin(u, v, 0.3f, 4, 11u) * 0.7f + CloudNoise.Perlin(u * 2, v * 2, 0.7f, 8, 12u) * 0.3f);
            float g = 0.5f + 0.5f * (CloudNoise.Perlin(u, v, 0.5f, 4, 13u) * 0.6f + CloudNoise.Perlin(u * 4, v * 4, 0.1f, 16, 14u) * 0.4f);
            texels[y * NoiseSize + x] = new Color(Math.Clamp(r, 0f, 1f), Math.Clamp(g, 0f, 1f), 0f, 1f);
        }
        _noise = new Texture2D(device, NoiseSize, NoiseSize, false, SurfaceFormat.Color);
        _noise.SetData(texels);
        var blue = BlueNoise.Generate(BlueNoiseSize, 7);
        var blueRgba = new Color[blue.Length];
        for (int i = 0; i < blue.Length; i++)
            blueRgba[i] = new Color(blue[i], blue[i], blue[i], blue[i]);
        _blueNoise = new Texture2D(device, BlueNoiseSize, BlueNoiseSize, false, SurfaceFormat.Color);
        _blueNoise.SetData(blueRgba);
    }

    public AtmosphereRendererSettings Settings { get; }

    /// <summary>The medium to draw (from the weather snapshot); null or clear air draws nothing.</summary>
    public AtmosphericMedium? Medium { get; set; }

    /// <summary>Cloud renderer for the shadow map and the shaft layer (null: no clouds).</summary>
    public CloudRenderer? Clouds { get; set; }

    /// <summary>The frame's local lights (landing-light beams); null: none.</summary>
    public FrameLights? Lights { get; set; }

    /// <summary>
    /// Direct sun above the weather (lux · PreExposure), as returned by <see cref="WeatherVisuals.Apply"/>; the
    /// march attenuates it through the fog per sample. Zero: use the context's sun.
    /// </summary>
    public Vector3 SunAboveWeather { get; set; }

    /// <summary>
    /// Distance from the camera within which there is no medium, m: from the cockpit the windscreen is the
    /// boundary (rain and fog are outside), elsewhere 0.
    /// </summary>
    public float MediumStartDistance { get; set; }

    /// <summary>GPU timestamps (<c>--gpu-timing</c>): the march is timed apart from the composite.</summary>
    public GpuProfiler? Profiler { get; set; }

    /// <summary>Simulation time, s (drift of the fog patches).</summary>
    public double Time { get; set; }

    /// <summary>Whether the last frame drew anything (diagnostics).</summary>
    public bool Active => _active;

    /// <inheritdoc />
    public void Render(in VolumetricFrameInputs inputs)
    {
        var ctx = inputs.Context;
        _active = false;
        if (Medium is not { } medium)
        {
            SetField(NoFog, default, NoPrecipitation, Vector4.Zero, default, default, null);
            return;
        }

        bool fog = medium.Fog is { Extinction: > 1e-6 };
        bool precip = medium.Precipitation is { Extinction: > 1e-7 };
        bool shafts = false;
        Vector4 shaftWeather = default, shaftUv = default, shaftShape = default;
        float shaftBase = 0, shaftSigma = 0;
        if (Clouds is { } clouds && clouds.TryGetShaftLayer(out var type, out shaftWeather, out shaftUv, out shaftShape, out shaftBase))
        {
            shafts = true;
            shaftSigma = type == CloudType.Cumulonimbus ? Settings.CumulonimbusShaftExtinction : Settings.ToweringCumulusShaftExtinction;
        }
        // Crepuscular rays need gaps: broken or scattered cloud (under an overcast or in clear sky there are none).
        bool gaps = false;
        if (Clouds?.Layers is { } layers)
        {
            foreach (var l in layers.Volumetric)
                gaps |= l.Coverage is > 0.12 and < 0.9;
        }
        bool godRays = gaps && Clouds is { ShadowValid: true } && Settings.HazeShadowing > 0 && ctx.SunDirection.Y > 0.02f;
        if (!fog && !precip && !shafts && !godRays)
        {
            SetField(NoFog, default, NoPrecipitation, Vector4.Zero, default, default, null);
            return;
        }
        _active = true;

        EnsureTargets(inputs.Width, inputs.Height);
        var p = _effect.Parameters;
        _uniforms.Apply(ctx);
        if (SunAboveWeather != Vector3.Zero)
            p["SunColor"]?.SetValue(SunAboveWeather);
        SetCorners(ctx);
        if (Clouds is { } c)
        {
            c.ApplyShadowParameters(_effect);
            c.ApplyTransmittanceParameters(_effect);
        }
        else
        {
            p["CloudShadowParams"]?.SetValue(Vector4.Zero);
            p["CloudTransmittanceParams"]?.SetValue(Vector4.Zero);
        }

        // Fog layer.
        var fogParams = NoFog;
        var fogPatch = Vector4.Zero;
        if (medium.Fog is { } f && fog)
        {
            double tile = Settings.PatchTile;
            var cam = ctx.CameraPosition + (Clouds?.WeatherOrigin ?? default); // x east, z south; continuous across re-anchoring
            double u = (cam.X - f.DriftEast * Time) / tile, v = (-cam.Z - f.DriftNorth * Time) / tile;
            fogParams = new Vector4((float)f.Extinction, (float)f.KneeMsl, (float)(1 / f.ScaleHeight), (float)f.Patchiness);
            fogPatch = new Vector4(Frac(u), Frac(v), (float)(1 / tile), f.Kind == FogKind.Mist ? 1 : 0);
        }
        var pr = medium.Precipitation;
        bool showersOnly = pr is { Showers: true } && shafts;
        var precipParams = new Vector4(precip ? (float)pr!.Value.Extinction : 0, precip ? (float)pr!.Value.BaseMsl : -1e6f,
            showersOnly ? 1 : 0, (float)medium.StationElevation);
        // Showers at the station make the shafts denser (they are what falls on it).
        float shaftScale = showersOnly ? MathF.Max(1f, (float)(pr!.Value.Extinction / Math.Max(shaftSigma, 1e-6f))) : 1f;
        SetField(fogParams, fogPatch, precipParams,
            shafts ? new Vector4(shaftWeather.X, shaftWeather.Y, shaftWeather.Z, 1) : Vector4.Zero, shaftUv,
            new Vector4(shaftShape.Y, shaftShape.W, shaftSigma * shaftScale, shaftBase), Clouds?.WeatherTexture);
        ApplyMediumParameters(_effect);
        p["BlueNoiseTexture"]?.SetValue(_blueNoise);
        p["SceneDepthTexture"]?.SetValue(inputs.LinearDepth);

        float shadowTop = 0;
        if (Clouds?.Layers is { } cl)
        {
            foreach (var l in cl.Volumetric)
                shadowTop = MathF.Max(shadowTop, (float)l.TopMsl);
        }
        p["ShadowTop"]?.SetValue(shadowTop);
        p["MediumStart"]?.SetValue(MediumStartDistance);
        bool longRange = godRays || shafts;
        float maxDistance = shafts ? Settings.ShaftDistance : godRays ? Settings.GodRayDistance : 20_000f;
        float temporal = ctx.JitterPixels != Vector2.Zero ? (float)_jitterPhase : 0f;
        p["MarchParams"]?.SetValue(new Vector4(longRange ? Settings.LongSteps : Settings.Steps, maxDistance, temporal,
            godRays ? Settings.HazeShadowing : 0f));
        int beams = SetLights(ctx);
        p["LightParams"]?.SetValue(new Vector4(0f, 0f, beams, 0f));
        var march = _march!;
        p["BlueNoiseScale"]?.SetValue(new Vector2(march.Width / (float)BlueNoiseSize, march.Height / (float)BlueNoiseSize));
        p["TargetSize"]?.SetValue(new Vector4(march.Width, march.Height, 1f / march.Width, 1f / march.Height));

        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;
        _device.BlendState = BlendState.Opaque;
        Profiler?.Begin(GpuSection.AtmosphereMarch);
        _device.SetRenderTargets(_bindings);
        _device.Viewport = new Viewport(0, 0, march.Width, march.Height);
        _effect.CurrentTechnique = _effect.Techniques["March"];
        _triangle.Draw(_effect);
        _device.SetRenderTarget(_blurred);
        _device.Viewport = new Viewport(0, 0, march.Width, march.Height);
        p["MarchTexture"]?.SetValue(_march);
        p["MarchDepthTexture"]?.SetValue(_marchDepth);
        _effect.CurrentTechnique = _effect.Techniques["Blur"];
        _triangle.Draw(_effect);
        Profiler?.End(GpuSection.AtmosphereMarch);
        _device.RasterizerState = rasterizer;
        _jitterPhase = (_jitterPhase + 0.6180339887498949) % 1.0;
    }

    /// <inheritdoc />
    public void RestartSequences() => _jitterPhase = 0;

    /// <inheritdoc />
    public void Composite(in VolumetricFrameInputs inputs)
    {
        if (!_active)
            return;
        var p = _effect.Parameters;
        p["MarchTexture"]?.SetValue(_blurred);
        p["MarchDepthTexture"]?.SetValue(_marchDepth);
        p["SceneDepthTexture"]?.SetValue(inputs.LinearDepth);
        var rasterizer = _device.RasterizerState;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.DepthStencilState = DepthStencilState.None;
        _device.BlendState = CompositeBlend;
        _effect.CurrentTechnique = _effect.Techniques["Composite"];
        _triangle.Draw(_effect);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = rasterizer;
    }

    /// <inheritdoc />
    public void ApplyShadowParameters(Effect effect)
    {
        // The medium casts no shadow map of its own; fog dims the sun on surfaces through the sky tables.
    }

    /// <inheritdoc />
    /// <remarks>The closed form only: the fog patches and the precipitation shafts are left out.</remarks>
    public void ApplyTransmittanceParameters(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        p["FogParams"]?.SetValue(_active ? _fogParams : NoFog);
        p["PrecipParams"]?.SetValue(_active ? _precipParams : NoPrecipitation);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The last frame's field (Atmosphere/WeatherField.hlsli): fog with its patches, precipitation, the shafts on the
    /// clouds' weather map, the medium's light (the diffuse field's scale, the fog phase, the albedo).
    /// </remarks>
    public void ApplyMediumParameters(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        p["FogParams"]?.SetValue(_fogParams);
        p["FogPatch"]?.SetValue(_fogPatch);
        p["PrecipParams"]?.SetValue(_precipParams);
        p["ShaftLayer"]?.SetValue(_shaftLayer);
        p["ShaftUv"]?.SetValue(_shaftUv);
        p["ShaftShape"]?.SetValue(_shaftShape);
        // The ambient radiances are already the light under the clouds (the column transport, CloudColumn.ApplyAmbient).
        p["MediumLight"]?.SetValue(new Vector4(1f, Settings.FogAsymmetry, 0f, Settings.MediumAlbedo));
        p["NoiseTexture"]?.SetValue(_noise);
        p["WeatherTexture"]?.SetValue(_weatherTexture ?? _noise);
    }

    /// <inheritdoc />
    public int MediumVersion => _mediumVersion;

    // The field of this frame; the version moves when it changes (the environment is rebuilt with it).
    private void SetField(Vector4 fogParams, Vector4 fogPatch, Vector4 precipParams, Vector4 shaftLayer, Vector4 shaftUv,
                          Vector4 shaftShape, Texture2D? weather)
    {
        // The patches and the shafts' uv drift every frame; the environment follows the field's kind and strength.
        if (fogParams != _fogParams || precipParams != _precipParams || shaftLayer != _shaftLayer
            || shaftShape != _shaftShape || !ReferenceEquals(weather, _weatherTexture))
            _mediumVersion++;
        _fogParams = fogParams;
        _fogPatch = fogPatch;
        _precipParams = precipParams;
        _shaftLayer = shaftLayer;
        _shaftUv = shaftUv;
        _shaftShape = shaftShape;
        _weatherTexture = weather;
    }

    private static readonly Vector4 NoFog = new(0, -1e6f, 1, 0);
    private static readonly Vector4 NoPrecipitation = new(0, -1e6f, 0, 0);
    private Vector4 _fogParams = NoFog, _precipParams = NoPrecipitation, _fogPatch, _shaftLayer, _shaftUv, _shaftShape;
    private Texture2D? _weatherTexture;
    private int _mediumVersion;

    // The brightest directional lights (landing, taxi, turnoff) as beams; pre-exposed intensities.
    private int SetLights(RenderContext ctx)
    {
        if (Lights is not { } frameLights || frameLights.Lights.Length == 0)
            return 0;
        var lights = frameLights.Lights;
        int count = LocalLightBudget.Select(lights, _selected);
        int beams = 0;
        for (int k = 0; k < count && beams < MaxBeams; k++)
        {
            ref readonly var l = ref lights[_selected[k]];
            if (l.CosCutoff < 0.3f || l.Flux <= 0)
                continue; // omnidirectional lamps (nav, beacon) light the fog around them, not a beam
            var color = l.Color * ctx.PreExposure;
            _beamPosition[beams] = new Vector4(l.Position.X, l.Position.Y, l.Position.Z, MathF.Max(l.SourceRadius, 0.3f));
            _beamAxis[beams] = new Vector4(l.Axis.X, l.Axis.Y, l.Axis.Z, l.CosCutoff);
            _beamColor[beams] = new Vector4(color.X, color.Y, color.Z, l.CutoffFade);
            _beamLobe[beams] = new Vector4(l.CoreSharpness, l.CoreWeight, l.SpillSharpness, l.SpillWeight);
            beams++;
        }
        var p = _effect.Parameters;
        p["BeamPosition"]?.SetValue(_beamPosition);
        p["BeamAxis"]?.SetValue(_beamAxis);
        p["BeamColor"]?.SetValue(_beamColor);
        p["BeamLobe"]?.SetValue(_beamLobe);
        return beams;
    }

    private void SetCorners(RenderContext ctx)
    {
        float ty = MathF.Tan(ctx.FieldOfView * 0.5f);
        float tx = ty * ctx.AspectRatio;
        var cameraToWorld = Matrix.Transpose(ctx.View);
        var p = _effect.Parameters;
        p["CornerTopLeft"]?.SetValue(Vector3.TransformNormal(new Vector3(-tx, ty, -1f), cameraToWorld));
        p["CornerTopRight"]?.SetValue(Vector3.TransformNormal(new Vector3(tx, ty, -1f), cameraToWorld));
        p["CornerBottomLeft"]?.SetValue(Vector3.TransformNormal(new Vector3(-tx, -ty, -1f), cameraToWorld));
        p["CornerBottomRight"]?.SetValue(Vector3.TransformNormal(new Vector3(tx, -ty, -1f), cameraToWorld));
    }

    private void EnsureTargets(int width, int height)
    {
        int d = Math.Clamp(Settings.Divisor, 1, 8);
        int w = Math.Max(1, (width + d - 1) / d), h = Math.Max(1, (height + d - 1) / d);
        if (_march is not null && _march.Width == w && _march.Height == h)
            return;
        _march?.Dispose();
        _marchDepth?.Dispose();
        _blurred?.Dispose();
        _blurred = new RenderTarget2D(_device, w, h, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        _march = new RenderTarget2D(_device, w, h, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        _marchDepth = new RenderTarget2D(_device, w, h, false, SurfaceFormat.Single, DepthFormat.None);
        _bindings[0] = new RenderTargetBinding(_march);
        _bindings[1] = new RenderTargetBinding(_marchDepth);
    }

    private static float Frac(double v) => (float)(v - Math.Floor(v));

    public void Dispose()
    {
        _march?.Dispose();
        _marchDepth?.Dispose();
        _blurred?.Dispose();
        _noise.Dispose();
        _blueNoise.Dispose();
        _triangle.Dispose();
    }
}
