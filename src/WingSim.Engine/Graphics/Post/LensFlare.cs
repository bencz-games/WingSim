using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// Sun glare and lens ghosts. Visibility of the solar disc is measured on the GPU from the HDR scene
/// (12 samples over the disc, compared with its known radiance) into a 1×1 target smoothed over ~50 ms,
/// so aircraft, terrain and composited clouds occlude it with no CPU read-back. Sprite brightness is a
/// fraction of the extincted solar illuminance (pre-exposed), so the flare fades with haze, twilight
/// and occlusion as it should.
/// </summary>
public sealed class LensFlare : IDisposable
{
    private const int MaxSprites = 10;

    // Ghost placement along the sun → screen-centre line (t = 1 at the centre), size as a fraction of
    // the screen height, shape (0 disc, 1 ring, 2 hexagon, 3 glare) and tint (fraction of E_sun·T/π).
    private static readonly (float T, float Size, float Shape, Vector3 Tint)[] Ghosts =
    [
        (0.45f, 0.055f, 2, new Vector3(0.25f, 0.5f, 1.0f) * 0.004f),
        (0.70f, 0.025f, 0, new Vector3(1.0f, 0.7f, 0.3f) * 0.006f),
        (1.00f, 0.110f, 1, new Vector3(0.4f, 1.0f, 0.6f) * 0.0015f),
        (1.30f, 0.045f, 2, new Vector3(1.0f, 0.45f, 0.8f) * 0.004f),
        (1.60f, 0.140f, 0, new Vector3(0.35f, 0.55f, 1.0f) * 0.0012f),
        (1.90f, 0.022f, 0, new Vector3(1.0f, 0.9f, 0.5f) * 0.008f),
        (2.25f, 0.080f, 2, new Vector3(0.6f, 0.4f, 1.0f) * 0.002f),
    ];

    private static readonly Vector3 GlareTint = new Vector3(1.0f, 0.97f, 0.92f) * 0.05f;
    private const float GlareSize = 0.30f;

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly FullScreenTriangle _triangle;
    private readonly RenderTarget2D _visibility;
    private readonly EffectTechnique _visibilityTechnique, _flareTechnique;
    private readonly EffectParameter? _scene, _visibilityTexture, _sunUv, _sunRadius, _threshold, _onScreen, _blendAlpha, _flareScale;
    private readonly FlareVertex[] _vertices = new FlareVertex[MaxSprites * 6];
    private bool _first = true;

    public LensFlare(GraphicsDevice device, Effect flareEffect, FullScreenTriangle triangle)
    {
        _device = device;
        _effect = flareEffect;
        _triangle = triangle;
        _visibility = new RenderTarget2D(device, 1, 1, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.PreserveContents);
        _visibilityTechnique = flareEffect.Techniques["Visibility"];
        _flareTechnique = flareEffect.Techniques["Flare"];
        var p = flareEffect.Parameters;
        _scene = p["Scene"];
        _visibilityTexture = p["Visibility"];
        _sunUv = p["SunUv"];
        _sunRadius = p["SunRadiusUv"];
        _threshold = p["Threshold"];
        _onScreen = p["OnScreen"];
        _blendAlpha = p["BlendAlpha"];
        _flareScale = p["FlareScale"];
    }

    /// <summary>
    /// Measures sun visibility from <paramref name="scene"/> and draws the sprites additively into it
    /// (rebinds it). Call after all opaque/cloud/transparent passes and the AA resolve, before bloom: the
    /// sprites are screen-space overlays and use the unjittered projection, so they never enter the TAA
    /// history.
    /// </summary>
    public void Render(RenderContext ctx, RenderTarget2D scene, PostSettings settings, float dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.SunGlare && !settings.LensGhosts)
            return;
        var clip = Vector4.Transform(new Vector4(ctx.SunDirection, 0f), ctx.UnjitteredViewProjection);
        bool inFront = clip.W > 1e-4f;
        var ndc = inFront ? new Vector2(clip.X / clip.W, clip.Y / clip.W) : Vector2.Zero;
        var sunUv = new Vector2(ndc.X * 0.5f + 0.5f, 0.5f - ndc.Y * 0.5f);
        float radiusY = MathF.Tan(ctx.SunAngularRadius) / MathF.Tan(ctx.FieldOfView * 0.5f) * 0.5f;
        float discLuminance = MathF.Min(Luminance(ctx.SunDiscRadiance), 60000f);

        // 1. Visibility (1×1, alpha-blended over time).
        _device.SetRenderTarget(_visibility);
        _device.BlendState = BlendState.NonPremultiplied;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = _visibilityTechnique;
        _scene?.SetValue(scene);
        _sunUv?.SetValue(sunUv);
        _sunRadius?.SetValue(new Vector2(radiusY / ctx.AspectRatio, radiusY));
        _threshold?.SetValue(0.25f * discLuminance);
        _onScreen?.SetValue(inFront && discLuminance > 0 ? 1f : 0f);
        _blendAlpha?.SetValue(_first ? 1f : 1f - MathF.Exp(-MathF.Max(dt, 0f) / 0.05f));
        _first = false;
        _triangle.Draw(_effect);

        // 2. Sprites into the scene.
        int count = 0;
        float aspect = ctx.AspectRatio;
        if (settings.SunGlare)
            AddSprite(ref count, ndc, GlareSize, 3, GlareTint, aspect);
        if (settings.LensGhosts)
        {
            foreach (var (t, size, shape, tint) in Ghosts)
                AddSprite(ref count, ndc * (1f - t), size, shape, tint, aspect);
        }
        _device.SetRenderTarget(scene);
        _device.BlendState = BlendState.Additive;
        _effect.CurrentTechnique = _flareTechnique;
        _visibilityTexture?.SetValue(_visibility);
        _flareScale?.SetValue(inFront ? ctx.SunColor * (1f / MathF.PI) : Vector3.Zero);
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserPrimitives(PrimitiveType.TriangleList, _vertices, 0, count * 2);
        }
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    private void AddSprite(ref int count, Vector2 centre, float size, float shape, Vector3 tint, float aspect)
    {
        // size is a fraction of the screen height → NDC half extent = size (height spans 2 NDC units → ×1).
        var half = new Vector2(size / aspect, size);
        var tint4 = new Vector4(tint, 0f);
        int v = count * 6;
        Vector3 P(float x, float y) => new(centre.X + x * half.X, centre.Y + y * half.Y, 0f);
        _vertices[v] = new FlareVertex(P(-1, -1), new Vector4(-1, -1, shape, 0), tint4);
        _vertices[v + 1] = new FlareVertex(P(1, -1), new Vector4(1, -1, shape, 0), tint4);
        _vertices[v + 2] = new FlareVertex(P(1, 1), new Vector4(1, 1, shape, 0), tint4);
        _vertices[v + 3] = _vertices[v];
        _vertices[v + 4] = _vertices[v + 2];
        _vertices[v + 5] = new FlareVertex(P(-1, 1), new Vector4(-1, 1, shape, 0), tint4);
        count++;
    }

    private static float Luminance(Vector3 c) => 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;

    public void Dispose() => _visibility.Dispose();

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly struct FlareVertex(Vector3 position, Vector4 local, Vector4 tint) : IVertexType
    {
        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(28, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1));

        public readonly Vector3 Position = position;
        public readonly Vector4 Local = local;
        public readonly Vector4 Tint = tint;

        VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }
}
