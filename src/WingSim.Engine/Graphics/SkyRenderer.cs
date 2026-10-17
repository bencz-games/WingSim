using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Post;

namespace WingSim.Engine.Graphics;

/// <summary>
/// Full-screen physically based sky (sky-view tables, city skyglow), drawn first with the colour + linear-depth targets
/// bound, no depth test or write; and the true-size solar disc (<see cref="DrawSunDisc"/>), drawn after the cloud
/// composite over the sky pixels only, times the clouds' exact transmittance towards it (research 14 N1 decision 11:
/// through the march's 1 % floor the disc showed through a storm, FECHA 4.12). View rays from the frustum corners.
/// </summary>
public sealed class SkyRenderer
{
    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly FullScreenTriangle _triangle;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _topLeft, _topRight, _bottomLeft, _bottomRight, _disc, _radius, _aspect, _pixelAngle;
    private readonly EffectParameter? _glowColor, _glowLow, _glowHigh, _glowLobe, _bodyOpticalDepth;
    private readonly EffectTechnique _skyTechnique, _discTechnique;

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
        _bodyOpticalDepth = p["BodyOpticalDepthTexture"];
        _skyTechnique = skyEffect.Techniques["Sky"];
        _discTechnique = skyEffect.Techniques["SunDisc"];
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
        _effect.CurrentTechnique = _skyTechnique;
        _triangle.Draw(_effect);
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// Adds the solar disc to the bound HDR colour target where the opaque depth buffer still holds the far plane (the
    /// scene's depth buffer must be attached), times the clouds' transmittance from <paramref name="bodyOpticalDepth"/>
    /// (<see cref="IVolumetricRenderer.BodyOpticalDepth"/>). Call after <see cref="Draw"/> in the same frame (it reuses its
    /// view rays).
    /// </summary>
    public void DrawSunDisc(RenderContext ctx, Texture2D bodyOpticalDepth)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.SunDiscRadiance == Vector3.Zero)
            return;
        _bodyOpticalDepth?.SetValue(bodyOpticalDepth);
        _device.BlendState = BlendState.Additive;
        _device.DepthStencilState = DepthStencilState.DepthRead;
        _device.RasterizerState = RasterizerState.CullNone;
        _effect.CurrentTechnique = _discTechnique;
        _triangle.Draw(_effect);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }
}
