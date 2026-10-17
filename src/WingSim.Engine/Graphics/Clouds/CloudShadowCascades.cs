using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics.Clouds;

/// <summary>Sizes of <see cref="CloudShadowCascades"/> (the presets give the higher ones more resolution and reach).</summary>
public sealed class CloudShadowSettings
{
    /// <summary>Texels per side of each layer's near map.</summary>
    public int NearSize { get; set; } = 512;

    /// <summary>Width of the near cascade across the sun, m (≈ 117 m texels at 512).</summary>
    public float NearWidth { get; set; } = 60_000;

    /// <summary>Texels per side of each layer's far map.</summary>
    public int FarSize { get; set; } = 256;

    /// <summary>
    /// Width of the far cascade across the sun, m (≈ 3.1 km texels at 256): ±400 km reaches past the horizon seen from
    /// 12 km (391 km), so every surface the camera can see is inside it (beyond, the maps are clamped at their edge).
    /// </summary>
    public float FarWidth { get; set; } = 800_000;

    /// <summary>Density samples per layer along a near texel's line.</summary>
    public int NearSteps { get; set; } = 24;

    /// <summary>Density samples per layer along a far texel's line.</summary>
    public int FarSteps { get; set; } = 16;

    /// <summary>
    /// The atlas is rebuilt in this many bands of rows, one per frame, into a back buffer that replaces the sampled one
    /// when complete (the clouds and the sun move slowly): 128 bands renew it every 2.1 s at 60 fps, 150 m of flight at
    /// 70 m/s and 490 m at cruise against 117 m near texels and the ±30 km the near cascade covers, the clouds drifting
    /// 40 m in a 20 m/s wind, for ~0.03 ms a frame on the GTX 1050 Ti (64 bands: 0.05–0.08 ms; 32 bands: 0.11–0.18 ms).
    /// </summary>
    public int Bands { get; set; } = 128;
}

/// <summary>
/// The clouds' transmittance of the sun's beam (research 14 N1 §3.1): two cascades of Beer shadow maps along the sun
/// centred on the camera, one map per cloud layer, each texel's line entering the layer stack where it crosses the top
/// of the highest layer, at any sun elevation (Hillaire 2020: front distance, mean extinction, optical depth; the Beer
/// form keeps a grazing sun's long paths, where an exponential shadow map would darken every distant receiver). The near
/// cascade gives the shadows of individual clouds; the far one the light of everything up to the horizon, under an
/// overcast too (research 16 §2: the map it replaces started inside the deck below 5.7° of sun and faded out at
/// ±25 km). Every lit effect reads it through <c>Atmosphere/CloudShadow.hlsli</c> (<see cref="Apply"/>); the clouds'
/// own light and the medium's god rays too. Rebuilt band by band into a back buffer; the per-frame path allocates nothing.
/// </summary>
public sealed class CloudShadowCascades : IDisposable
{
    private const int Layers = WingSim.Environment.Weather.CloudLayers.MaxVolumetricLayers;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly CloudShadowSettings _settings;
    private readonly RenderTarget2D[] _atlas = new RenderTarget2D[2];
    private int _front, _band;
    private bool _frontValid;
    private Frame _built, _building;

    private struct Frame
    {
        public Vec3d Near, Far;   // world (render-space) centres of the cascades
        public Vector3 Right, Up, Sun;
        public int Layers;
    }

    /// <param name="device">Graphics device.</param>
    /// <param name="cloudsEffect">The <c>Clouds</c> effect (technique <c>ShadowCascade</c>).</param>
    /// <param name="settings">Sizes (defaults when null).</param>
    public CloudShadowCascades(GraphicsDevice device, Effect cloudsEffect, CloudShadowSettings? settings = null)
    {
        _device = device;
        _effect = cloudsEffect;
        _settings = settings ?? new CloudShadowSettings();
        int width = Layers * _settings.NearSize, height = _settings.NearSize + _settings.FarSize;
        for (int i = 0; i < 2; i++)
            _atlas[i] = new RenderTarget2D(device, width, height, false, SurfaceFormat.Vector4, DepthFormat.None, 0,
                RenderTargetUsage.PreserveContents);
    }

    /// <summary>Whether the sampled atlas holds this weather's clouds for a sun that lights them.</summary>
    public bool Valid { get; private set; }

