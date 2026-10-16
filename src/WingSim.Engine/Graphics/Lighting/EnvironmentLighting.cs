using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Graphics.PackedVector;
using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Image-based lighting from the live sky (Hillaire 2020 tables, SkyLighting) and the lit ground:
/// <list type="bullet">
/// <item>diffuse: L2 spherical harmonics projected on the CPU from the same tables the GPU samples,
/// split into the sky (+ haze) and the lit-ground parts so the shaders can darken the ground the aircraft
/// shadows; no read-back (a GetData submits and waits for the frame);</item>
/// <item>specular: the environment rendered into an octahedral map and GGX-prefiltered into a
/// 5-level atlas (MonoGame cannot render into mip levels), with the split-sum DFG table (Karis 2013)
/// built once on the CPU.</item>
/// </list>
/// With clouds both see the layers in front of the clear sky and ground through one model, the column transport
/// (research 14 N1 §3.2): the GPU environment reads the clouds' column map (<c>Atmosphere/CloudColumn.hlsli</c>), the
/// diffuse harmonics its CPU twin (<see cref="CloudColumnRadianceField"/>) on the probe's column.
/// The sun disc is not in the environment: it is the shadowed direct light. Rebuilt only when the sky
/// tables change, the sun moves by <see cref="LightingSettings.IblSunThreshold"/> or the probe height or
/// ground radiance change noticeably; in between only the pre-exposure ratio is updated.
/// <para>
/// At night (horizontal illuminance under <see cref="NightIlluminance"/>) the specular environment also carries the
/// local light the probe (the aircraft) sees around it: the pools of the brightest ground-lighting local lights (apron
/// floodlights, its own landing and taxi lamps; <see cref="GroundLights"/> of them, evaluated per texel on a ground of
/// albedo <see cref="GroundAlbedo"/>) and the airport's runway, taxiway and approach lights splatted by
/// <see cref="Lights"/>, into a second specular atlas that only the aircraft's shader reads (the probe is at the
/// aircraft: terrain and pavement far from it would reflect lights from the wrong place, so they keep the sky-only
/// atlas). That layer moves with the aircraft: the local atlas alone is rebuilt when the probe moved
/// more than <see cref="LayerMove"/> or the lights changed, at most every <see cref="LayerInterval"/> frames
/// (≈ 0.3–0.5 ms per rebuild on a GTX 1050 Ti). The diffuse SH keep the sky and ground only: the pools already light
/// the airframe as bounce lights (LocalLight.GroundBounce).
/// </para>
/// </summary>
public sealed class EnvironmentLighting : IDisposable
{
    private const int SourceSize = 128, AtlasWidth = 256, AtlasHeight = 128, Levels = 5;
    private const int ShBands = 32;   // equal-area grid 32 × 64 = 2048 samples per projection

    /// <summary>Most local lights whose pools are drawn on the environment's ground (Ibl.fx: ENV_GROUND_LIGHTS).</summary>
    public const int GroundLights = 8;

    /// <summary>Albedo of the ground the pools are drawn on (apron and runway paving).</summary>
    public const float GroundAlbedo = (float)WingSim.Engine.Graphics.Lights.FloodlightLobe.ApronAlbedo;

    /// <summary>Horizontal illuminance (lux) below which the local light layer is drawn: dusk and night.</summary>
    public const float NightIlluminance = 50f;

    /// <summary>Probe movement (m) that rebuilds the local light layer.</summary>
    public const double LayerMove = 1.0;

    /// <summary>Fewest frames between two rebuilds of the local light layer.</summary>
    public const int LayerInterval = 3;

    /// <summary>Highest probe above the ground whose pools are drawn, m (higher, the lamps' pools are far and faint).</summary>
    public const float PoolHeight = 300f;

