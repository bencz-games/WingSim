using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Models;

/// <summary>Immutable, GPU-resident model loaded from glTF. Shared by every instance of the aircraft.</summary>
public sealed class ModelData : IDisposable
{
    public required IReadOnlyList<ModelNode> Nodes { get; init; }
    public required IReadOnlyList<ModelMesh> Meshes { get; init; }
    public required IReadOnlyList<ModelMaterial> Materials { get; init; }
    public required IReadOnlyList<ModelSkin> Skins { get; init; }

    /// <summary>Node indices sorted so that every parent precedes its children.</summary>
    public required int[] TraversalOrder { get; init; }

    public required BoundingBox Bounds { get; init; }

    public int FindNode(string name)
    {
        for (int i = 0; i < Nodes.Count; i++)
        {
            if (string.Equals(Nodes[i].Name, name, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

    public void Dispose()
    {
        foreach (var mesh in Meshes)
        {
            foreach (var p in mesh.Primitives)
            {
                p.Vertices.Dispose();
                p.Indices.Dispose();
            }
        }
    }
}

public sealed class ModelNode
{
    public required string Name { get; init; }
    public required int Parent { get; init; }

    /// <summary>Rest local transform (row-vector convention, as MonoGame).</summary>
    public required Matrix RestLocal { get; init; }

    public int Mesh { get; init; } = -1;
    public int Skin { get; init; } = -1;
}

public sealed class ModelMesh
{
    public required string Name { get; init; }
    public required IReadOnlyList<ModelPrimitive> Primitives { get; init; }
}

public sealed class ModelPrimitive
{
    public required VertexBuffer Vertices { get; init; }
    public required IndexBuffer Indices { get; init; }
    public required int PrimitiveCount { get; init; }
    public required int Material { get; init; }
    public required bool Skinned { get; init; }
}

public sealed class ModelMaterial
{
    public required string Name { get; init; }
    public Vector4 BaseColor { get; init; } = Vector4.One;
    public float Metallic { get; init; }
    public float Roughness { get; init; } = 0.5f;
    public Vector3 Emissive { get; init; }
    public bool AlphaBlend { get; init; }
    public bool DoubleSided { get; init; }
}

public sealed class ModelSkin
{
    public required int[] Joints { get; init; }
    public required Matrix[] InverseBindMatrices { get; init; }
}
