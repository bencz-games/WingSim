using System.Collections.Concurrent;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharpGLTF.Schema2;
using WingSim.Core.Diagnostics;
using XnaVector2 = Microsoft.Xna.Framework.Vector2;
using XnaVector3 = Microsoft.Xna.Framework.Vector3;
using XnaVector4 = Microsoft.Xna.Framework.Vector4;

namespace WingSim.Engine.Graphics.Models;

/// <summary>Options for <see cref="GltfModelLoader.Load"/>.</summary>
public sealed record GltfLoadOptions
{
    /// <summary>
    /// Luminance, cd/m², of a glTF emissive value of 1 (factor × texture × KHR_materials_emissive_strength).
    /// glTF leaves emissive unitless; the HDR pipeline is photometric, so the loader fixes the scale. The
    /// default puts an emissive of 1 at the luminance of a backlit cabin window or an instrument display
    /// (a few hundred cd/m²): invisible against a sunlit fuselage (~10⁴ cd/m²), glowing at dusk and night.
    /// Use KHR_materials_emissive_strength in the asset for brighter emitters (landing lights, strobes).
    /// </summary>
    public float EmissiveLuminance { get; init; } = 500f;

    /// <summary>
    /// Runs a block of GPU work (one texture with its mips, one primitive's buffers) on the graphics thread and
    /// waits for it. Null runs it inline. A loader thread passes a budgeted main-thread queue here, so the CPU
    /// work stays on the worker while the uploads go through in batches on the render thread, the one that records
    /// the frame's command buffer (MonoGame would otherwise marshal each call onto it separately).
    /// </summary>
    public Action<Action>? RunOnGraphicsThread { get; init; }

    /// <summary>
    /// Batch the rigid primitives (<see cref="ModelBatch"/>): one vertex and index buffer per material for every
    /// non-skinned node, drawn with a palette of node transforms. Light-keyed lens materials stay per node (their glow is
    /// per node). Research 14 E1 §3.2: the flight deck's 800 moving controls in a few dozen draws.
    /// </summary>
    public bool Batch { get; init; }

    /// <summary>
    /// Block-compress the textures (BC1 opaque, BC3 with alpha and normal maps) after building their mips
    /// (<see cref="BlockCompressor"/>). Sizes that are not a multiple of 4 stay RGBA8.
    /// </summary>
    public bool CompressTextures { get; init; }

    public static GltfLoadOptions Default { get; } = new();
}

