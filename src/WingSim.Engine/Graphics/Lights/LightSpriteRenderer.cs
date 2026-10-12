using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Draws the light sources themselves (<see cref="FrameLights.Sprites"/>) into the HDR scene: one
/// camera-facing quad per light with the energy-conserving kernel of <see cref="LightSpriteMath"/>,
/// brightness I·T/d² (directivity, inverse square, haze and Rayleigh extinction): the sharp lens image,
/// depth-tested per pixel against the scene's linear depth so the airframe hides lights behind it, plus the
/// eye's disability glare (CIE 146), sized on the GPU from the adapted exposure. Runs after the AA resolve, additively into the resolved HDR image (bound by the caller), with the
/// unjittered projection: the kernel is already band-limited, and a strobe flash must not linger in the
/// TAA history.
/// </summary>
public sealed class LightSpriteRenderer : IDisposable
{
    public const int MaxSprites = 4096;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _viewProj, _screenSize, _sceneDepth, _adaptedEv, _pixelAngle, _pixelSolidAngle, _exposureBias;
    private readonly EffectParameter? _glareScale;
    private readonly DynamicVertexBuffer _vertices;
    private readonly IndexBuffer _indices;
    private readonly SpriteVertex[] _data = new SpriteVertex[MaxSprites * 4];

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

    /// <summary>
    /// Draws <paramref name="sprites"/> additively into the bound HDR target, hidden where
    /// <paramref name="sceneDepth"/> (linear view depth, same size as the target) is nearer.
    /// <paramref name="adaptedEv"/> (1×1, the auto exposure's EV100) and <paramref name="exposureBias"/> (stops) give the
    /// display exposure, which decides how far each lamp's glare halo is visible.
    /// </summary>
    public void Draw(RenderContext ctx, ReadOnlySpan<LightSprite> sprites, Texture2D sceneDepth, Texture2D adaptedEv, float exposureBias)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        float pixelAngle = ctx.PixelAngle;
        float exposure = ctx.PreExposure;
        float pixelSolidAngle = pixelAngle * pixelAngle;
        var view = ctx.View;
        var forward = new Vector3(-view.M13, -view.M23, -view.M33); // camera looks along −Z of the view
        // Display scale for sizing the glare quads: the adaptation is bounded (the meter is on the GPU).
        double boundEv = Math.Max(ctx.EstimatedEv100, LightSpriteMath.GlareBoundEv100);
        float display = (float)LightSpriteMath.DisplayScale(boundEv, exposure, exposureBias);
        float degreesPerPixel = pixelAngle * (180f / MathF.PI);
        float glareScale = (float)LightSpriteMath.GlareScale(Glare);
        float coreShare = (float)(1 - glareScale * LightSpriteMath.GlareShare);
        int count = 0;
        for (int i = 0; i < sprites.Length && count < MaxSprites; i++)
        {
            ref readonly var s = ref sprites[i];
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
            var colour = new Vector4(e.X / pixelSolidAngle, e.Y / pixelSolidAngle, e.Z / pixelSolidAngle, 0f);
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
        if (count == 0)
            return;

        _vertices.SetData(_data, 0, count * 4, SetDataOptions.Discard);
        _uniforms.Apply(ctx);
        _viewProj?.SetValue(ctx.UnjitteredViewProjection);
        _screenSize?.SetValue(new Vector2(ctx.ViewportSize.X, ctx.ViewportSize.Y));
        _sceneDepth?.SetValue(sceneDepth);
        _adaptedEv?.SetValue(adaptedEv);
        _pixelAngle?.SetValue(pixelAngle);
        _pixelSolidAngle?.SetValue(pixelSolidAngle);
        _exposureBias?.SetValue(exposureBias);
        _glareScale?.SetValue(glareScale);
        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _device.SetVertexBuffer(_vertices);
        _device.Indices = _indices;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, count * 2);
        }
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        // The depth and exposure textures are render targets again later in the frame.
        for (int i = 0; i < 4; i++)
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
