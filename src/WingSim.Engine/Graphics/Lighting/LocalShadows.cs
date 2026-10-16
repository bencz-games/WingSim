using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Lights;
using NumVector3 = System.Numerics.Vector3;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Shadow maps of the few local lights whose shadows of the aircraft are seen: the apron floodlights it stands
/// under (its shadow on the apron, self-shadowing of the airframe) and its own landing, turnoff and taxi lamps (the
/// nose gear and engines in their beams). Each frame the <see cref="LightingSettings.LocalShadowSlots"/> shadow-casting
/// lights of the shading budget that light the aircraft most get a perspective map in a 2 × 1 atlas of
/// <see cref="LightingSettings.LocalShadowSize"/>² tiles (R32F, linear depth along the light's view axis, its own depth buffer; MonoGame's API has
/// no sampled depth texture, see <see cref="ShadowCascades"/>). Two slots is what the aircraft and pavement shaders' constant files hold. Only the focus
/// object (the aircraft) casts: a map from a floodlight is the cone from the mast through the aircraft's bounding
/// sphere, which contains every point its shadow can fall on; a lamp on the aircraft looks along its beam over its whole
/// cutoff cone (up to <see cref="MaxLampHalfAngle"/>), since outside its map it lights everything, through the airframe.
/// The parts inside the hull (<c>interior</c>) are left out of the casters. Lighting.fxh (LOCAL_LIGHT_SHADOWS) filters them with PCF in
/// AddLocalLights; the pavement, whose floodlighting is per vertex, subtracts the shadowed masts' light per pixel.
/// </summary>
public sealed class LocalShadows : IDisposable
{
    /// <summary>Atlas tiles (2 × 1), the most lights with a shadow map in one frame (Lighting.fxh: LocalShadowSlots[6]).</summary>
    public const int MaxSlots = 2;

    /// <summary>Largest resolution of one light's map (<see cref="LightingSettings.LocalShadowSize"/> is clamped to it).</summary>
    public const int MaxTileSize = 2048;

    /// <summary>Smallest distance from a lamp on the aircraft to its map's near plane, m (clears its own housing).</summary>
    private const float LampNear = 0.25f;

    /// <summary>
    /// Horizontal daylight illuminance (lux) above which no local light gets a shadow map: by day (and until the end of
    /// civil twilight) a floodlight's or lamp's shadow is lost in the sky's light, and the maps and their filtering in
    /// the aircraft and pavement shaders would cost ≈ 1.5 ms for nothing.
    /// </summary>
    public const float DaylightLimit = 200f;

    /// <summary>Height of the aircraft above the ground (m) up to which its own lamps get shadow maps.</summary>
    public const float LampShadowHeight = 60f;

    /// <summary>
    /// Widest half angle of a lamp's map, rad (75°): a lamp's map covers its whole cutoff cone, since outside its map the
    /// light reaches everything unshadowed. Its beam's edge was not enough: the A320 landing light (11° beam, 1 % spill
    /// of 30° out to 60°) put a sharp-edged patch of spill on the forward fuselage, through the fairing it sits in.
    /// </summary>
    internal const float MaxLampHalfAngle = 75f * MathF.PI / 180;

    private readonly GraphicsDevice _device;
    private readonly LightingSettings _settings;
    private int _size;   // resolution of the atlas's tiles
    private readonly Matrix[] _viewProjection = new Matrix[MaxSlots];
    private readonly BoundingSphere[] _bounds = new BoundingSphere[MaxSlots];
    private RenderTarget2D? _atlas;
    private int _count;

    public LocalShadows(GraphicsDevice device, LightingSettings settings)
    {
        _device = device;
        _settings = settings;
    }

    /// <summary>Number of local shadow maps this frame.</summary>
    public int Count => _count;

