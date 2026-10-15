using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Draws the light sources themselves (<see cref="FrameLights.Sprites"/>) into the HDR scene: one
/// camera-facing quad per light with the energy-conserving kernel of <see cref="LightSpriteMath"/>,
/// brightness I·T/d² (directivity, inverse square, haze and Rayleigh extinction): the sharp lens image,
/// hidden by the airframe as much as its occlusion history says (<see cref="LampVisibility"/>: the scene's linear depth,
/// averaged over the TAA jitter cycle, so a lamp beside a silhouette neither blinks nor pops), plus the eye's disability
/// glare (CIE 146), sized on the GPU from the adapted exposure. Runs after the AA resolve, additively into the resolved
/// HDR image, with the unjittered projection: the kernel is already band-limited, and a strobe flash must not linger in
/// the TAA history. A frame calls <see cref="Prepare"/>, then <see cref="DrawVisibility"/> inside the history's update,
/// then <see cref="Draw"/>.
/// </summary>
public sealed class LightSpriteRenderer : IDisposable
{
    public const int MaxSprites = 4096;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _viewProj, _screenSize, _sceneDepth, _adaptedEv, _pixelAngle, _pixelSolidAngle, _exposureBias;
    private readonly EffectParameter? _glareScale;
    private readonly EffectTechnique _sprites, _visibility;
    private readonly DynamicVertexBuffer _vertices;
    private readonly IndexBuffer _indices;
    private readonly SpriteVertex[] _data = new SpriteVertex[MaxSprites * 4];
    private int _count, _width, _height;
    private float _pixelAngleValue, _glareScaleValue;

    public LightSpriteRenderer(GraphicsDevice device, Effect lightsEffect)
    {
        _device = device;
        _effect = lightsEffect;
        _uniforms = new SceneUniforms(lightsEffect);
        _viewProj = lightsEffect.Parameters["ViewProj"];
        _screenSize = lightsEffect.Parameters["ScreenSize"];
        _sceneDepth = lightsEffect.Parameters["SceneDepth"];
        _adaptedEv = lightsEffect.Parameters["AdaptedEv"];
        _pixelAngle = lightsEffect.Parameters["PixelAngle"];
        _pixelSolidAngle = lightsEffect.Parameters["PixelSolidAngle"];
        _exposureBias = lightsEffect.Parameters["ExposureBias"];
        _glareScale = lightsEffect.Parameters["GlareScale"];
        _sprites = lightsEffect.Techniques["Sprites"];
        _visibility = lightsEffect.Techniques["Visibility"];
        _vertices = new DynamicVertexBuffer(device, SpriteVertex.Declaration, MaxSprites * 4, BufferUsage.WriteOnly);
        var indices = new ushort[MaxSprites * 6];
        for (int i = 0; i < MaxSprites; i++)
        {
            int b = i * 4;
            indices[i * 6] = (ushort)b;
            indices[i * 6 + 1] = (ushort)(b + 1);
            indices[i * 6 + 2] = (ushort)(b + 2);
            indices[i * 6 + 3] = (ushort)b;
            indices[i * 6 + 4] = (ushort)(b + 2);
            indices[i * 6 + 5] = (ushort)(b + 3);
        }
        _indices = new IndexBuffer(device, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
        _indices.SetData(indices);
    }

    /// <summary>Whose optics make the lamps' halos (camera lens or eye).</summary>
    public LightGlare Glare { get; set; }

    /// <summary>User exposure compensation, stops: sizes the halos with the display exposure (set before <see cref="Prepare"/>).</summary>
    public float ExposureBias { get; set; }

    /// <summary>Sprites built by the last <see cref="Prepare"/>.</summary>
    public int Count => _count;

    /// <summary>
    /// Builds this frame's sprites for a target of <paramref name="width"/> × <paramref name="height"/> pixels (the image
    /// they are drawn into: the output size under TAAU, whose pixels are smaller than the render's). Call before
    /// <see cref="DrawVisibility"/> and <see cref="Draw"/>.
    /// </summary>
    public void Prepare(RenderContext ctx, ReadOnlySpan<LightSprite> sprites, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _width = Math.Max(width, 1);
        _height = Math.Max(height, 1);
        float pixelAngle = ctx.PixelAngle * ctx.ViewportSize.X / _width;
        float exposure = ctx.PreExposure;
        float pixelSolidAngle = pixelAngle * pixelAngle;
        var view = ctx.View;
        var forward = new Vector3(-view.M13, -view.M23, -view.M33); // camera looks along −Z of the view
        // Display scale for sizing the glare quads: the adaptation is bounded (the meter is on the GPU).
        double boundEv = Math.Max(ctx.EstimatedEv100, LightSpriteMath.GlareBoundEv100);
        float display = (float)LightSpriteMath.DisplayScale(boundEv, exposure, ExposureBias);
        float degreesPerPixel = pixelAngle * (180f / MathF.PI);
        float glareScale = (float)LightSpriteMath.GlareScale(Glare);
        float coreShare = (float)(1 - glareScale * LightSpriteMath.GlareShare);
        _pixelAngleValue = pixelAngle;
        _glareScaleValue = glareScale;
        int count = 0;
        for (int i = 0; i < sprites.Length && count < MaxSprites; i++)
        {
            ref readonly var s = ref sprites[i];
            if ((uint)s.Slot >= LampVisibility.AircraftSlots)
                throw new InvalidOperationException($"Light sprite slot {s.Slot} is outside the aircraft's occlusion history (0 to {LampVisibility.AircraftSlots - 1}).");
            var p = new Vector3(s.Position.X, s.Position.Y, s.Position.Z);
            float distance = p.Length();
            if (distance < 1e-3f || Vector3.Dot(p, forward) < ctx.NearPlane)
                continue;
            var t = LightSpriteMath.Transmittance(s.Position, ctx.CameraAltitude, ctx.FogDensity, ctx.FogHeight);
            if (ctx.Medium is { } medium)
                t *= MathF.Exp(-(float)medium.WeatherOpticalDepth(ctx.CameraAltitude, ctx.CameraAltitude + s.Position.Y, distance));
            // Pre-exposed illuminance at the eye, lux · PreExposure.
            var e = s.Intensity * t * (exposure / (distance * distance));
            float luminance = 0.2126f * e.X + 0.7152f * e.Y + 0.0722f * e.Z;
            if (!(luminance > 1e-9f))
                continue;
            var footprint = LightSpriteMath.Footprint(distance, s.Radius, luminance, pixelAngle);
            // Pull the quad towards the eye so the lamp's own lens and housing do not hide it.
            float pull = MathF.Min(3f * s.Radius + 0.05f, 0.5f * distance);
            var centre = p * (1f - pull / distance);
            var colour = new Vector4(e.X / pixelSolidAngle, e.Y / pixelSolidAngle, e.Z / pixelSolidAngle, s.Slot);
            float glare = (float)LightSpriteMath.GlareRadius(luminance * display * glareScale, LightSpriteMath.GlareThreshold) / degreesPerPixel;
            float half = glare > 1.5f ? MathF.Max(footprint.HalfSize, MathF.Min(glare, LightSpriteMath.MaxHalfSize)) : footprint.HalfSize;
            var shape = new Vector4(footprint.DiscRadius, footprint.Sigma, half, footprint.InverseArea * coreShare);
            int v = count * 4;
            _data[v] = new SpriteVertex(centre, new Vector2(-1, -1), shape, colour);
            _data[v + 1] = new SpriteVertex(centre, new Vector2(1, -1), shape, colour);
            _data[v + 2] = new SpriteVertex(centre, new Vector2(1, 1), shape, colour);
            _data[v + 3] = new SpriteVertex(centre, new Vector2(-1, 1), shape, colour);
            count++;
        }
        _count = count;
        if (count > 0)
            _vertices.SetData(_data, 0, count * 4, SetDataOptions.Discard);
    }

    /// <summary>
    /// The sprites' occlusion pass: one history texel per lamp in <paramref name="visibility"/> (its atlas bound by
    /// <see cref="LampVisibility.BeginUpdate"/>), measured against <paramref name="sceneDepth"/> (this frame's linear view
    /// depth, jittered).
    /// </summary>
    public void DrawVisibility(RenderContext ctx, LampVisibility visibility, Texture2D sceneDepth)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(visibility);
        if (_count == 0)
            return;
        SetParameters(ctx, sceneDepth, null);
        visibility.Apply(_effect, update: true, _width);
        DrawQuads(_visibility);
    }

