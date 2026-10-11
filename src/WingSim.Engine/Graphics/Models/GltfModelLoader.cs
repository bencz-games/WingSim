using System.Collections.Concurrent;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharpGLTF.Schema2;
using XnaMatrix = Microsoft.Xna.Framework.Matrix;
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
    /// work stays on the worker while the uploads go through in batches instead of one marshalled GL call per
    /// frame (MonoGame's fallback when GL is touched from another thread).
    /// </summary>
    public Action<Action>? RunOnGraphicsThread { get; init; }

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
        var root = ModelRoot.Load(path);

        var descriptions = root.LogicalMaterials.Select(GltfMaterialReader.Read).ToList();
        ApplyOverrides(path, descriptions);

        var textures = LoadTextures(device, root, descriptions, options.RunOnGraphicsThread);
        var materials = descriptions.Select(d => ToMaterial(d, textures, options)).ToList();
        int defaultMaterial = -1;

        var nodes = root.LogicalNodes.Select(n => new ModelNode
        {
            Name = n.Name ?? $"node{n.LogicalIndex}",
            Parent = n.VisualParent?.LogicalIndex ?? -1,
            RestLocal = ToXna(n.LocalMatrix),
            Mesh = n.Mesh?.LogicalIndex ?? -1,
            Skin = n.Skin?.LogicalIndex ?? -1,
        }).ToList();

        var skins = root.LogicalSkins.Select(s =>
        {
            var joints = new int[s.JointsCount];
            var ibm = new XnaMatrix[s.JointsCount];
            for (int j = 0; j < s.JointsCount; j++)
            {
                var (joint, inverseBind) = s.GetJoint(j);
                joints[j] = joint.LogicalIndex;
                ibm[j] = ToXna(inverseBind);
            }
            return new ModelSkin { Joints = joints, InverseBindMatrices = ibm };
        }).ToList();

        // Rest pose in model space: needed to place every vertex correctly for the model bounds
        // (node transforms for rigid meshes, bind-pose skinning for skinned ones).
        var order = ParentFirstOrder(nodes);
        var restWorld = new XnaMatrix[nodes.Count];
        foreach (int i in order)
            restWorld[i] = nodes[i].Parent >= 0 ? nodes[i].RestLocal * restWorld[nodes[i].Parent] : nodes[i].RestLocal;
        var restPalettes = skins.Select(s => s.Joints.Select((j, k) => s.InverseBindMatrices[k] * restWorld[j]).ToArray()).ToList();

        var bounds = new BoundsAccumulator();
        var meshes = new List<ModelMesh>();
        foreach (var mesh in root.LogicalMeshes)
        {
            int owner = nodes.FindIndex(n => n.Mesh == mesh.LogicalIndex);
            var placement = new VertexPlacement(
                owner >= 0 ? restWorld[owner] : XnaMatrix.Identity,
                owner >= 0 && nodes[owner].Skin >= 0 ? restPalettes[nodes[owner].Skin] : null);
            var prims = new List<ModelPrimitive>();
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
                var geometry = GltfGeometryReader.Read(p, normalTexCoord);
                prims.Add(BuildPrimitive(device, geometry, material, placement, bounds, options.RunOnGraphicsThread));
            }
            meshes.Add(new ModelMesh { Name = mesh.Name ?? $"mesh{mesh.LogicalIndex}", Primitives = prims });
        }

        var (opaque, transparent) = BuildDrawLists(nodes, meshes, materials);
        return new ModelData
        {
            Nodes = nodes,
            Meshes = meshes,
            Materials = materials,
            Skins = skins,
            TraversalOrder = order,
            Bounds = new BoundingBox(bounds.Min, bounds.Max),
            Textures = textures.Values.Distinct().ToList(),
            OpaqueDraws = opaque,
            TransparentDraws = transparent,
        };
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
    /// only — then uploads them on the calling (GL) thread. A source used both as colour and as data is
    /// built twice, because its mips are filtered differently.
    /// </summary>
    private static Dictionary<(TextureSource Source, TextureKind Kind), Texture2D> LoadTextures(GraphicsDevice device, ModelRoot root, List<MaterialDescription> materials,
        Action<Action>? gpu)
    {
        var wanted = materials.SelectMany(m => m.Textures()).Select(t => (t.Source, t.Kind)).Distinct().ToList();
        var chains = new ConcurrentDictionary<(TextureSource, TextureKind), MipLevel[]>();
        Parallel.ForEach(wanted, key =>
        {
            try
            {
                var top = TextureComposer.Compose(key.Source, i => root.LogicalImages[i].Content.Content.ToArray());
                chains[key] = MipChainBuilder.Build(top, key.Kind);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or IOException or InvalidDataException)
            {
                Console.WriteLine($"Texture '{key.Source}' could not be loaded: {ex.Message}");
            }
        });

        var textures = new Dictionary<(TextureSource, TextureKind), Texture2D>();
        foreach (var key in wanted)
        {
            if (!chains.TryGetValue(key, out var levels))
                continue;
            Texture2D texture = null!;
            void Upload()
            {
                texture = new Texture2D(device, levels[0].Width, levels[0].Height, mipmap: true, SurfaceFormat.Color)
                {
                    Name = $"{key.Source} ({key.Kind})",
                };
                for (int level = 0; level < levels.Length && level < texture.LevelCount; level++)
                    texture.SetData(level, null, levels[level].Rgba, 0, levels[level].Rgba.Length);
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

    private static ModelPrimitive BuildPrimitive(GraphicsDevice device, PrimitiveGeometry g, int material, VertexPlacement placement, BoundsAccumulator bounds,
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
                bounds.Add(XnaVector3.Transform(pos, placement.World));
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

    /// <summary>Every (node, primitive) pair, split into opaque and blended lists and sorted by material.</summary>
    private static (ModelDrawItem[] Opaque, ModelDrawItem[] Transparent) BuildDrawLists(List<ModelNode> nodes, List<ModelMesh> meshes, List<ModelMaterial> materials)
    {
        var opaque = new List<ModelDrawItem>();
        var transparent = new List<ModelDrawItem>();
        for (int n = 0; n < nodes.Count; n++)
        {
            if (nodes[n].Mesh < 0)
                continue;
            foreach (var prim in meshes[nodes[n].Mesh].Primitives)
                (materials[prim.Material].AlphaBlend ? transparent : opaque).Add(new ModelDrawItem(n, prim));
        }
        // Stable sort: within a material the node order (parents first in the file) is kept.
        return (opaque.OrderBy(d => d.Primitive.Material).ToArray(), transparent.OrderBy(d => d.Primitive.Material).ToArray());
    }

    private static int[] ParentFirstOrder(List<ModelNode> nodes)
    {
        var order = new List<int>(nodes.Count);
        var visited = new bool[nodes.Count];
        void Visit(int i)
        {
            if (visited[i])
                return;
            if (nodes[i].Parent >= 0)
                Visit(nodes[i].Parent);
            visited[i] = true;
            order.Add(i);
        }
        for (int i = 0; i < nodes.Count; i++)
            Visit(i);
        return order.ToArray();
    }

    /// <summary>Where a mesh's vertices end up in model space at rest.</summary>
    private readonly record struct VertexPlacement(XnaMatrix World, XnaMatrix[]? Palette)
    {
        public XnaVector3 Skinned(XnaVector3 p, XnaVector4 joints, XnaVector4 weights)
        {
            if (Palette is null)
                return XnaVector3.Transform(p, World);
            return XnaVector3.Transform(p, Palette[(int)joints.X]) * weights.X
                   + XnaVector3.Transform(p, Palette[(int)joints.Y]) * weights.Y
                   + XnaVector3.Transform(p, Palette[(int)joints.Z]) * weights.Z
                   + XnaVector3.Transform(p, Palette[(int)joints.W]) * weights.W;
        }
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

    private static XnaMatrix ToXna(System.Numerics.Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44);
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
