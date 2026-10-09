using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Models;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct VertexPositionNormalPacked(Vector3 position, Vector3 normal) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0));

    public Vector3 Position { get; } = position;
    public Vector3 Normal { get; } = normal;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct VertexSkinned(Vector3 position, Vector3 normal, Vector4 indices, Vector4 weights) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(24, VertexElementFormat.Vector4, VertexElementUsage.BlendIndices, 0),
        new VertexElement(40, VertexElementFormat.Vector4, VertexElementUsage.BlendWeight, 0));

    public Vector3 Position { get; } = position;
    public Vector3 Normal { get; } = normal;
    public Vector4 Indices { get; } = indices;
    public Vector4 Weights { get; } = weights;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}