    /// <summary>
    /// Draws the prepared sprites additively into the bound HDR target, hidden as <paramref name="visibility"/> says (this
    /// frame's history; per pixel against <paramref name="sceneDepth"/> for lenses that cover pixels).
    /// <paramref name="adaptedEv"/> (1×1, the auto exposure's EV100) gives the display exposure, which decides how far
    /// each lamp's glare halo is visible.
    /// </summary>
    public void Draw(RenderContext ctx, LampVisibility visibility, Texture2D sceneDepth, Texture2D adaptedEv)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(visibility);
        if (_count == 0)
            return;
        SetParameters(ctx, sceneDepth, adaptedEv);
        visibility.Apply(_effect, update: false, _width);
        _device.BlendState = BlendState.Additive;
        DrawQuads(_sprites);
        _device.BlendState = BlendState.Opaque;
    }

    private void SetParameters(RenderContext ctx, Texture2D sceneDepth, Texture2D? adaptedEv)
    {
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.UnjitteredViewProjection);
        _screenSize?.SetValue(new Vector2(_width, _height));
        _sceneDepth?.SetValue(sceneDepth);
        if (adaptedEv is not null)
            _adaptedEv?.SetValue(adaptedEv);
        _pixelAngle?.SetValue(_pixelAngleValue);
        _pixelSolidAngle?.SetValue(_pixelAngleValue * _pixelAngleValue);
        _exposureBias?.SetValue(ExposureBias);
        _glareScale?.SetValue(_glareScaleValue);
    }

    private void DrawQuads(EffectTechnique technique)
    {
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.SetVertexBuffer(_vertices);
        _device.Indices = _indices;
        _effect.CurrentTechnique = technique;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, _count * 2);
        }
        _device.DepthStencilState = DepthStencilState.Default;
        // The exposure, depth and history textures are render targets again later in the frame.
        for (int i = 0; i < 3; i++)
            _device.Textures[i] = null;
    }

    public void Dispose()
    {
        _vertices.Dispose();
        _indices.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct SpriteVertex(Vector3 position, Vector2 corner, Vector4 shape, Vector4 colour) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(20, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
            new VertexElement(36, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2));

        public readonly Vector3 Position = position;
        public readonly Vector2 Corner = corner;
        public readonly Vector4 Shape = shape;
        public readonly Vector4 Colour = colour;

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }
}
