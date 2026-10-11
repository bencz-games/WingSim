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

    /// <summary>GPU textures decoded from the file (shared by the materials that reference them).</summary>
    public IReadOnlyList<Texture2D> Textures { get; init; } = [];

    /// <summary>
    /// Opaque and alpha-tested draws (node, primitive), sorted by material so consecutive draws share
    /// textures, factors and rasterizer state.
    /// </summary>
    public required ModelDrawItem[] OpaqueDraws { get; init; }

    /// <summary>Alpha-blended draws (glass pass), sorted by material.</summary>
    public required ModelDrawItem[] TransparentDraws { get; init; }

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
        foreach (var texture in Textures)
            texture.Dispose();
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

/// <summary>A node's primitive in a model's draw list.</summary>
public readonly record struct ModelDrawItem(int Node, ModelPrimitive Primitive);

/// <summary>
/// glTF 2.0 metallic-roughness material ready for <c>Model.fx</c>: factors in shader units and the GPU
/// textures with their sampler and UV set. Slots left null sample neutral 1×1 textures, so untextured
/// materials (procedural ground, the factor-only 737) shade exactly from their factors.
/// </summary>
public sealed class ModelMaterial
{
    public required string Name { get; init; }

    /// <summary>Linear base colour factor (RGB) and opacity (A).</summary>
    public Vector4 BaseColor { get; init; } = Vector4.One;
    public float Metallic { get; init; }
    public float Roughness { get; init; } = 0.5f;

    /// <summary>Emitted luminance, cd/m² (factor × strength × the loader's emissive scale).</summary>
    public Vector3 Emissive { get; init; }
    public MaterialAlphaMode AlphaMode { get; init; }
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool AlphaBlend => AlphaMode == MaterialAlphaMode.Blend;
    public bool DoubleSided { get; init; }

    /// <summary>
    /// Light this material is the lens of (glTF extras <c>wingsim_light</c>). When a package light drives
    /// it, the light's level replaces the authored emissive (see ModelInstance.EmissiveAdditions).
    /// </summary>
    public string? LightKey { get; init; }
    public float NormalScale { get; init; } = 1f;
    public float OcclusionStrength { get; init; } = 1f;

    /// <summary>Clear-coat layer strength, 0–1 (KHR_materials_clearcoat clearcoatFactor; 0 = no coat).</summary>
    public float ClearCoat { get; init; }

    /// <summary>Perceptual roughness of the clear coat (KHR_materials_clearcoat clearcoatRoughnessFactor).</summary>
    public float ClearCoatRoughness { get; init; } = 0.03f;

    public MaterialTexture? BaseColorTexture { get; init; }

    /// <summary>G = roughness, B = metallic.</summary>
    public MaterialTexture? MetallicRoughnessTexture { get; init; }

    /// <summary>Tangent-space normal; alpha holds the mip-level roughness widening (see <see cref="MipChainBuilder"/>).</summary>
    public MaterialTexture? NormalTexture { get; init; }

    /// <summary>R = ambient occlusion, applied to indirect light only.</summary>
    public MaterialTexture? OcclusionTexture { get; init; }
    public MaterialTexture? EmissiveTexture { get; init; }

    /// <summary>Height map (R, white = high) for parallax occlusion mapping.</summary>
    public MaterialTexture? HeightTexture { get; init; }

    /// <summary>Parallax relief depth in UV units; 0 disables parallax.</summary>
    public float ParallaxScale { get; init; }
    public int ParallaxSteps { get; init; } = 12;

    /// <summary>
    /// True when occlusion is the red channel of the metallic-roughness texture read with the same UVs
    /// (ORM packing): the shader then takes it from that sample instead of sampling again.
    /// </summary>
    public bool OcclusionInMetallicRoughness =>
        OcclusionTexture is { } o && MetallicRoughnessTexture is { } mr && ReferenceEquals(o.Texture, mr.Texture)
        && o.TexCoord == mr.TexCoord && o.TransformU == mr.TransformU && o.TransformV == mr.TransformV;
}

/// <summary>
/// A bound texture: the image, how it is sampled (wrap, filtering), which UV set it reads and its
/// KHR_texture_transform as the rows of a 2×3 matrix (u' = dot(U, (u, v, 1)), v' = dot(V, (u, v, 1))).
/// </summary>
public sealed record MaterialTexture(Texture2D Texture, SamplerState Sampler, int TexCoord)
{
    public Vector3 TransformU { get; init; } = Vector3.UnitX;
    public Vector3 TransformV { get; init; } = Vector3.UnitY;
}

public sealed class ModelSkin
{
    public required int[] Joints { get; init; }
    public required Matrix[] InverseBindMatrices { get; init; }
}
