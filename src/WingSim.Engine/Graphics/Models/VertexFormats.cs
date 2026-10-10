using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Models;

/// <summary>Untextured position + normal: procedural geometry (ground, runway) drawn with the <c>Flat</c> technique.</summary>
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

/// <summary>
/// Rigid glTF vertex: position, normal, tangent (w = bitangent sign) and two UV sets, so every material
/// slot can pick its <c>texCoord</c> and normal maps have a tangent frame. 56 bytes.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct VertexModel(Vector3 position, Vector3 normal, Vector4 tangent, Vector2 uv0, Vector2 uv1) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(24, VertexElementFormat.Vector4, VertexElementUsage.Tangent, 0),
        new VertexElement(40, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(48, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1));

    public Vector3 Position { get; } = position;
    public Vector3 Normal { get; } = normal;
    public Vector4 Tangent { get; } = tangent;
    public Vector2 TexCoord0 { get; } = uv0;
    public Vector2 TexCoord1 { get; } = uv1;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}

/// <summary>Skinned glTF vertex: <see cref="VertexModel"/> plus four joint indices and weights. 88 bytes.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public readonly struct VertexModelSkinned(Vector3 position, Vector3 normal, Vector4 tangent, Vector2 uv0, Vector2 uv1, Vector4 indices, Vector4 weights) : IVertexType
{
    public static readonly VertexDeclaration Declaration = new(
        new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
        new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
        new VertexElement(24, VertexElementFormat.Vector4, VertexElementUsage.Tangent, 0),
        new VertexElement(40, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 0),
        new VertexElement(48, VertexElementFormat.Vector2, VertexElementUsage.TextureCoordinate, 1),
        new VertexElement(56, VertexElementFormat.Vector4, VertexElementUsage.BlendIndices, 0),
        new VertexElement(72, VertexElementFormat.Vector4, VertexElementUsage.BlendWeight, 0));

    public Vector3 Position { get; } = position;
    public Vector3 Normal { get; } = normal;
    public Vector4 Tangent { get; } = tangent;
    public Vector2 TexCoord0 { get; } = uv0;
    public Vector2 TexCoord1 { get; } = uv1;
    public Vector4 Indices { get; } = indices;
    public Vector4 Weights { get; } = weights;

    VertexDeclaration IVertexType.VertexDeclaration => Declaration;
}