    /// <summary>
    /// Builds the next band of the back atlas (the whole atlas at once when nothing valid is sampled yet), for the
    /// camera at <paramref name="camera"/> (render space) and <paramref name="layerCount"/> volumetric layers. The cloud
    /// effect's layer, frame and noise parameters must be set for this frame. Changes the render target and viewport.
    /// </summary>
    public void Update(RenderContext ctx, Vec3d camera, int layerCount)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var sun = ctx.SunDirection;
        // The sun lights cloud tops until it is a few degrees below the camera's horizon (tops seen at sunset).
        if (layerCount == 0 || sun.Y < -0.1f)
        {
            Valid = _frontValid = false;
            _band = 0;
            return;
        }
        int bands = _frontValid ? Math.Max(1, _settings.Bands) : 1;
        if (_band == 0)
        {
            var right = MathF.Abs(sun.Y) > 0.999f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(Vector3.Up, sun));
            var up = Vector3.Cross(sun, right);
            _building = new Frame
            {
                Right = right,
                Up = up,
                Sun = sun,
                Near = Snapped(camera, right, up, _settings.NearWidth / _settings.NearSize),
                Far = Snapped(camera, right, up, _settings.FarWidth / _settings.FarSize),
                Layers = layerCount,
            };
        }

        var p = _effect.Parameters;
        var near = _building.Near - camera;
        var far = _building.Far - camera;
        p["ShadowRight"]?.SetValue(_building.Right);
        p["ShadowUp"]?.SetValue(_building.Up);
        p["ShadowSun"]?.SetValue(_building.Sun);
        p["ShadowNear"]?.SetValue(new Vector4((float)near.X, (float)near.Y, (float)near.Z, _settings.NearWidth));
        p["ShadowFar"]?.SetValue(new Vector4((float)far.X, (float)far.Y, (float)far.Z, _settings.FarWidth));
        p["ShadowParams"]?.SetValue(new Vector4(_settings.NearSize, _settings.FarSize, _settings.NearSteps, _settings.FarSteps));

        var target = _atlas[_front ^ 1];
        int rows = target.Height;
        int y0 = _band * rows / bands, y1 = (_band + 1) * rows / bands;
        _device.SetRenderTarget(target);
        _device.Viewport = new Viewport(0, y0, target.Width, y1 - y0);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _effect.CurrentTechnique = _effect.Techniques["ShadowCascade"];
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserPrimitives(PrimitiveType.TriangleList, FullScreen, 0, 1);
        }
        if (++_band >= bands)
        {
            _band = 0;
            _front ^= 1;
            _built = _building;
            _frontValid = true;
        }
        Valid = _frontValid;
    }

    /// <summary>Forgets the sampled atlas (new weather): the next <see cref="Update"/> builds a whole one at once.</summary>
    public void Invalidate()
    {
        Valid = _frontValid = false;
        _band = 0;
    }

    /// <summary>
    /// Sets the <c>CLOUD_SHADOW_CONSTANTS</c> and <c>CLOUD_SHADOW_RESOURCES</c> of <c>Atmosphere/CloudShadowDecl.hlsli</c> on
    /// an effect, relative to the camera at <paramref name="camera"/> (render space).
    /// </summary>
    public void Apply(Effect effect, Vec3d camera)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var p = effect.Parameters;
        var near = _built.Near - camera;
        var far = _built.Far - camera;
        p["CloudShadowTexture"]?.SetValue(_atlas[_front]);
        p["CloudShadowRight"]?.SetValue(_built.Right);
        p["CloudShadowUp"]?.SetValue(_built.Up);
        p["CloudShadowSun"]?.SetValue(_built.Sun);
        p["CloudShadowNear"]?.SetValue(new Vector4((float)near.X, (float)near.Y, (float)near.Z, 1f / _settings.NearWidth));
        p["CloudShadowFar"]?.SetValue(new Vector4((float)far.X, (float)far.Y, (float)far.Z, 1f / _settings.FarWidth));
        p["CloudShadowParams"]?.SetValue(new Vector4(_settings.NearSize, _settings.FarSize, Valid ? 1f : 0f, _built.Layers));
    }

    // The camera's position moved onto whole texels of a cascade in the sun's basis, so the map does not shimmer.
    private static Vec3d Snapped(Vec3d camera, Vector3 right, Vector3 up, double texel)
    {
        double cr = camera.X * right.X + camera.Y * right.Y + camera.Z * right.Z;
        double cu = camera.X * up.X + camera.Y * up.Y + camera.Z * up.Z;
        double dr = cr - Math.Floor(cr / texel) * texel, du = cu - Math.Floor(cu / texel) * texel;
        return camera - new Vec3d(right.X * dr + up.X * du, right.Y * dr + up.Y * du, right.Z * dr + up.Z * du);
    }

    private static readonly VertexPositionTexture[] FullScreen =
    [
        new(new Vector3(-1, 1, 0), new Vector2(0, 0)),
        new(new Vector3(3, 1, 0), new Vector2(2, 0)),
        new(new Vector3(-1, -3, 0), new Vector2(0, 2)),
    ];

    /// <inheritdoc />
    public void Dispose()
    {
        _atlas[0].Dispose();
        _atlas[1].Dispose();
    }
}
