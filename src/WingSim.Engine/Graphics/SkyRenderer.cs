using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics;

/// <summary>Full-screen analytic sky. Drawn first, no depth writes; view rays from frustum corners.</summary>
public sealed class SkyRenderer
{
    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly VertexPositionTexture[] _triangle =
    [
        // One oversized triangle covering the screen; UV (0,0) = top-left, (1,1) = bottom-right.
        new(new Vector3(-1, 1, 0), new Vector2(0, 0)),
        new(new Vector3(3, 1, 0), new Vector2(2, 0)),
        new(new Vector3(-1, -3, 0), new Vector2(0, 2)),
    ];

    public SkyRenderer(GraphicsDevice device, Effect skyEffect)
    {
        _device = device;
        _effect = skyEffect;
    }

    public void Draw(RenderContext ctx)
    {
        float ty = MathF.Tan(ctx.FieldOfView * 0.5f);
        float tx = ty * ctx.AspectRatio;
        var cameraToWorld = Matrix.Transpose(ctx.View); // rotation-only view: inverse == transpose
        Vector3 Corner(float x, float y) => Vector3.TransformNormal(new Vector3(x * tx, y * ty, -1f), cameraToWorld);

        var p = _effect.Parameters;
        p["CornerTopLeft"].SetValue(Corner(-1, 1));
        p["CornerTopRight"].SetValue(Corner(1, 1));
        p["CornerBottomLeft"].SetValue(Corner(-1, -1));
        p["CornerBottomRight"].SetValue(Corner(1, -1));
        p["SunDirection"].SetValue(ctx.SunDirection);
        p["SunColor"].SetValue(ctx.SunColor);
        p["Exposure"].SetValue(ctx.Exposure);
        p["SkyLutTexture"].SetValue(ctx.SkyLut);
        p["NightFactor"].SetValue(ctx.NightFactor);

        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        foreach (var pass in _effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawUserPrimitives(PrimitiveType.TriangleList, _triangle, 0, 1);
        }
        _device.DepthStencilState = DepthStencilState.Default;
    }
}
