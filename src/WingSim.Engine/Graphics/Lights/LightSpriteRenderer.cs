using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Draws the light sources themselves (<see cref="FrameLights.Sprites"/>) into the HDR scene: one
/// camera-facing quad per light with the energy-conserving kernel of <see cref="LightSpriteMath"/>,
/// brightness I·T/d² (directivity, inverse square, haze and Rayleigh extinction), depth-tested per pixel
/// against the scene's linear depth so the airframe hides lights behind it. Bloom turns the brightest into
/// glare. Runs after the AA resolve, additively into the resolved HDR image (bound by the caller), with the
/// unjittered projection: the kernel is already band-limited, and a strobe flash must not linger in the
/// TAA history.
/// </summary>
public sealed class LightSpriteRenderer : IDisposable
{
    public const int MaxSprites = 4096;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _viewProj, _screenSize, _sceneDepth;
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

    /// <summary>
    /// Draws <paramref name="sprites"/> additively into the bound HDR target, hidden where
    /// <paramref name="sceneDepth"/> (linear view depth, same size as the target) is nearer.
    /// </summary>
    public void Draw(RenderContext ctx, ReadOnlySpan<LightSprite> sprites, Texture2D sceneDepth)
    {
        float pixelAngle = ctx.PixelAngle;
        float exposure = ctx.PreExposure;
        float pixelSolidAngle = pixelAngle * pixelAngle;
        var view = ctx.View;
        var forward = new Vector3(-view.M13, -view.M23, -view.M33); // camera looks along −Z of the view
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
            var shape = new Vector4(footprint.DiscRadius, footprint.Sigma, footprint.HalfSize, footprint.InverseArea);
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
