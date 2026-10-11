using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Mathematics;

namespace WingSim.Engine.Graphics.Particles;

/// <summary>
/// Contrails and smoke as a post-resolve overlay (<c>Trails.fx</c>). The caller emits in render space
/// (double, world-anchored): trail points behind the engines when the Schmidt–Appleman criterion holds
/// (<see cref="WingSim.Environment.Atmosphere.Contrails"/>), smoke puffs from tyres spinning up at touchdown and
/// from engines lighting up. Trails drift with the wind and spread (optical depth ∝ 1/width,
/// so the ice is conserved), short-lived ones sublimate over their lifetime, persistent ones (ice-supersaturated
/// air) last minutes (width ≈ 100 m at the end of the vortex phase, Schumann 2012). Fixed pools, preallocated vertex arrays: no allocation per frame.
/// </summary>
public sealed class TrailRenderer : ISceneOverlay, IDisposable
{
    /// <summary>Trails (one per engine) the renderer keeps.</summary>
    public const int MaxTrails = 8;

    private const int PointsPerTrail = 1024;
    private const int MaxPuffs = 768;
    private const int MaxVertices = MaxTrails * PointsPerTrail * 6 + MaxPuffs * 6;

    private static readonly BlendState Premultiplied = new()
    {
        Name = "TrailBlend",
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.Zero,
        AlphaDestinationBlend = Blend.One,
    };

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly DynamicVertexBuffer _buffer;
    private readonly TrailVertex[] _vertices = new TrailVertex[MaxVertices];
    private readonly Trail[] _trails = new Trail[MaxTrails];
    private readonly Puff[] _puffs = new Puff[MaxPuffs];
    private int _puffCursor;

    private struct TrailPoint
    {
        public Vec3d Position;
        public double Born;
        public float Tau0, Width0, Lifetime;
        public bool Break; // no segment from the previous point to this one
    }

    private sealed class Trail
    {
        public readonly TrailPoint[] Points = new TrailPoint[PointsPerTrail];
        public int Head, Count;
        public bool Broken = true;
    }

    private struct Puff
    {
        public Vec3d Position;
        public Vector3 Velocity, Albedo;
        public float Age, Life, Size0, Growth, Tau0, Asymmetry;
    }

