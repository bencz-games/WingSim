using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Full-screen physically based sky (sky-view tables + true-size solar disc). Drawn first, with the
/// colour + linear-depth targets bound; no depth test or write. View rays from the frustum corners.
/// </summary>
public sealed class SkyRenderer
{
    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly FullScreenTriangle _triangle;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _topLeft, _topRight, _bottomLeft, _bottomRight, _disc, _radius, _aspect, _pixelAngle;
    private readonly EffectParameter? _glowColor, _glowLow, _glowHigh, _glowLobe;

    public SkyRenderer(GraphicsDevice device, Effect skyEffect, FullScreenTriangle triangle)
    {
        _device = device;
        _effect = skyEffect;
        _triangle = triangle;
        _uniforms = new SceneUniforms(skyEffect);
        var p = skyEffect.Parameters;
        _topLeft = p["CornerTopLeft"];
        _topRight = p["CornerTopRight"];
        _bottomLeft = p["CornerBottomLeft"];
        _bottomRight = p["CornerBottomRight"];
        _disc = p["SunDiscRadiance"];
        _radius = p["SunAngularRadius"];
        _aspect = p["SunDiscAspect"];
        _pixelAngle = p["PixelAngle"];
        _glowColor = p["SkyglowColor"];
        _glowLow = p["SkyglowLow"];
        _glowHigh = p["SkyglowHigh"];
        _glowLobe = p["SkyglowLobe"];
    }

    public void Draw(RenderContext ctx)
    {
        float ty = MathF.Tan(ctx.FieldOfView * 0.5f);
        float tx = ty * ctx.AspectRatio;
        var cameraToWorld = Matrix.Transpose(ctx.View); // rotation-only view: inverse == transpose
        // TAA jitter: screen NDC s shows the unjittered direction at s − jitter (the solar disc edge and the
        // horizon get anti-aliased like the geometry).
        var j = ctx.Jitter;
        _topLeft?.SetValue(Vector3.TransformNormal(new Vector3((-1f - j.X) * tx, (1f - j.Y) * ty, -1f), cameraToWorld));
        _topRight?.SetValue(Vector3.TransformNormal(new Vector3((1f - j.X) * tx, (1f - j.Y) * ty, -1f), cameraToWorld));
        _bottomLeft?.SetValue(Vector3.TransformNormal(new Vector3((-1f - j.X) * tx, (-1f - j.Y) * ty, -1f), cameraToWorld));
        _bottomRight?.SetValue(Vector3.TransformNormal(new Vector3((1f - j.X) * tx, (-1f - j.Y) * ty, -1f), cameraToWorld));
        _disc?.SetValue(ctx.SunDiscRadiance);
        _radius?.SetValue(ctx.SunAngularRadius);
        _aspect?.SetValue(ctx.SunDiscAspect);
        _pixelAngle?.SetValue(ctx.PixelAngle);
        _glowColor?.SetValue(ctx.SkyglowColor);
        _glowLow?.SetValue(ctx.SkyglowLow);
        _glowHigh?.SetValue(ctx.SkyglowHigh);
        _glowLobe?.SetValue(ctx.SkyglowLobe);
        _uniforms.Apply(ctx);

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        _triangle.Draw(_effect);
        _device.DepthStencilState = DepthStencilState.Default;
    }
}