    /// <summary>
    /// Chooses the lights and fits their maps. <paramref name="order"/> lists, in shader order, the indices into
    /// <paramref name="lights"/> of the local lights uploaded this frame (<see cref="LightingState.LocalLightPosition"/>…).
    /// </summary>
    public void Prepare(RenderContext ctx, LightingFocus? focus, ReadOnlySpan<LocalLight> lights, ReadOnlySpan<int> order, LightingState state)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(state);
        _count = 0;
        state.LocalShadowLights = new Vector4(-1);
        int slots = Math.Min(_settings.LocalShadowSlots, MaxSlots);
        float daylight = ctx.DirectHorizontalIlluminance + ctx.DiffuseHorizontalIlluminance;
        if (slots <= 0 || focus is not { } f || !_settings.LocalLights || daylight > DaylightLimit)
        {
            state.LocalShadowMap = null;
            return;
        }
        EnsureAtlas();
        state.LocalShadowMap = _atlas;

        // Rank: illuminance the light can put on the aircraft (flux over the squared distance, at least the sphere's radius).
        Span<int> chosen = stackalloc int[MaxSlots];
        Span<float> scores = stackalloc float[MaxSlots];
        var centre = new NumVector3(f.Center.X, f.Center.Y, f.Center.Z);
        float radius = f.Radius;
        int n = 0;
        // High above the ground the lamps' shadows (gear and engines in their pools) are too far below to be seen.
        bool lampShadows = _settings.LampShadows && f.Center.Y - f.GroundHeight < LampShadowHeight;
        for (int k = 0; k < order.Length; k++)
        {
            ref readonly var l = ref lights[order[k]];
            if (!l.CastsShadows || l.GroundBounce || !(l.Flux > 0) || (!l.Floodlight && !lampShadows))
                continue;
            if (!FloodlightLobe.MayReach(l.Position, l.Axis, l.CosCutoff, centre, radius))
                continue;
            float score = l.Flux / Math.Max((l.Position - centre).LengthSquared(), radius * radius);
            if (n == slots && score <= scores[n - 1])
                continue;
            int j = n < slots ? n++ : n - 1;
            while (j > 0 && scores[j - 1] < score)
            {
                scores[j] = scores[j - 1];
                chosen[j] = chosen[j - 1];
                j--;
            }
            scores[j] = score;
            chosen[j] = k;
        }