    public TrailRenderer(GraphicsDevice device, Effect effect)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(effect);
        _device = device;
        _effect = effect;
        _uniforms = new SceneUniforms(effect);
        _buffer = new DynamicVertexBuffer(device, TrailVertex.Declaration, MaxVertices, BufferUsage.WriteOnly);
        for (int i = 0; i < MaxTrails; i++)
            _trails[i] = new Trail();
    }

    /// <summary>Vertices drawn in the last frame (diagnostics).</summary>
    public int LastVertexCount { get; private set; }

    /// <summary>Trail points alive (diagnostics).</summary>
    public int TrailPointCount
    {
        get
        {
            int n = 0;
            foreach (var t in _trails)
                n += t.Count;
            return n;
        }
    }

    /// <summary>Simulation time, s (ages).</summary>
    public double Time { get; set; }

    /// <summary>Wind at flight level, render axes, m/s (trails and smoke drift with it).</summary>
    public Vector3 Wind { get; set; }

    /// <summary>
    /// Appends a point to trail <paramref name="trail"/> at render position <paramref name="position"/>.
    /// <paramref name="lifetime"/>: visible life of this part of the trail, s (∞ = persistent).
    /// </summary>
    public void AddTrailPoint(int trail, Vec3d position, float opticalDepth, float width, float lifetime)
    {
        if ((uint)trail >= MaxTrails)
            return;
        var t = _trails[trail];
        int index = (t.Head + t.Count) % PointsPerTrail;
        if (t.Count == PointsPerTrail)
            t.Head = (t.Head + 1) % PointsPerTrail;
        else
            t.Count++;
        t.Points[index] = new TrailPoint
        {
            Position = position, Born = Time, Tau0 = opticalDepth, Width0 = width,
            Lifetime = float.IsFinite(lifetime) ? lifetime : 1800f, Break = t.Broken,
        };
        t.Broken = false;
    }

    /// <summary>Ends the current segment of a trail (the criterion stopped holding, or a teleport).</summary>
    public void BreakTrail(int trail)
    {
        if ((uint)trail < MaxTrails)
            _trails[trail].Broken = true;
    }

    /// <summary>
    /// Moves everything by <paramref name="shift"/> (render metres): the render frame was re-anchored and a
    /// fixed point of the world now has these new render coordinates.
    /// </summary>
    public void Shift(Vec3d shift)
    {
        foreach (var t in _trails)
        {
            for (int k = 0; k < t.Count; k++)
                t.Points[(t.Head + k) % PointsPerTrail].Position += shift;
        }
        for (int i = 0; i < _puffs.Length; i++)
            _puffs[i].Position += shift;
    }

    /// <summary>Removes every trail and puff (teleport, new flight).</summary>
    public void Clear()
    {
        foreach (var t in _trails)
        {
            t.Count = 0;
            t.Head = 0;
            t.Broken = true;
        }
        for (int i = 0; i < _puffs.Length; i++)
            _puffs[i].Life = 0;
    }

    /// <summary>
    /// Emits a smoke puff. <paramref name="size"/> initial radius (m), <paramref name="growth"/> radius growth
    /// (m/s), <paramref name="life"/> s, <paramref name="opticalDepth"/> through its centre, <paramref name="albedo"/>
    /// single-scattering albedo (tyre smoke ≈ 0.85 grey-white, kerosene start-up smoke ≈ 0.5 grey-brown).
    /// </summary>
    public void EmitPuff(Vec3d position, Vector3 velocity, float size, float growth, float life, float opticalDepth, Vector3 albedo, float asymmetry = 0.5f)
    {
        ref var p = ref _puffs[_puffCursor];
        _puffCursor = (_puffCursor + 1) % MaxPuffs;
        p = new Puff
        {
            Position = position, Velocity = velocity, Albedo = albedo, Age = 0, Life = life, Size0 = size, Growth = growth,
            Tau0 = opticalDepth, Asymmetry = asymmetry,
        };
    }

    /// <summary>Advances drift, spreading and decay by <paramref name="dt"/> s.</summary>
    public void Update(float dt)
    {
        if (dt <= 0)
            return;
        var wind = new Vec3d(Wind.X, Wind.Y, Wind.Z);
        foreach (var t in _trails)
        {
            for (int k = 0; k < t.Count; k++)
            {
                ref var p = ref t.Points[(t.Head + k) % PointsPerTrail];
                double age = Time - p.Born;
                // The wake vortex pair carries the young trail down (~2 m/s for the first minute).
                double sink = age < 90 ? 2.0 * (1 - age / 90) : 0;
                p.Position += (wind + new Vec3d(0, -sink, 0)) * dt;
            }
            // Drop expired points from the tail.
            while (t.Count > 0 && Time - t.Points[t.Head].Born > t.Points[t.Head].Lifetime)
            {
                t.Head = (t.Head + 1) % PointsPerTrail;
                t.Count--;
                if (t.Count > 0)
                    t.Points[t.Head].Break = true;
            }
        }
        for (int i = 0; i < _puffs.Length; i++)
        {
            ref var p = ref _puffs[i];
            if (p.Life <= 0)
                continue;
            p.Age += dt;
            if (p.Age >= p.Life)
            {
                p.Life = 0;
                continue;
            }
            p.Velocity *= MathF.Exp(-dt / 1.2f); // aerodynamic drag of the puff
            p.Velocity.Y += 0.6f * dt;          // warm smoke rises a little
            var v = p.Velocity + Wind;
            p.Position += new Vec3d(v.X, v.Y, v.Z) * dt;
        }
    }

    /// <inheritdoc />
    public void Draw(RenderContext ctx, RenderTarget2D target, Texture2D linearDepth, float dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        int n = BuildTrails(ctx);
        n = BuildPuffs(ctx, n);
        LastVertexCount = n;
        if (n == 0)
            return;
        _buffer.SetData(_vertices, 0, n, SetDataOptions.Discard);
        _uniforms.Apply(ctx);
        var p = _effect.Parameters;
        p["ViewProj"]?.SetValue(ctx.UnjitteredViewProjection);
        p["SceneDepth"]?.SetValue(linearDepth);
        _device.SetVertexBuffer(_buffer);
        _device.BlendState = Premultiplied;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawPrimitives(PrimitiveType.TriangleList, 0, n / 3);
        }
    }

    // Width (m) and optical depth of a trail point at its age: spreading conserves the ice (τ·w constant),
    // the young trail fades in over the first second (the plume cools and the ice nucleates), short-lived
    // trails sublimate over their lifetime.
    private void PointShape(in TrailPoint p, out float width, out float tau)
    {
        float age = (float)(Time - p.Born);
        // Vortex phase (≈ 2 min): the wake spreads the plume to ~100 m; then turbulent diffusion (√t).
        width = p.Width0 + 0.8f * MathF.Min(age, 120f) + 3f * MathF.Sqrt(MathF.Max(age - 120f, 0f));
        float fadeIn = MathHelper.Clamp((age - 0.08f) / 0.5f, 0f, 1f);
        float life = 1f - MathHelper.Clamp(age / p.Lifetime, 0f, 1f);
        tau = p.Tau0 * (p.Width0 / width) * fadeIn * life * MathF.Sqrt(life);
    }

    private int BuildTrails(RenderContext ctx)
    {
        int n = 0;
        var camera = ctx.CameraPosition;
        var albedo = new Vector4(1f, 1f, 1f, 0.75f);
        foreach (var t in _trails)
        {
            for (int k = 1; k < t.Count && n + 6 <= _vertices.Length - MaxPuffs * 6; k++)
            {
                ref readonly var a = ref t.Points[(t.Head + k - 1) % PointsPerTrail];
                ref readonly var b = ref t.Points[(t.Head + k) % PointsPerTrail];
                if (b.Break)
                    continue;
                var pa = Relative(a.Position, camera);
                var pb = Relative(b.Position, camera);
                PointShape(a, out float wa, out float ta);
                PointShape(b, out float wb, out float tb);
                if (ta < 1e-3f && tb < 1e-3f)
                    continue;
                var tangent = pb - pa;
                if (tangent.LengthSquared() < 1e-6f)
                    continue;
                var mid = (pa + pb) * 0.5f;
                var side = Vector3.Cross(tangent, mid);
                if (side.LengthSquared() < 1e-12f)
                    continue;
                side = Vector3.Normalize(side);
                var a0 = pa - side * wa; var a1 = pa + side * wa;
                var b0 = pb - side * wb; var b1 = pb + side * wb;
                _vertices[n++] = new TrailVertex(a0, new Vector4(-1, 0, ta, 0), albedo);
                _vertices[n++] = new TrailVertex(a1, new Vector4(1, 0, ta, 0), albedo);
                _vertices[n++] = new TrailVertex(b1, new Vector4(1, 1, tb, 0), albedo);
                _vertices[n++] = new TrailVertex(a0, new Vector4(-1, 0, ta, 0), albedo);
                _vertices[n++] = new TrailVertex(b1, new Vector4(1, 1, tb, 0), albedo);
                _vertices[n++] = new TrailVertex(b0, new Vector4(-1, 1, tb, 0), albedo);
            }
        }
        return n;
    }

    private int BuildPuffs(RenderContext ctx, int n)
    {
        var view = ctx.View;
        var right = new Vector3(view.M11, view.M21, view.M31);
        var up = new Vector3(view.M12, view.M22, view.M32);
        var camera = ctx.CameraPosition;
        for (int i = 0; i < _puffs.Length && n + 6 <= _vertices.Length; i++)
        {
            ref readonly var p = ref _puffs[i];
            if (p.Life <= 0)
                continue;
            float size = p.Size0 + p.Growth * p.Age;
            float fade = 1f - p.Age / p.Life;
            float tau = p.Tau0 * (p.Size0 / size) * (p.Size0 / size) * fade * MathHelper.Clamp(p.Age * 8f, 0f, 1f);
            if (tau < 1e-3f)
                continue;
            var c = Relative(p.Position, camera);
            var albedo = new Vector4(p.Albedo, p.Asymmetry);
            var r = right * size;
            var u = up * size;
            _vertices[n++] = new TrailVertex(c - r - u, new Vector4(-1, -1, tau, 1), albedo);
            _vertices[n++] = new TrailVertex(c + r - u, new Vector4(1, -1, tau, 1), albedo);
            _vertices[n++] = new TrailVertex(c + r + u, new Vector4(1, 1, tau, 1), albedo);
            _vertices[n++] = new TrailVertex(c - r - u, new Vector4(-1, -1, tau, 1), albedo);
            _vertices[n++] = new TrailVertex(c + r + u, new Vector4(1, 1, tau, 1), albedo);
            _vertices[n++] = new TrailVertex(c - r + u, new Vector4(-1, 1, tau, 1), albedo);
        }
        return n;
    }

    private static Vector3 Relative(Vec3d p, Vec3d camera)
    {
        var d = p - camera;
        return new Vector3((float)d.X, (float)d.Y, (float)d.Z);
    }

    public void Dispose() => _buffer.Dispose();

    private readonly struct TrailVertex(Vector3 position, Vector4 shape, Vector4 albedo) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector4, VertexElementUsage.Position, 0),
            new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1));

        public readonly Vector4 Position = new(position, 1);
        public readonly Vector4 Shape = shape;
        public readonly Vector4 Albedo = albedo;

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }
}