/// <summary>
/// Loads glTF 2.0 (.glb/.gltf) at runtime — no content pipeline — so packages keep their node names,
/// skins and extras and can be hot-reloaded. Supports triangles with positions, normals, tangents, two UV
/// sets and one skin influence set, and the full metallic-roughness material (baseColor, metallicRoughness,
/// normal, occlusion and emissive textures, alpha modes, double-sided, KHR_texture_transform,
/// KHR_materials_emissive_strength), plus the package's <c>materials.json</c> overrides next to the model
/// (loose textures by suffix, ORM packing, parallax height maps; see <see cref="MaterialOverrides"/>).
/// The GPU-independent work (material extraction, tangent generation, image decoding and mip chains) lives
/// in <see cref="GltfMaterialReader"/>, <see cref="GltfGeometryReader"/> and <see cref="MipChainBuilder"/>;
/// images are decoded and filtered in parallel, then uploaded once and shared by every material using them.
/// </summary>
public static class GltfModelLoader
{
    public static ModelData Load(GraphicsDevice device, string path, GltfLoadOptions? options = null)
    {
        options ??= GltfLoadOptions.Default;
        ModelRoot root;
        using (LoadProfile.Measure("model: glTF parse"))
            root = ModelRoot.Load(path);

        var descriptions = root.LogicalMaterials.Select(GltfMaterialReader.Read).ToList();
        ApplyOverrides(path, descriptions);

        var textures = LoadTextures(device, root, descriptions, options.RunOnGraphicsThread, options.CompressTextures);
        var materials = descriptions.Select(d => ToMaterial(d, textures, options)).ToList();
        // The rest: geometry read on the CPU, batches, vertex and index buffers (their uploads are also timed on their own).
        using var geometryPhase = LoadProfile.Measure("model: geometry and buffers");
        int defaultMaterial = -1;

        // Nodes, skins and the rest pose (model bounds: node transforms for rigid meshes, bind-pose skinning for
        // skinned ones, every instance of a mesh) come from the GPU-free rest pose the scale tests measure too.
        var pose = GltfRestPose.From(root);
        var nodes = pose.Nodes;
        var skins = pose.Skins;
        var order = pose.TraversalOrder;

        // Read every primitive on the CPU first: batching needs to know which nodes use each mesh.
        var geometry = new List<(PrimitiveGeometry Geometry, int Material)>[root.LogicalMeshes.Count];
        foreach (var mesh in root.LogicalMeshes)
        {
            var list = new List<(PrimitiveGeometry, int)>();
            foreach (var p in mesh.Primitives)
            {
                if (p.DrawPrimitiveType != SharpGLTF.Schema2.PrimitiveType.TRIANGLES)
                    continue;
                int material = p.Material?.LogicalIndex ?? -1;
                if (material < 0)
                {
                    // glTF: primitives without a material use the default (white, metallic 1, roughness 1).
                    if (defaultMaterial < 0)
                    {
                        defaultMaterial = materials.Count;
                        materials.Add(ToMaterial(MaterialDescription.Default, textures, options));
                        descriptions.Add(MaterialDescription.Default);
                    }
                    material = defaultMaterial;
                }
                int normalTexCoord = descriptions[material].NormalTexture?.TexCoord ?? -1;
                list.Add((GltfGeometryReader.Read(p, normalTexCoord), material));
            }
            geometry[mesh.LogicalIndex] = list;
        }

        // A primitive is batched on a rigid node unless its material is a light-driven lens (glow per node).
        bool Batchable(int node, int material, PrimitiveGeometry g) =>
            options.Batch && nodes[node].Skin < 0 && !g.Skinned && materials[material].LightKey is null;

        var bounds = new BoundsAccumulator();
        var meshes = new List<ModelMesh>();
        var gpuPrims = new ModelPrimitive?[root.LogicalMeshes.Count][];
        foreach (var mesh in root.LogicalMeshes)
        {
            var placements = pose.PlacementsOf(mesh.LogicalIndex);
            var users = Enumerable.Range(0, nodes.Count).Where(n => nodes[n].Mesh == mesh.LogicalIndex).ToList();
            var list = geometry[mesh.LogicalIndex];
            var prims = new List<ModelPrimitive>();
            gpuPrims[mesh.LogicalIndex] = new ModelPrimitive?[list.Count];
            for (int k = 0; k < list.Count; k++)
            {
                var (g, material) = list[k];
                if (users.Count > 0 && users.All(n => Batchable(n, material, g)))
                {
                    AddBounds(g, placements, bounds);
                    continue;
                }
                var prim = BuildPrimitive(device, g, material, placements, bounds, options.RunOnGraphicsThread);
                gpuPrims[mesh.LogicalIndex][k] = prim;
                prims.Add(prim);
            }
            meshes.Add(new ModelMesh { Name = mesh.Name ?? $"mesh{mesh.LogicalIndex}", Primitives = prims });
        }

        var (opaque, transparent) = BuildDrawLists(nodes, geometry, gpuPrims, materials, Batchable);
        var (opaqueBatches, transparentBatches) = options.Batch
            ? BuildBatches(device, nodes, geometry, materials, Batchable, options.RunOnGraphicsThread)
            : ([], []);
        var box = new BoundingBox(bounds.Min, bounds.Max);
        return new ModelData
        {
            Nodes = nodes,
            Meshes = meshes,
            Materials = materials,
            Skins = skins,
            TraversalOrder = order,
            Bounds = box,
            Textures = textures.Values.Distinct().ToList(),
            OpaqueDraws = opaque,
            TransparentDraws = transparent,
            OpaqueBatches = opaqueBatches,
            TransparentBatches = transparentBatches,
            Parts = [new ModelPart { Id = Path.GetFileNameWithoutExtension(path), FirstNode = 0, NodeCount = nodes.Count, RestBounds = box }],
        };
    }

