using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Post;

/// <summary>
/// One oversized triangle covering the viewport (no diagonal seam, no overdraw), UV (0,0) top-left to
/// (1,1) bottom-right. Used by every full-screen pass.
/// </summary>
public sealed class FullScreenTriangle : IDisposable
{
    private readonly GraphicsDevice _device;
    private readonly VertexBuffer _vertices;

    public FullScreenTriangle(GraphicsDevice device)
    {
        _device = device;
        _vertices = new VertexBuffer(device, VertexPositionTexture.VertexDeclaration, 3, BufferUsage.WriteOnly);
        _vertices.SetData(new VertexPositionTexture[]
        {
            new(new Vector3(-1, 1, 0), new Vector2(0, 0)),
            new(new Vector3(3, 1, 0), new Vector2(2, 0)),
            new(new Vector3(-1, -3, 0), new Vector2(0, 2)),
        });
    }

    /// <summary>Draws the triangle with every pass of the effect's current technique.</summary>
    public void Draw(Effect effect)
    {
        _device.SetVertexBuffer(_vertices);
        foreach (var pass in effect.CurrentTechnique.Passes)
        {
            pass.Apply();
            _device.DrawPrimitives(PrimitiveType.TriangleList, 0, 1);
        }
    }

    public void Dispose() => _vertices.Dispose();
}
