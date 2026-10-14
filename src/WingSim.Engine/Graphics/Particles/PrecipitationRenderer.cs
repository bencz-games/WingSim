using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Lights;
using WingSim.Environment.Weather;

namespace WingSim.Engine.Graphics.Particles;

/// <summary>
/// Rain and snow around the camera and rain on the windscreen (<c>Precipitation.fx</c>), as a post-resolve
/// overlay. The particle box is anchored in the world and drifts with the fall speed and the wind, so the
/// streaks show the true relative motion: vertical lines at rest, slanted sheets on the approach, snow
/// streaming at the windscreen on the take-off roll. The density follows the rate (Marshall–Palmer gives
/// ~10³ drops/m³ in moderate rain, far more than can be drawn: the visible share is a fixed budget scaled by
/// the rate). Below the cloud base only; nothing is drawn above it or in virga that does not reach the camera.
/// The per-frame path allocates nothing.
/// </summary>
public sealed class PrecipitationRenderer : ISceneOverlay, IDisposable
{
    private const int ParticleCount = 12_000;

    private static readonly BlendState Premultiplied = new()
    {
        Name = "PrecipitationBlend",
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly VertexBuffer _vertices;
    private readonly IndexBuffer _indices;
    private readonly Post.FullScreenTriangle _triangle;
    private readonly EffectParameter?[][] _lightParams = new EffectParameter?[2][];
    // SM 6.0 library (Vulkan): the two beams as arrays (DesktopGL: numbered Light0…/Light1… parameters).
    private readonly Vector4[] _beamPosition = new Vector4[2], _beamAxis = new Vector4[2], _beamColor = new Vector4[2], _beamLobe = new Vector4[2];
    private readonly int[] _selected = new int[8];
    private RenderTarget2D? _copy;

    public PrecipitationRenderer(GraphicsDevice device, Effect effect)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(effect);
        _device = device;
        _effect = effect;
        _uniforms = new SceneUniforms(effect);
        _triangle = new Post.FullScreenTriangle(device);

        var rng = new Random(20261010);
        var verts = new ParticleVertex[ParticleCount * 4];
        for (int i = 0; i < ParticleCount; i++)
        {
            var seed = new Vector4((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
            verts[i * 4] = new ParticleVertex(seed, new Vector2(-1, 0));
            verts[i * 4 + 1] = new ParticleVertex(seed, new Vector2(1, 0));
            verts[i * 4 + 2] = new ParticleVertex(seed, new Vector2(1, 1));
            verts[i * 4 + 3] = new ParticleVertex(seed, new Vector2(-1, 1));
        }
        _vertices = new VertexBuffer(device, ParticleVertex.Declaration, verts.Length, BufferUsage.WriteOnly);
        _vertices.SetData(verts);
        var idx = new int[ParticleCount * 6];
        for (int i = 0; i < ParticleCount; i++)
        {
            int v = i * 4, k = i * 6;
            idx[k] = v; idx[k + 1] = v + 1; idx[k + 2] = v + 2;
            idx[k + 3] = v; idx[k + 4] = v + 2; idx[k + 5] = v + 3;
        }
        _indices = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, idx.Length, BufferUsage.WriteOnly);
        _indices.SetData(idx);
        var p = effect.Parameters;
        for (int i = 0; i < 2; i++)
        {
            string n = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _lightParams[i] = [p["Light" + n + "Pos"], p["Light" + n + "Axis"], p["Light" + n + "Color"], p["Light" + n + "Lobe"]];
        }
    }

    /// <summary>Precipitation of the weather snapshot (null: none).</summary>
    public PrecipitationState? Precipitation { get; set; }

    /// <summary>Fog extinction at the camera, 1/m (particles fade into the fog).</summary>
    public float FogExtinction { get; set; }

    /// <summary>Wind at the camera, render axes (x east, y up, z south), m/s.</summary>
    public Vector3 Wind { get; set; }

    /// <summary>Simulation time, s (fall and drift of the particle box).</summary>
    public double Time { get; set; }

    /// <summary>The view is the cockpit: draw rain on the windscreen.</summary>
    public bool Cockpit { get; set; }

    /// <summary>Airspeed, m/s (drops bead at rest and stream at speed on the windscreen).</summary>
    public float Airspeed { get; set; }

    /// <summary>The frame's lights (landing lights make the drops glitter).</summary>
    public FrameLights? Lights { get; set; }

    /// <summary>Visibility of the sun at the camera (cloud shadow), 0–1.</summary>
    public float SunVisibility { get; set; } = 1f;

    /// <inheritdoc />
    public void Draw(RenderContext ctx, RenderTarget2D target, Texture2D linearDepth, float dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(target);
        if (Precipitation is not { } pr || pr.RateMmPerHour <= 0 || ctx.CameraAltitude > pr.BaseMsl)
            return;
        bool snow = pr.IsFrozen;
        var p = _effect.Parameters;
        _uniforms.Apply(ctx);
        p["ViewProj"]?.SetValue(ctx.UnjitteredViewProjection);
        p["ScreenSize"]?.SetValue(new Vector2(ctx.ViewportSize.X, ctx.ViewportSize.Y));
        p["PixelAngle"]?.SetValue(ctx.PixelAngle);
        p["SceneDepth"]?.SetValue(linearDepth);
        p["Time"]?.SetValue((float)(Time % 10_000));
        p["NearClip"]?.SetValue(Cockpit ? 2.5f : 0f);
        SetLights(ctx, p);

        // Camera velocity from the frame history (render axes): what the streaks are relative to.
        var camVel = Vector3.Zero;
        if (ctx.HasPreviousFrame && dt > 1e-4f)
        {
            var d = ctx.CameraPosition - ctx.PreviousCameraPosition;
            camVel = new Vector3((float)d.X, (float)d.Y, (float)d.Z) / dt;
            if (camVel.Length() > 400)
                camVel = Vector3.Zero; // a teleport, not motion
        }
        float fall = (float)pr.FallSpeed;
        var particleVel = Wind + new Vector3(0, -fall, 0);
        var relative = particleVel - camVel;

        _device.SetVertexBuffer(_vertices);
        _device.Indices = _indices;
        _device.BlendState = Premultiplied;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        float rateScale = (float)Math.Clamp(Math.Sqrt(pr.RateMmPerHour / (snow ? 4.0 : 16.0)), 0.12, 1.0);
        // Two nested boxes: near drops are few and large, far ones many and faint.
        DrawBox(ctx, p, snow ? 16f : 14f, rateScale * (snow ? 0.35f : 0.5f), particleVel, relative, snow, pr);
        DrawBox(ctx, p, snow ? 45f : 40f, rateScale * (snow ? 0.6f : 1f), particleVel, relative, snow, pr);

        if (Cockpit && !snow)
            DrawWindscreen(ctx, target, linearDepth, pr);
    }

    private void DrawBox(RenderContext ctx, EffectParameterCollection p, float box, float density, Vector3 particleVel, Vector3 relative,
        bool snow, PrecipitationState pr)
    {
        // World-anchored box: offset = frac((−camera + drift·t) / box); render axes, computed in double.
        var cam = ctx.CameraPosition;
        double t = Time;
        Vector3 Offset() => new(
            Frac((-cam.X + particleVel.X * t) / box),
            Frac((-cam.Y + particleVel.Y * t) / box),
            Frac((-cam.Z + particleVel.Z * t) / box));
        p["BoxParams"]?.SetValue(new Vector4(box, density, snow ? 1f / 100f : 1f / 45f, snow ? 1 : 0));
        p["BoxOffset"]?.SetValue(Offset());
        p["Velocity"]?.SetValue(relative);
        float radius = snow ? 0.006f : (float)(0.0004 + 0.00006 * Math.Min(pr.RateMmPerHour, 25));
        float opacity = snow ? 0.45f : (box < 20 ? 0.16f : 0.07f);
        p["DropParams"]?.SetValue(new Vector4(radius, opacity, FogExtinction, SunVisibility));
        _effect.CurrentTechnique = _effect.Techniques["Particles"];
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, ParticleCount * 2);
        }
    }

    private void DrawWindscreen(RenderContext ctx, RenderTarget2D target, Texture2D linearDepth, PrecipitationState pr)
    {
        if (_copy is null || _copy.Width != target.Width || _copy.Height != target.Height)
        {
            _copy?.Dispose();
            _copy = new RenderTarget2D(_device, target.Width, target.Height, false, SurfaceFormat.HalfVector4, DepthFormat.None);
        }
        var p = _effect.Parameters;
        _device.SetRenderTarget(_copy);
        _device.BlendState = BlendState.Opaque;
        p["SceneColor"]?.SetValue(target);
        _effect.CurrentTechnique = _effect.Techniques["Copy"];
        _triangle.Draw(_effect);

        _device.SetRenderTarget(target);
        _device.BlendState = Premultiplied;
        p["SceneColor"]?.SetValue(_copy);
        p["SceneDepth"]?.SetValue(linearDepth);
        float occupancy = (float)Math.Clamp(0.15 + 0.06 * pr.RateMmPerHour, 0.15, 0.85);
        float stream = MathHelper.Clamp((Airspeed - 15f) / 50f, 0f, 1f);
        p["GlassParams"]?.SetValue(new Vector4(14f, occupancy, stream, (float)(Time % 1000)));
        _effect.CurrentTechnique = _effect.Techniques["Windscreen"];
        _triangle.Draw(_effect);
    }

    private void SetLights(RenderContext ctx, EffectParameterCollection p)
    {
        int count = 0;
        if (Lights is { } frame && frame.Lights.Length > 0)
        {
            var lights = frame.Lights;
            int n = LocalLightBudget.Select(lights, _selected);
            for (int k = 0; k < n && count < 2; k++)
            {
                ref readonly var l = ref lights[_selected[k]];
                if (l.CosCutoff < 0.3f)
                    continue;
                var ps = _lightParams[count];
                var c = l.Color * ctx.PreExposure;
                _beamPosition[count] = new Vector4(l.Position, MathF.Max(l.SourceRadius, 0.3f));
                _beamAxis[count] = new Vector4(l.Axis, l.CosCutoff);
                _beamColor[count] = new Vector4(c, l.CutoffFade);
                _beamLobe[count] = new Vector4(l.CoreSharpness, l.CoreWeight, l.SpillSharpness, l.SpillWeight);
                ps[0]?.SetValue(_beamPosition[count]);
                ps[1]?.SetValue(_beamAxis[count]);
                ps[2]?.SetValue(_beamColor[count]);
                ps[3]?.SetValue(_beamLobe[count]);
                count++;
            }
        }
        p["LightCount"]?.SetValue((float)count);
        p["BeamCount"]?.SetValue((float)count);
        p["BeamPosition"]?.SetValue(_beamPosition);
        p["BeamAxis"]?.SetValue(_beamAxis);
        p["BeamColor"]?.SetValue(_beamColor);
        p["BeamLobe"]?.SetValue(_beamLobe);
    }

    private static float Frac(double v) => (float)(v - Math.Floor(v));

    public void Dispose()
    {
        _vertices.Dispose();
        _indices.Dispose();
        _triangle.Dispose();
        _copy?.Dispose();
    }

    private readonly struct ParticleVertex(Vector4 seed, Vector2 corner) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.Position, 0),
            new VertexElement(16, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0));

        public readonly Vector4 Seed = seed;
        public readonly Vector2 Corner = corner;

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }
}