    private static void AddBounds(PrimitiveGeometry g, VertexPlacement[] placements, BoundsAccumulator bounds)
    {
        for (int i = 0; i < g.VertexCount; i++)
        {
            var pos = ToXna(g.Positions[i]);
            foreach (var placement in placements)
                bounds.Add(placement.Rigid(pos));
        }
    }

    /// <summary>
    /// The batches: for each material, every batchable primitive of every node, with the node index (palette entry) and
    /// light ID per vertex. 32-bit indices; vertices stay in the node's space.
    /// </summary>
    private static (ModelBatch[] Opaque, ModelBatch[] Transparent) BuildBatches(GraphicsDevice device, IReadOnlyList<ModelNode> nodes,
        List<(PrimitiveGeometry Geometry, int Material)>[] geometry, List<ModelMaterial> materials, Func<int, int, PrimitiveGeometry, bool> batchable,
        Action<Action>? gpu)
    {
        var vertices = new Dictionary<int, List<VertexModelBatched>>();
        var indices = new Dictionary<int, List<int>>();
        for (int n = 0; n < nodes.Count; n++)
        {
            if (nodes[n].Mesh < 0)
                continue;
            foreach (var (g, material) in geometry[nodes[n].Mesh])
            {
                if (!batchable(n, material, g))
                    continue;
                if (!vertices.TryGetValue(material, out var vs))
                {
                    vs = [];
                    vertices[material] = vs;
                    indices[material] = [];
                }
                var ix = indices[material];
                int baseVertex = vs.Count;
                for (int i = 0; i < g.VertexCount; i++)
                {
                    float light = g.LightIds?[i] ?? 0f;
                    vs.Add(new VertexModelBatched(ToXna(g.Positions[i]), ToXna(g.Normals[i]), ToXna(g.Tangents[i]), ToXna(g.TexCoords0[i]),
                        ToXna(g.TexCoords1[i]), new XnaVector2(n, light)));
                }
                foreach (int i in g.Indices)
                    ix.Add(baseVertex + i);
            }
        }
        var opaque = new List<ModelBatch>();
        var transparent = new List<ModelBatch>();
        foreach (var (material, vs) in vertices.OrderBy(kv => kv.Key))
        {
            var data = vs.ToArray();
            var ix = indices[material].ToArray();
            var vb = Gpu(gpu, () =>
            {
                var b = new VertexBuffer(device, VertexModelBatched.Declaration, data.Length, BufferUsage.WriteOnly);
                b.SetData(data);
                return b;
            });
            var ib = Gpu(gpu, () =>
            {
                var b = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, ix.Length, BufferUsage.WriteOnly);
                b.SetData(ix);
                return b;
            });
            var batch = new ModelBatch { Vertices = vb, Indices = ib, PrimitiveCount = ix.Length / 3, Material = material, Part = 0, FirstNode = 0, NodeCount = nodes.Count };
            (materials[material].AlphaBlend ? transparent : opaque).Add(batch);
        }
        return (opaque.ToArray(), transparent.ToArray());
    }

    /// <summary>Applies <c>materials.json</c> next to the model (package overrides), if present.</summary>
    private static void ApplyOverrides(string path, List<MaterialDescription> descriptions)
    {
        var document = MaterialOverrides.LoadFor(path);
        if (document is null)
            return;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var name = Path.GetFileName(path);
        foreach (var (material, o) in document.Materials)
        {
            int index = descriptions.FindIndex(d => d.Name == material);
            if (index < 0)
            {
                Console.WriteLine($"{MaterialOverrides.FileName} ({name}): no material named '{material}'.");
                continue;
            }
            descriptions[index] = MaterialOverrides.Apply(descriptions[index], o, directory,
                msg => Console.WriteLine($"{MaterialOverrides.FileName} ({name}), '{material}': {msg}"));
        }
    }

    /// <summary>
    /// Composes, decodes and mip-filters every (source, kind) the materials reference — in parallel, CPU
    /// only — then uploads them on the calling (render) thread. A source used both as colour and as data is
    /// built twice, because its mips are filtered differently.
    /// </summary>
    private static Dictionary<(TextureSource Source, TextureKind Kind), Texture2D> LoadTextures(GraphicsDevice device, ModelRoot root, List<MaterialDescription> materials,
        Action<Action>? gpu, bool compress)
    {
        var wanted = materials.SelectMany(m => m.Textures()).Select(t => (t.Source, t.Kind)).Distinct().ToList();
        var chains = new ConcurrentDictionary<(TextureSource, TextureKind), (MipLevel[] Levels, byte[][]? Blocks, bool Alpha)>();
        Parallel.ForEach(wanted, key =>
        {
            try
            {
                MipLevel top;
                using (LoadProfile.Measure("model: texture decode"))
                    top = TextureComposer.Compose(key.Source, i => root.LogicalImages[i].Content.Content.ToArray());
                MipLevel[] levels;
                using (LoadProfile.Measure("model: texture mipmaps"))
                    levels = MipChainBuilder.Build(top, key.Kind);
                byte[][]? blocks = null;
                // Normal maps keep their mip variance in alpha (BC3); colour and data maps are BC1 unless they have alpha.
                bool alpha = key.Kind == TextureKind.Normal || BlockCompressor.HasAlpha(top.Rgba);
                if (compress && BlockCompressor.Supports(top.Width, top.Height))
                {
                    using (LoadProfile.Measure("model: texture BC compression"))
                        blocks = levels.Select(l => BlockCompressor.Encode(l, alpha)).ToArray();
                }
                chains[key] = (levels, blocks, alpha);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or IOException or InvalidDataException)
            {
                Console.WriteLine($"Texture '{key.Source}' could not be loaded: {ex.Message}");
            }
        });

        var textures = new Dictionary<(TextureSource, TextureKind), Texture2D>();
        foreach (var key in wanted)
        {
            if (!chains.TryGetValue(key, out var chain))
                continue;
            var levels = chain.Levels;
            Texture2D texture = null!;
            void Upload()
            {
                var format = chain.Blocks is null ? SurfaceFormat.Color : chain.Alpha ? SurfaceFormat.Dxt5 : SurfaceFormat.Dxt1;
                texture = new Texture2D(device, levels[0].Width, levels[0].Height, mipmap: true, format)
                {
                    Name = $"{key.Source} ({key.Kind})",
                };
                for (int level = 0; level < levels.Length && level < texture.LevelCount; level++)
                {
                    var data = chain.Blocks is { } b ? b[level] : levels[level].Rgba;
                    texture.SetData(level, null, data, 0, data.Length);
                }
            }
            if (gpu is null) Upload(); else gpu(Upload);
            textures[key] = texture;
        }
        return textures;
    }

    private static ModelMaterial ToMaterial(MaterialDescription d, Dictionary<(TextureSource, TextureKind), Texture2D> textures, GltfLoadOptions options)
    {
        MaterialTexture? Bind(TextureReference? reference)
        {
            if (reference is not { } r || !textures.TryGetValue((r.Source, r.Kind), out var texture))
                return null;
            var (u, v) = r.Transform.Rows();
            return new MaterialTexture(texture, MaterialSamplers.Get(r.WrapU, r.WrapV, r.Nearest), Math.Clamp(r.TexCoord, 0, 1))
            {
                TransformU = new XnaVector3(u.X, u.Y, u.Z),
                TransformV = new XnaVector3(v.X, v.Y, v.Z),
            };
        }

        var emissive = d.EmissiveFactor * options.EmissiveLuminance;
        var height = Bind(d.HeightTexture);
        return new ModelMaterial
        {
            Name = d.Name,
            BaseColor = new XnaVector4(d.BaseColorFactor.X, d.BaseColorFactor.Y, d.BaseColorFactor.Z, d.BaseColorFactor.W),
            Metallic = d.MetallicFactor,
            Roughness = d.RoughnessFactor,
            Emissive = new XnaVector3(emissive.X, emissive.Y, emissive.Z),
            AlphaMode = d.AlphaMode,
            AlphaCutoff = d.AlphaCutoff,
            DoubleSided = d.DoubleSided,
            NormalScale = d.NormalScale,
            OcclusionStrength = d.OcclusionStrength,
            ClearCoat = Math.Clamp(d.ClearCoatFactor, 0f, 1f),
            ClearCoatRoughness = Math.Clamp(d.ClearCoatRoughness, 0f, 1f),
            BaseColorTexture = Bind(d.BaseColorTexture),
            MetallicRoughnessTexture = Bind(d.MetallicRoughnessTexture),
            NormalTexture = Bind(d.NormalTexture),
            OcclusionTexture = Bind(d.OcclusionTexture),
            EmissiveTexture = Bind(d.EmissiveTexture),
            HeightTexture = height,
            ParallaxScale = height is null ? 0f : d.ParallaxScale,
            ParallaxSteps = d.ParallaxSteps,
            LightKey = d.LightKey,
        };
    }

    private static ModelPrimitive BuildPrimitive(GraphicsDevice device, PrimitiveGeometry g, int material, VertexPlacement[] placements, BoundsAccumulator bounds,
        Action<Action>? gpu)
    {
        int count = g.VertexCount;
        VertexBuffer vb;
        if (g.Skinned)
        {
            var data = new VertexModelSkinned[count];
            for (int i = 0; i < count; i++)
            {
                var pos = ToXna(g.Positions[i]);
                var j = ToXna(g.Joints![i]);
                var w = ToXna(g.Weights![i]);
                foreach (var placement in placements)
                    bounds.Add(placement.Skinned(pos, j, w));
                data[i] = new VertexModelSkinned(pos, ToXna(g.Normals[i]), ToXna(g.Tangents[i]), ToXna(g.TexCoords0[i]), ToXna(g.TexCoords1[i]), j, w);
            }
            vb = Gpu(gpu, () =>
            {
                var b = new VertexBuffer(device, VertexModelSkinned.Declaration, count, BufferUsage.WriteOnly);
                b.SetData(data);
                return b;
            });
        }
        else
        {
            var data = new VertexModel[count];
            for (int i = 0; i < count; i++)
            {
                var pos = ToXna(g.Positions[i]);
                foreach (var placement in placements)
                    bounds.Add(placement.Rigid(pos));
                data[i] = new VertexModel(pos, ToXna(g.Normals[i]), ToXna(g.Tangents[i]), ToXna(g.TexCoords0[i]), ToXna(g.TexCoords1[i]));
            }
            vb = Gpu(gpu, () =>
            {
                var b = new VertexBuffer(device, VertexModel.Declaration, count, BufferUsage.WriteOnly);
                b.SetData(data);
                return b;
            });
        }

        var indices = g.Indices;
        IndexBuffer ib;
        if (count <= ushort.MaxValue)
        {
            var idx = new ushort[indices.Length];
            for (int i = 0; i < idx.Length; i++)
                idx[i] = (ushort)indices[i];
            ib = Gpu(gpu, () =>
            {
                var b = new IndexBuffer(device, IndexElementSize.SixteenBits, idx.Length, BufferUsage.WriteOnly);
                b.SetData(idx);
                return b;
            });
        }
        else
        {
            ib = Gpu(gpu, () =>
            {
                var b = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, indices.Length, BufferUsage.WriteOnly);
                b.SetData(indices);
                return b;
            });
        }

        return new ModelPrimitive
        {
            Vertices = vb,
            Indices = ib,
            PrimitiveCount = indices.Length / 3,
            Material = material,
            Skinned = g.Skinned,
        };
    }

    /// <summary>Creates a GPU resource on the graphics thread (inline without a hook).</summary>
    private static T Gpu<T>(Action<Action>? gpu, Func<T> create)
    {
        if (gpu is null)
            return create();
        T result = default!;
        gpu(() => result = create());
        return result;
    }

    /// <summary>
    /// Every (node, primitive) pair drawn on its own (not batched), split into opaque and blended lists and sorted by
    /// material.
    /// </summary>
    private static (ModelDrawItem[] Opaque, ModelDrawItem[] Transparent) BuildDrawLists(IReadOnlyList<ModelNode> nodes,
        List<(PrimitiveGeometry Geometry, int Material)>[] geometry, ModelPrimitive?[][] gpuPrims, List<ModelMaterial> materials,
        Func<int, int, PrimitiveGeometry, bool> batchable)
    {
        var opaque = new List<ModelDrawItem>();
        var transparent = new List<ModelDrawItem>();
        for (int n = 0; n < nodes.Count; n++)
        {
            int mesh = nodes[n].Mesh;
            if (mesh < 0)
                continue;
            for (int k = 0; k < geometry[mesh].Count; k++)
            {
                var (g, material) = geometry[mesh][k];
                if (batchable(n, material, g) || gpuPrims[mesh][k] is not { } prim)
                    continue;
                (materials[prim.Material].AlphaBlend ? transparent : opaque).Add(new ModelDrawItem(n, prim));
            }
        }
        // Stable sort: within a material the node order (parents first in the file) is kept.
        return (opaque.OrderBy(d => d.Primitive.Material).ToArray(), transparent.OrderBy(d => d.Primitive.Material).ToArray());
    }

    private sealed class BoundsAccumulator
    {
        public XnaVector3 Min { get; private set; } = new(float.MaxValue);
        public XnaVector3 Max { get; private set; } = new(float.MinValue);

        public void Add(XnaVector3 p)
        {
            Min = XnaVector3.Min(Min, p);
            Max = XnaVector3.Max(Max, p);
        }
    }

    private static XnaVector2 ToXna(System.Numerics.Vector2 v) => new(v.X, v.Y);
    private static XnaVector3 ToXna(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static XnaVector4 ToXna(System.Numerics.Vector4 v) => new(v.X, v.Y, v.Z, v.W);
}