        // Floodlights: what the pavement needs to take a shadowed mast's per-vertex light back out (their lobe is shared).
        var flood = new Vector4(0f, 0f, FloodlightLobe.CosCutoff, FloodlightLobe.CutoffFade);
        var shadowLights = new Vector4(-1, -1, -FloodlightLobe.K, 1f / _size);   // w: one texel of a tile (Shading.hlsli)
        for (int s = 0; s < n; s++)
        {
            int k = chosen[s];
            ref readonly var l = ref lights[order[k]];
            var fit = FitSlot(l, centre, radius * 1.05f);
            _viewProjection[s] = fit.ViewProjection;
            _bounds[s] = new BoundingSphere(new Vector3(centre.X, centre.Y, centre.Z), radius * 1.05f);
            state.LocalShadowSlots[s * 3] = fit.Position;
            state.LocalShadowSlots[s * 3 + 1] = fit.Axis;
            state.LocalShadowSlots[s * 3 + 2] = fit.Right;
            float intensity = l.Floodlight ? 0.2126f * l.Color.X + 0.7152f * l.Color.Y + 0.0722f * l.Color.Z : 0f;
            if (s == 0)
            {
                shadowLights.X = k;
                flood.X = intensity;
            }
            else
            {
                shadowLights.Y = k;
                flood.Y = intensity;
            }
        }
        state.LocalShadowLights = shadowLights;
        state.LocalShadowFlood = flood;
        _count = n;
    }

    /// <summary>Renders the maps (switches the render target).</summary>
    public void Render(RenderContext ctx, IFrameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (_count == 0 || _atlas is null)
            return;
        _device.SetRenderTarget(_atlas);
        _device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, Vector4.One, 1f, 0);
        for (int s = 0; s < _count; s++)
        {
            _device.Viewport = new Viewport(s * _size, 0, _size, _size);
            scene.DrawShadowCasters(ctx, new ShadowCasterPass(ShadowCascadeKind.Local, s, _viewProjection[s], _bounds[s]));
        }
        _device.SetRenderTarget(null);
    }

    /// <summary>
    /// The light's perspective map and its compact form for the shaders. Depth is written linearly,
    /// (d − near) / (far − near), d the distance along the view axis.
    /// </summary>
    /// <param name="ViewProjection">Camera-relative render space → light clip space (the caster pass).</param>
    /// <param name="Position">xyz light position, w 1/tan(half angle) (the projection scale).</param>
    /// <param name="Axis">xyz unit view axis, w near plane distance, m.</param>
    /// <param name="Right">xyz unit right axis of the view (up = right × axis), w 1/(far − near).</param>
    internal readonly record struct SlotFit(Matrix ViewProjection, Vector4 Position, Vector4 Axis, Vector4 Right);

    /// <summary>
    /// Fits a light's map: from outside the aircraft's sphere (<paramref name="centre"/>, <paramref name="radius"/>) the
    /// cone through it; from a lamp on the aircraft its whole cutoff cone (8° to <see cref="MaxLampHalfAngle"/>).
    /// </summary>
    internal static SlotFit FitSlot(in LocalLight l, NumVector3 centre, float radius)
    {
        var p = l.Position;
        var toCentre = centre - p;
        float dist = toCentre.Length();
        NumVector3 axis;
        float half, near;
        if (dist > radius * 1.2f)
        {
            // From outside (a mast): the cone through the aircraft's sphere.
            axis = toCentre / dist;
            half = MathF.Asin(Math.Min(radius / dist, 0.999f));
            near = Math.Max(dist - radius, LampNear);
        }
        else
        {
            // A lamp on the aircraft: along its beam, out to its cutoff (no light beyond).
            axis = NumVector3.Normalize(l.Axis);
            half = Math.Clamp(MathF.Acos(Math.Clamp(l.CosCutoff, -1f, 1f)), 8f * MathF.PI / 180, MaxLampHalfAngle);
            near = LampNear + l.SourceRadius;
        }
        float far = dist + radius;
        var up = MathF.Abs(axis.Y) < 0.9f ? NumVector3.UnitY : NumVector3.UnitX;
        var view = Matrix.CreateLookAt(new Vector3(p.X, p.Y, p.Z), new Vector3(p.X + axis.X, p.Y + axis.Y, p.Z + axis.Z), new Vector3(up.X, up.Y, up.Z));
        var projection = Matrix.CreatePerspectiveFieldOfView(2 * half, 1f, near, far);
        // Clip z = (d − near) / (far − near), linear: the caster writes it as its depth (Model.fx, CasterTransform), the
        // rasteriser's z / w stays monotonic in d.
        projection.M33 /= far;
        projection.M43 /= far;
        // The view's right axis (Matrix.CreateLookAt: x = normalize(up × (−axis))); the shader rebuilds up = right × axis.
        var right = NumVector3.Normalize(NumVector3.Cross(up, -axis));
        return new SlotFit(view * projection, new Vector4(p.X, p.Y, p.Z, 1f / MathF.Tan(half)),
            new Vector4(axis.X, axis.Y, axis.Z, near), new Vector4(right.X, right.Y, right.Z, 1f / (far - near)));
    }

    // Resolution of one tile this frame (the setting, clamped).
    private int TileSize => Math.Clamp(_settings.LocalShadowSize, 256, MaxTileSize);

    private void EnsureAtlas()
    {
        int size = TileSize;
        if (_atlas is not null && size == _size)
            return;
        _atlas?.Dispose();
        _size = size;
        _atlas = new RenderTarget2D(_device, size * MaxSlots, size, false, SurfaceFormat.Single, DepthFormat.Depth24);
    }

    public void Dispose() => _atlas?.Dispose();
}