    private readonly GraphicsDevice _device;
    private readonly LightingSettings _settings;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectTechnique _environment, _prefilter;
    private readonly EffectParameter? _ground, _probeHeight, _roughness, _sourceSize, _source;
    private readonly RenderTarget2D _sourceMap, _atlas, _localSource, _localAtlas;
    private float _localExposure = 1;     // pre-exposure of the local light atlas
    private readonly Texture2D _dfg;
    private readonly SkyRadianceField _field = new();
    private readonly ShL2 _shSky = new(), _shGround = new();
    private float _buildExposure = 1;     // pre-exposure of the diffuse SH
    private float _specularExposure = 1;  // pre-exposure of the specular atlas
    private int _tableVersion = -1;
    private Vector3 _builtSun;
    private float _builtHeight = float.NaN;
    private Vector3 _builtGround;
    private int _builtCloudVersion = -1;
    private int _builtMediumVersion = int.MinValue;
    private readonly CloudColumnRadianceField _cloudField = new();
    private readonly WingSim.Environment.Weather.ColumnFluxes[] _fluxes = new WingSim.Environment.Weather.ColumnFluxes[WingSim.Environment.Weather.CloudColumnTransport.MaxLayers];
    private readonly EffectParameter? _groundPosition, _groundColor, _groundAxis, _groundLobe, _groundCount;
    private readonly Vector4[] _groundPositions = new Vector4[GroundLights], _groundColors = new Vector4[GroundLights];
    private readonly Vector4[] _groundAxes = new Vector4[GroundLights], _groundLobes = new Vector4[GroundLights];
    private int _groundLightCount, _framesSinceLayer;
    private bool _layerActive, _layerBuilt;
    private Vec3d _layerProbe;
    private Vector3 _layerCentroid, _builtCentroid;
    private float _layerFlux, _builtFlux;
    private Vector3 _probe;

    /// <summary>The airport's lights for the environment's local light layer (null = none).</summary>
    public IEnvironmentLights? Lights { get; set; }

    /// <summary>
    /// The environment map's mean luminance (cd/m², the pre-exposure removed) within ±1° of each elevation in
    /// <paramref name="elevationsDeg"/> (render-space y up), over every azimuth, or within ±15° of the azimuth of
    /// <paramref name="towards"/> when it is not zero, into <paramref name="luminance"/>: the audit line of the captures for
    /// what wet and glossy surfaces reflect, against the sky the frame shows. Reads the map back (stalls the pipeline):
    /// diagnostics only.
    /// </summary>
    public void ReadElevationProfile(ReadOnlySpan<float> elevationsDeg, Span<double> luminance, Vector3 towards = default)
    {
        double ax = towards.X, az = towards.Z, alen = Math.Sqrt(ax * ax + az * az);
        bool sector = alen > 1e-6;
        var texels = new HalfVector4[SourceSize * SourceSize];
        _sourceMap.GetData(0, null, texels, 0, texels.Length);
        Span<double> counts = stackalloc double[elevationsDeg.Length];
        luminance[..elevationsDeg.Length].Clear();
        for (int y = 0; y < SourceSize; y++)
        {
            for (int x = 0; x < SourceSize; x++)
            {
                var d = Octahedral.Decode((x + 0.5) / SourceSize, (y + 0.5) / SourceSize);
                double elevation = Math.Asin(Math.Clamp(d.Y, -1, 1)) * 180 / Math.PI;
                if (sector)
                {
                    double hl = Math.Sqrt(d.X * d.X + d.Z * d.Z);
                    if (hl < 1e-6 || (d.X * ax + d.Z * az) / (hl * alen) < Math.Cos(15 * Math.PI / 180))
                        continue;
                }
                for (int k = 0; k < elevationsDeg.Length; k++)
                {
                    if (Math.Abs(elevation - elevationsDeg[k]) > 1)
                        continue;
                    var c = texels[y * SourceSize + x].ToVector4();
                    luminance[k] += 0.2126 * c.X + 0.7152 * c.Y + 0.0722 * c.Z;
                    counts[k]++;
                }
            }
        }
        for (int k = 0; k < elevationsDeg.Length; k++)
            luminance[k] = counts[k] > 0 ? luminance[k] / counts[k] / _specularExposure : double.NaN;
    }