/// <summary>
/// Shared sampler states for material textures, one per (wrap U, wrap V, filter) combination. Minification
/// is anisotropic (16×) with trilinear mips: aircraft skins are seen at grazing angles, where isotropic
/// trilinear filtering smears panel lines and stencils.
/// </summary>
public static class MaterialSamplers
{
    public const int MaxAnisotropy = 16;
    private static readonly Dictionary<(TextureWrap, TextureWrap, bool), SamplerState> Cache = [];

    /// <summary>The default for untextured slots and procedural geometry.</summary>
    public static SamplerState Default => Get(TextureWrap.Repeat, TextureWrap.Repeat, false);

    public static SamplerState Get(TextureWrap u, TextureWrap v, bool nearest)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue((u, v, nearest), out var state))
            {
                state = new SamplerState
                {
                    Name = $"Material {u}/{v}{(nearest ? " point" : "")}",
                    AddressU = ToAddress(u),
                    AddressV = ToAddress(v),
                    Filter = nearest ? TextureFilter.PointMipLinear : TextureFilter.Anisotropic,
                    MaxAnisotropy = nearest ? 1 : MaxAnisotropy,
                };
                Cache[(u, v, nearest)] = state;
            }
            return state;
        }
    }

    private static TextureAddressMode ToAddress(TextureWrap wrap) => wrap switch
    {
        TextureWrap.ClampToEdge => TextureAddressMode.Clamp,
        TextureWrap.MirroredRepeat => TextureAddressMode.Mirror,
        _ => TextureAddressMode.Wrap,
    };
}
