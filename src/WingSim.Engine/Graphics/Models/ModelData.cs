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

    /// <summary>
    /// Batched rigid primitives (opaque and alpha-tested): one draw per material and part, node transforms from the part's
    /// palette (<see cref="ModelBatch"/>). Their nodes' primitives are not in <see cref="OpaqueDraws"/>.
    /// </summary>
    public ModelBatch[] OpaqueBatches { get; init; } = [];

    /// <summary>Batched alpha-blended primitives (glass pass).</summary>
    public ModelBatch[] TransparentBatches { get; init; } = [];

    /// <summary>
    /// The glTF parts the model was composed from (research 14 E1 §3.1): node ranges, visibility rule, rest bounds. A model
    /// loaded from one glb has one part.
    /// </summary>
    public IReadOnlyList<ModelPart> Parts { get; init; } = [];

    /// <summary>Index of the part that owns <paramref name="node"/>.</summary>
    public int PartOf(int node)
    {
        for (int p = 0; p < Parts.Count; p++)
        {
            if (node >= Parts[p].FirstNode && node < Parts[p].FirstNode + Parts[p].NodeCount)
                return p;
        }
        return 0;
    }

    /// <summary>Index of the node named <paramref name="name"/> inside part <paramref name="part"/>, or −1.</summary>
    public int FindNode(string name, int part)
    {
        if (part < 0 || part >= Parts.Count)
            return FindNode(name);
        var p = Parts[part];
        for (int i = p.FirstNode; i < p.FirstNode + p.NodeCount; i++)
        {
            if (string.Equals(Nodes[i].Name, name, StringComparison.Ordinal))
                return i;
        }
        return -1;
    }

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
        foreach (var b in OpaqueBatches.Concat(TransparentBatches))
        {
            b.Vertices.Dispose();
            b.Indices.Dispose();
        }
        foreach (var texture in Textures)
            texture.Dispose();
    }
}

/// <summary>
/// Every rigid primitive of one material in one part's batched nodes, in one vertex and index buffer: vertices in their
/// node's space with the node's palette index (<see cref="VertexModelBatched"/>). Drawn with the part's palette of node
/// transforms, so a cockpit's 800 switches cost one draw per material.
/// </summary>
public sealed class ModelBatch
{
    public required VertexBuffer Vertices { get; init; }
    public required IndexBuffer Indices { get; init; }
    public required int PrimitiveCount { get; init; }
    public required int Material { get; init; }

    /// <summary>The part this batch belongs to (<see cref="ModelData.Parts"/>).</summary>
    public required int Part { get; init; }

    /// <summary>Model node of palette entry 0 (palette entry i = node <c>FirstNode + i</c>).</summary>
    public required int FirstNode { get; init; }

    /// <summary>Palette length (the part's node count).</summary>
    public required int NodeCount { get; init; }
}

/// <summary>A glTF part of a composed model (<see cref="ModelData.Parts"/>).</summary>
public sealed class ModelPart
{
    public required string Id { get; init; }
    public required int FirstNode { get; init; }
    public required int NodeCount { get; init; }

    /// <summary>Drawn only with the camera within this distance (m) of <see cref="RestBounds"/>; null = always.</summary>
    public double? CameraWithin { get; init; }

    /// <summary>Drawn only with the camera farther than this (m) from <see cref="RestBounds"/> (a far LOD); null = no near limit.</summary>
    public double? CameraBeyond { get; init; }

    /// <summary>
    /// Surfaces inside the pressure hull (the package's <c>interior</c>): the local lights outside do not reach them through
    /// the skin; they receive only the lamps with a shadow map (Shading.hlsli, AddLocalLights).
    /// </summary>
    public bool Interior { get; init; }

    /// <summary>Model-space bounds of the part at rest.</summary>
    public BoundingBox RestBounds { get; init; }

    /// <summary>GPU memory of the part's textures with their mips, bytes (load report, research 14 E1 §3.3).</summary>
    public long TextureBytes { get; init; }

    /// <summary>GPU memory of the part's vertex and index buffers, bytes.</summary>
    public long BufferBytes { get; init; }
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
