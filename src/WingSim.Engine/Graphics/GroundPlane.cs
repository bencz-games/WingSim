using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Engine.Graphics;

/// <summary>Flat apron used by the model viewer until the terrain system is in place.</summary>
public sealed class GroundPlane : IDisposable
{
    private readonly VertexBuffer _vertices;
    private readonly IndexBuffer _indices;
    private readonly ModelMaterial _material = new()
    {
        Name = "ground",
        BaseColor = new Vector4(0.10f, 0.13f, 0.065f, 1f), // grass and fields until terrain imagery exists
        Roughness = 0.9f,
    };

    public GroundPlane(GraphicsDevice device, float halfSize = 2_000f)
    {
        var v = new[]
        {
            new VertexPositionNormalPacked(new Vector3(-halfSize, 0, -halfSize), Vector3.Up),
            new VertexPositionNormalPacked(new Vector3(halfSize, 0, -halfSize), Vector3.Up),
            new VertexPositionNormalPacked(new Vector3(halfSize, 0, halfSize), Vector3.Up),
            new VertexPositionNormalPacked(new Vector3(-halfSize, 0, halfSize), Vector3.Up),
        };
        _vertices = new VertexBuffer(device, VertexPositionNormalPacked.Declaration, 4, BufferUsage.WriteOnly);
        _vertices.SetData(v);
        _indices = new IndexBuffer(device, IndexElementSize.SixteenBits, 6, BufferUsage.WriteOnly);
        _indices.SetData(new ushort[] { 0, 1, 2, 0, 2, 3 });
    }

    /// <summary>Draws the plane at <paramref name="relativeOrigin"/> (camera-relative position of its centre).</summary>
    public void Draw(ModelRenderer renderer, Vector3 relativeOrigin) =>
        renderer.DrawPrimitive(_vertices, _indices, 2, Matrix.CreateTranslation(relativeOrigin), _material);

    public void Dispose()
    {
        _vertices.Dispose();
        _indices.Dispose();
    }
}
