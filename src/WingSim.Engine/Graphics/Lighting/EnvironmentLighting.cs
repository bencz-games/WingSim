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
/// shadows; no read-back, nothing near the SM3 loop limits;</item>
/// <item>specular: the environment rendered into an octahedral map and GGX-prefiltered into a
/// 5-level atlas (MonoGame cannot render into mip levels), with the split-sum DFG table (Karis 2013)
/// built once on the CPU.</item>
/// </list>
/// The sun disc is not in the environment: it is the shadowed direct light. Rebuilt only when the sky
/// tables change, the sun moves by <see cref="LightingSettings.IblSunThreshold"/> or the probe height or
/// ground radiance change noticeably; in between only the pre-exposure ratio is updated.
/// </summary>
public sealed class EnvironmentLighting : IDisposable
{
    private const int SourceSize = 128, AtlasWidth = 256, AtlasHeight = 128, Levels = 5;
    private const int ShBands = 32;   // equal-area grid 32 × 64 = 2048 samples per projection

    private readonly GraphicsDevice _device;
    private readonly LightingSettings _settings;
    private readonly FullScreenTriangle _triangle;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectTechnique _environment, _prefilter;
    private readonly EffectParameter? _ground, _probeHeight, _roughness, _sourceSize, _source;
    private readonly RenderTarget2D _sourceMap, _atlas;
    private readonly Texture2D _dfg;
    private readonly SkyRadianceField _field = new();
    private readonly ShL2 _shSky = new(), _shGround = new();
    private float _buildExposure = 1;     // pre-exposure of the diffuse SH
    private float _specularExposure = 1;  // pre-exposure of the specular atlas
    private int _tableVersion = -1;
    private Vector3 _builtSun;
    private float _builtHeight = float.NaN;
    private Vector3 _builtGround;
    private Vector4 _builtOvercast;
    private int _builtCloudVersion = -1;
    private readonly CloudEnvironmentField _cloudField = new();
    private readonly ShL2 _shCloudSky = new(), _shCloudGround = new();
    private readonly EffectParameter? _clouds, _cloudParams;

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
        _clouds = p["EnvClouds"];
        _cloudParams = p["EnvCloudParams"];
        _sourceMap = new RenderTarget2D(device, SourceSize, SourceSize, true, SurfaceFormat.HalfVector4, DepthFormat.None);
        _atlas = new RenderTarget2D(device, AtlasWidth, AtlasHeight, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);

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

    /// <summary>Updates the environment if needed and writes the IBL part of <paramref name="state"/>.</summary>
    public void Prepare(RenderContext ctx, LightingFocus? focus, LightingState state)
    {
        float height = focus is { } f ? MathF.Max(f.Center.Y - f.GroundHeight, 0.5f) : MathF.Max(ctx.CameraAltitude, 2f);
        var ground = (ctx.GroundAmbient + ctx.LocalGroundRadiance) / MathF.Max(ctx.PreExposure, 1e-30f);
        bool dirty = ctx.SkyTableVersion != _tableVersion
                     || Vector3.Dot(ctx.SunDirection, _builtSun) < Math.Cos(_settings.IblSunThreshold)
                     || !(MathF.Abs(height - _builtHeight) <= MathF.Max(1f, 0.1f * _builtHeight))
                     || Vector3.Distance(ground, _builtGround) > 0.02f * _builtGround.Length() + 1e-9f
                     || MathF.Abs(ctx.Overcast.W - _builtOvercast.W) > 0.02f;
        // A new cloud map (every 30 frames): the specular environment is rebuilt with it, the diffuse cloud SH
        // re-projected from the layers (cheap, CPU, no read-back).
        int cloudVersion = state.CloudShadows?.EnvironmentClouds is null ? -1 : state.CloudShadows.EnvironmentVersion;
        bool cloudsChanged = cloudVersion != _builtCloudVersion;
        if ((dirty || cloudsChanged) && _settings.ImageBasedLighting && ctx.SkyLutRayleigh is not null && !ctx.SkyTableRayleighData.IsEmpty)
        {
            if (cloudsChanged)
                _builtCloudVersion = cloudVersion;
            Rebuild(ctx, height, ctx.SkyTableVersion != _tableVersion, dirty, cloudsChanged, state.CloudShadows);
            _tableVersion = ctx.SkyTableVersion;
            _builtSun = ctx.SunDirection;
            _builtHeight = height;
            _builtGround = ground;
            _builtOvercast = ctx.Overcast;
        }

        float scale = _settings.ImageBasedLighting ? ctx.PreExposure / _buildExposure : 0f;
        for (int i = 0; i < ShL2.CoefficientCount; i++)
        {
            state.ShSky[i] = (ToVector(_shSky[i]) + ToVector(_shCloudSky[i])) * scale;
            state.ShGround[i] = (ToVector(_shGround[i]) + ToVector(_shCloudGround[i])) * scale;
        }
        float specularScale = _settings.ImageBasedLighting ? ctx.PreExposure / _specularExposure : 0f;
        state.IblParams = new Vector4(specularScale, 1f, 0f, 0f);
        state.IblSpecular = _atlas;
        state.DfgLut = _dfg;
    }