    public EnvironmentLighting(GraphicsDevice device, Effect iblEffect, FullScreenTriangle triangle, LightingSettings settings)
    {
        _device = device;
        _settings = settings;
        _triangle = triangle;
        _effect = iblEffect;
        _uniforms = new SceneUniforms(iblEffect);
        _environment = iblEffect.Techniques["Environment"];
        _prefilter = iblEffect.Techniques["Prefilter"];
        var p = iblEffect.Parameters;
        _ground = p["EnvGround"];
        _probeHeight = p["EnvProbeHeight"];
        _roughness = p["EnvRoughness"];
        _sourceSize = p["EnvSourceSize"];
        _source = p["EnvSource"];
        _groundPosition = p["EnvGroundLightPosition"];
        _groundColor = p["EnvGroundLightColor"];
        _groundAxis = p["EnvGroundLightAxis"];
        _groundLobe = p["EnvGroundLightLobe"];
        _groundCount = p["EnvGroundLightCount"];
        _sourceMap = new RenderTarget2D(device, SourceSize, SourceSize, true, SurfaceFormat.HalfVector4, DepthFormat.None);
        _atlas = new RenderTarget2D(device, AtlasWidth, AtlasHeight, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _localSource = new RenderTarget2D(device, SourceSize, SourceSize, true, SurfaceFormat.HalfVector4, DepthFormat.None);
        _localAtlas = new RenderTarget2D(device, AtlasWidth, AtlasHeight, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);

        // Split-sum table, once (≈1 M GGX samples on the CPU).
        int n = EnvironmentBrdf.Size;
        var a = new float[n * n];
        var b = new float[n * n];
        EnvironmentBrdf.Build(a, b);
        var texels = new HalfVector2[n * n];
        for (int i = 0; i < texels.Length; i++)
            texels[i] = new HalfVector2(a[i], b[i]);
        _dfg = new Texture2D(device, n, n, false, SurfaceFormat.HalfVector2);
        _dfg.SetData(texels);
    }

    /// <summary>
    /// Updates the environment if needed and writes the IBL part of <paramref name="state"/>. <paramref name="lights"/>
    /// are this frame's local lights (the pools of the brightest are drawn on the environment's ground at night).
    /// </summary>
    public void Prepare(RenderContext ctx, LightingFocus? focus, LightingState state, ReadOnlySpan<WingSim.Engine.Graphics.Lights.LocalLight> lights = default)
    {
        float height = focus is { } f ? MathF.Max(f.Center.Y - f.GroundHeight, 0.5f) : MathF.Max(ctx.CameraAltitude, 2f);
        _probe = focus is { } fc ? fc.Center : Vector3.Zero;
        SelectGroundLights(ctx, lights, height);
        var ground = ctx.GroundAmbient / MathF.Max(ctx.PreExposure, 1e-30f);
        bool dirty = ctx.SkyTableVersion != _tableVersion
                     || Vector3.Dot(ctx.SunDirection, _builtSun) < Math.Cos(_settings.IblSunThreshold)
                     || !(MathF.Abs(height - _builtHeight) <= MathF.Max(1f, 0.1f * _builtHeight))
                     || Vector3.Distance(ground, _builtGround) > 0.02f * _builtGround.Length() + 1e-9f;
        // A new cloud column map (CloudColumn.RebuildInterval frames apart, or new layers): the environment is rebuilt
        // with it, specular on the GPU and diffuse on the CPU from the same column transport.
        var column = state.CloudShadows?.Column;
        int cloudVersion = column?.Layers is { Volumetric.Length: > 0 } ? column.Version : -1;
        bool cloudsChanged = cloudVersion != _builtCloudVersion;
        // A new weather medium (fog, rain, shafts): the specular environment sees the sky through it.
        int mediumVersion = state.Medium?.MediumVersion ?? -1;
        dirty |= mediumVersion != _builtMediumVersion;
        if ((dirty || cloudsChanged) && _settings.ImageBasedLighting && ctx.SkyLut is not null && !ctx.SkyTableRayleighData.IsEmpty)
        {
            if (cloudsChanged)
                _builtCloudVersion = cloudVersion;
            Rebuild(ctx, height, ctx.SkyTableVersion != _tableVersion, dirty, cloudsChanged, state.CloudShadows, state.Medium);
            _builtMediumVersion = mediumVersion;
            MarkLayerBuilt(ctx);
            _tableVersion = ctx.SkyTableVersion;
            _builtSun = ctx.SunDirection;
            _builtHeight = height;
            _builtGround = ground;
        }
        else if (_settings.ImageBasedLighting && _specularExposure > 0 && LayerNeedsRebuild(ctx))
        {
            // The local light layer moved with the aircraft: its atlas alone.
            _uniforms.Apply(ctx);
            float specularExposure = MathF.Max(ctx.PreExposure, 1e-30f);
            ApplyColumn(column);
            if (_layerActive)
            {
                RenderSpecular(ctx, _builtHeight, local: true);
                _localExposure = specularExposure;
            }
            MarkLayerBuilt(ctx);
        }
        _framesSinceLayer++;

        float scale = _settings.ImageBasedLighting ? ctx.PreExposure / _buildExposure : 0f;
        for (int i = 0; i < ShL2.CoefficientCount; i++)
        {
            state.ShSky[i] = ToVector(_shSky[i]) * scale;
            state.ShGround[i] = ToVector(_shGround[i]) * scale;
        }
        float specularScale = _settings.ImageBasedLighting ? ctx.PreExposure / _specularExposure : 0f;
        state.IblParams = new Vector4(specularScale, 1f, 0f, 0f);
        state.IblSpecular = _atlas;
        float localScale = _settings.ImageBasedLighting ? ctx.PreExposure / (_layerBuilt ? _localExposure : _specularExposure) : 0f;
        state.IblParamsLocal = new Vector4(localScale, 1f, 0f, 0f);
        state.IblSpecularLocal = _layerBuilt ? _localAtlas : _atlas;
        state.DfgLut = _dfg;
    }

    private void Rebuild(RenderContext ctx, float height, bool newTables, bool diffuse, bool cloudsChanged, IVolumetricRenderer? clouds,
                         IVolumetricRenderer? medium)
    {
        // The SH stay valid for their own exposure: rebuilding only the specular part keeps their scale.
        var column = clouds?.Column;
        if (diffuse || cloudsChanged)
            RebuildDiffuse(ctx, height, newTables, column);
        float specularExposure = MathF.Max(ctx.PreExposure, 1e-30f);

        // ---- Specular: octahedral environment (sky, ground, the cloud layers in front of them), then GGX prefiltering.
        _uniforms.Apply(ctx);
        ApplyColumn(column);
        // The cloud shadow at the camera lights the haze in front of the layers (CloudColumnEnvironment), as in the frame.
        if (clouds is not null)
            clouds.ApplyShadowParameters(_effect);
        else
            _effect.Parameters["CloudShadowParams"]?.SetValue(Vector4.Zero);
        // The weather medium in front of the sky and the ground (Ibl.fx ThroughMedium), the frame's own field.
        if (medium is not null)
        {
            medium.ApplyMediumParameters(_effect);
        }
        else
        {
            _effect.Parameters["FogParams"]?.SetValue(new Vector4(0, -1e6f, 1, 0));
            _effect.Parameters["PrecipParams"]?.SetValue(new Vector4(0, -1e6f, 0, 0));
            _effect.Parameters["ShaftLayer"]?.SetValue(Vector4.Zero);
        }
        RenderSpecular(ctx, height, local: false);
        _specularExposure = specularExposure;
        if (_layerActive)
        {
            RenderSpecular(ctx, height, local: true);
            _localExposure = specularExposure;
        }
    }

    // The clouds' column map on the environment effect, or none (the clear environment).
    private void ApplyColumn(Clouds.CloudColumn? column)
    {
        if (column?.Layers is { Volumetric.Length: > 0 })
            column.ApplyParameters(_effect);
        else
            _effect.Parameters["ColumnOrigin"]?.SetValue(Vector4.Zero);
    }

    private void RebuildDiffuse(RenderContext ctx, float height, bool newTables, Clouds.CloudColumn? column)
    {
        _buildExposure = MathF.Max(ctx.PreExposure, 1e-30f);

        // ---- Diffuse: SH of sky (+ haze, + clouds) and ground on the CPU.
        if (newTables)
            _field.SetTables(ctx.SkyTableRayleighData.Span, ctx.SkyTableMieData.Span, SkyLighting.LutWidth, SkyLighting.LutHeight);
        _field.RayleighScale = ctx.SkyRayleighScale;
        _field.MieScale = ctx.SkyMieScale;
        _field.HorizonZenith = ctx.SkyHorizonZenith;
        _field.Sun = new Vec3d(ctx.SunDirection.X, ctx.SunDirection.Y, ctx.SunDirection.Z);
        _field.NightSky = ToRgb(ctx.NightSkyRadiance);
        _field.Ground = ToRgb(ctx.GroundAmbient);
        _field.HeightAboveGround = height;
        _field.CameraAltitude = ctx.CameraAltitude;
        _field.FogDensity = ctx.FogDensity;
        _field.FogHeight = ctx.FogHeight;
        IRadianceField source = _field;
        if (column?.Layers is { Volumetric.Length: > 0 } layers)
        {
            var cam = column.CameraWeather;
            var (_, _, count) = column.Solve(ctx, cam.X, -cam.Z, _fluxes);
            _cloudField.Clear = _field;
            _cloudField.SetColumn(layers, _fluxes.AsSpan(0, count));
            _cloudField.Altitude = ctx.CameraAltitude;
            _cloudField.East = cam.X;
            _cloudField.North = -cam.Z;
            _cloudField.Time = column.Time;
            var clearField = 0.5f * (ctx.ClearSkyAmbient + ctx.ClearGroundAmbient);
            var field = 0.5f * (ctx.SkyAmbient + ctx.GroundAmbient);
            _cloudField.HazeClearAmbient = new Rgb(clearField.X, clearField.Y, clearField.Z);
            _cloudField.HazeAmbient = new Rgb(field.X, field.Y, field.Z);
            source = _cloudField;
        }
        SetPart(source, SkyRadianceField.Part.SkyAndHaze);
        _shSky.Project(source, ShBands);
        _shSky.ConvolveWithClampedCosine();
        SetPart(source, SkyRadianceField.Part.Ground);
        _shGround.Project(source, ShBands);
        _shGround.ConvolveWithClampedCosine();
    }

    private void SetPart(IRadianceField source, SkyRadianceField.Part part)
    {
        _field.Select = part;
        _cloudField.Select = part;
    }

    /// <summary>
    /// The <see cref="GroundLights"/> local lights whose pools the probe sees best (flux over distance² + 40², those that
    /// light the ground: masts and spot lamps), in Ibl.fx's form relative to the probe; none by day.
    /// </summary>
    private void SelectGroundLights(RenderContext ctx, ReadOnlySpan<WingSim.Engine.Graphics.Lights.LocalLight> lights, float height)
    {
        _groundLightCount = 0;
        _layerCentroid = Vector3.Zero;
        _layerFlux = 0;
        float ambient = ctx.DirectHorizontalIlluminance + ctx.DiffuseHorizontalIlluminance;
        bool night = ambient < NightIlluminance && _settings.EnvironmentLightLayer;
        _layerActive = night && Lights?.HasEnvironmentLights(ctx) == true;
        if (!night || height > PoolHeight)
            return;
        Span<int> chosen = stackalloc int[GroundLights];
        Span<float> scores = stackalloc float[GroundLights];
        var probe = new System.Numerics.Vector3(_probe.X, _probe.Y, _probe.Z);
        int n = 0;
        for (int i = 0; i < lights.Length; i++)
        {
            ref readonly var l = ref lights[i];
            if (!l.CastsShadows || l.GroundBounce || !(l.Flux > 0))
                continue;
            float score = l.Flux / ((l.Position - probe).LengthSquared() + 1600f);
            if (n == GroundLights && score <= scores[n - 1])
                continue;
            int j = n < GroundLights ? n++ : n - 1;
            while (j > 0 && scores[j - 1] < score)
            {
                scores[j] = scores[j - 1];
                chosen[j] = chosen[j - 1];
                j--;
            }
            scores[j] = score;
            chosen[j] = i;
        }
        float exposure = ctx.PreExposure * GroundAlbedo / MathF.PI;
        for (int k = 0; k < n; k++)
        {
            ref readonly var l = ref lights[chosen[k]];
            var rel = l.Position - probe;
            _groundPositions[k] = new Vector4(rel.X, rel.Y, rel.Z, l.SourceRadius * l.SourceRadius);
            _groundColors[k] = new Vector4(l.Color.X * exposure, l.Color.Y * exposure, l.Color.Z * exposure, l.CosCutoff);
            _groundAxes[k] = new Vector4(l.Axis.X, l.Axis.Y, l.Axis.Z, l.CoreSharpness);
            _groundLobes[k] = new Vector4(l.CoreWeight, l.SpillSharpness, l.SpillWeight, l.CutoffFade);
            _layerCentroid += new Vector3(rel.X, rel.Y, rel.Z) * l.Flux;
            _layerFlux += l.Flux;
        }
        if (_layerFlux > 0)
            _layerCentroid /= _layerFlux;
        _groundLightCount = n;
        _layerActive |= n > 0;
    }

    /// <summary>Whether the local light layer must be redrawn: it appeared, vanished, moved or changed, and is due.</summary>
    private bool LayerNeedsRebuild(RenderContext ctx)
    {
        if (!_layerActive && !_layerBuilt)
            return false;
        if (_framesSinceLayer < LayerInterval)
            return false;
        if (_layerActive != _layerBuilt)
            return true;
        var probe = ctx.CameraPosition + new Vec3d(_probe.X, _probe.Y, _probe.Z);
        return (probe - _layerProbe).Length > LayerMove
               || Vector3.Distance(_layerCentroid, _builtCentroid) > LayerMove
               || MathF.Abs(_layerFlux - _builtFlux) > 0.05f * MathF.Max(_builtFlux, 1f);
    }

    private void MarkLayerBuilt(RenderContext ctx)
    {
        _layerBuilt = _layerActive;
        _layerProbe = ctx.CameraPosition + new Vec3d(_probe.X, _probe.Y, _probe.Z);
        _builtCentroid = _layerCentroid;
        _builtFlux = _layerFlux;
        _framesSinceLayer = 0;
    }

    /// <summary>The airport's lights splatted into the bound octahedral map (additive), when there are any.</summary>
    private void DrawLightLayer(RenderContext ctx)
    {
        if (!_layerActive || Lights is null || !Lights.HasEnvironmentLights(ctx))
            return;
        Lights.DrawEnvironmentLights(ctx, _probe, SourceSize);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
    }

    /// <summary>Renders the octahedral environment and prefilters it: the sky-only atlas, or (<paramref name="local"/>) the aircraft's with the local light layer.</summary>
    private void RenderSpecular(RenderContext ctx, float height, bool local)
    {
        var source = local ? _localSource : _sourceMap;
        var atlas = local ? _localAtlas : _atlas;
        int ground = local ? _groundLightCount : 0;
        _groundPosition?.SetValue(_groundPositions);
        _groundColor?.SetValue(_groundColors);
        _groundAxis?.SetValue(_groundAxes);
        _groundLobe?.SetValue(_groundLobes);
        _groundCount?.SetValue((float)ground);
        _ground?.SetValue(ctx.GroundAmbient);
        _probeHeight?.SetValue(height);
        _sourceSize?.SetValue((float)SourceSize);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        _device.SetRenderTarget(source);
        _effect.CurrentTechnique = _environment;
        _triangle.Draw(_effect);
        if (local)
            DrawLightLayer(ctx);

        _device.SetRenderTarget(atlas);   // resolving the source generates its mip chain
        _effect.CurrentTechnique = _environment;
        _device.Viewport = new Viewport(0, 0, SourceSize, SourceSize);
        _triangle.Draw(_effect);
        if (local)
            DrawLightLayer(ctx);
        _source?.SetValue(source);
        _effect.CurrentTechnique = _prefilter;
        for (int level = 1; level < Levels; level++)
        {
            int size = SourceSize >> level;
            _device.Viewport = new Viewport(AtlasWidth - 2 * size, 0, size, size);
            _roughness?.SetValue(level / (float)(Levels - 1));
            _triangle.Draw(_effect);
        }
        _device.SetRenderTarget(null);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    private static Vector3 ToVector(Rgb c) => new((float)c.R, (float)c.G, (float)c.B);

    private static Rgb ToRgb(Vector3 v) => new(v.X, v.Y, v.Z);

    public void Dispose()
    {
        _sourceMap.Dispose();
        _atlas.Dispose();
        _localSource.Dispose();
        _localAtlas.Dispose();
        _dfg.Dispose();
    }
}