    private void Rebuild(RenderContext ctx, float height, bool newTables, bool diffuse, bool cloudsChanged, IVolumetricRenderer? clouds)
    {
        // The SH stay valid for their own exposure: rebuilding only the specular part keeps their scale.
        if (diffuse)
            RebuildDiffuse(ctx, height, newTables);
        if (diffuse || cloudsChanged)
            ProjectClouds(ctx, clouds);
        float specularExposure = MathF.Max(ctx.PreExposure, 1e-30f);

        // ---- Specular: octahedral environment (sky, ground, clouds), then GGX prefiltering per level.
        _uniforms.Apply(ctx);
        var cloudMap = clouds?.EnvironmentClouds;
        _clouds?.SetValue(cloudMap);
        _cloudParams?.SetValue(new Vector2(cloudMap is null ? 0f : 1f, cloudMap is null ? 1f : specularExposure / MathF.Max(clouds!.EnvironmentPreExposure, 1e-30f)));
        RenderSpecular(ctx, height);
        _specularExposure = specularExposure;
    }

    /// <summary>The clouds' change of the diffuse SH, in the units (pre-exposure) of the clear-sky SH.</summary>
    private void ProjectClouds(RenderContext ctx, IVolumetricRenderer? clouds)
    {
        _cloudField.ClearLayers();
        if (clouds?.Layers is { } layers)
        {
            foreach (var layer in layers.Volumetric)
                _cloudField.AddLayer(layer.BaseMsl, layer.TopMsl, layer.Coverage);
        }
        if (!_cloudField.HasLayers)
        {
            _shCloudSky.Clear();
            _shCloudGround.Clear();
            return;
        }
        // Light on the layers, in the clear SH's units (pre-exposed with _buildExposure).
        double toBuild = _buildExposure / Math.Max(ctx.PreExposure, 1e-30f);
        _cloudField.Clear = _field;
        _cloudField.Altitude = ctx.CameraAltitude;
        _cloudField.SunOnHorizontal = ToRgb(ctx.SunColor) * (Math.Max(ctx.SunDirection.Y, 0f) * toBuild);
        _cloudField.SkyMeanRadiance = ToRgb(ctx.SkyAmbient) * toBuild;
        _cloudField.Select = SkyRadianceField.Part.SkyAndHaze;
        _shCloudSky.Project(_cloudField, ShBands);
        _shCloudSky.ConvolveWithClampedCosine();
        _cloudField.Select = SkyRadianceField.Part.Ground;
        _shCloudGround.Project(_cloudField, ShBands);
        _shCloudGround.ConvolveWithClampedCosine();
    }

    private void RebuildDiffuse(RenderContext ctx, float height, bool newTables)
    {
        _buildExposure = MathF.Max(ctx.PreExposure, 1e-30f);

        // ---- Diffuse: SH of sky (+ haze) and ground on the CPU.
        if (newTables)
            _field.SetTables(ctx.SkyTableRayleighData.Span, ctx.SkyTableMieData.Span, SkyLighting.LutWidth, SkyLighting.LutHeight);
        _field.RayleighScale = ctx.SkyRayleighScale;
        _field.MieScale = ctx.SkyMieScale;
        _field.HorizonZenith = ctx.SkyHorizonZenith;
        _field.Sun = new Vec3d(ctx.SunDirection.X, ctx.SunDirection.Y, ctx.SunDirection.Z);
        _field.NightSky = ToRgb(ctx.NightSkyRadiance);
        _field.Ground = ToRgb(ctx.GroundAmbient + ctx.LocalGroundRadiance);
        _field.HeightAboveGround = height;
        _field.CameraAltitude = ctx.CameraAltitude;
        _field.FogDensity = ctx.FogDensity;
        _field.FogHeight = ctx.FogHeight;
        _field.Overcast = ctx.Overcast.W;
        _field.OvercastZenith = new Rgb(ctx.Overcast.X, ctx.Overcast.Y, ctx.Overcast.Z);
        _field.Select = SkyRadianceField.Part.SkyAndHaze;
        _shSky.Project(_field, ShBands);
        _shSky.ConvolveWithClampedCosine();
        _field.Select = SkyRadianceField.Part.Ground;
        _shGround.Project(_field, ShBands);
        _shGround.ConvolveWithClampedCosine();
    }

    private void RenderSpecular(RenderContext ctx, float height)
    {
        _ground?.SetValue(ctx.GroundAmbient + ctx.LocalGroundRadiance);
        _probeHeight?.SetValue(height);
        _sourceSize?.SetValue((float)SourceSize);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;

        _device.SetRenderTarget(_sourceMap);
        _effect.CurrentTechnique = _environment;
        _triangle.Draw(_effect);

        _device.SetRenderTarget(_atlas);   // resolving the source generates its mip chain
        _effect.CurrentTechnique = _environment;
        _device.Viewport = new Viewport(0, 0, SourceSize, SourceSize);
        _triangle.Draw(_effect);
        _source?.SetValue(_sourceMap);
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
        _dfg.Dispose();
    }
}
