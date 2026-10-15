using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Models;

/// <summary>A glTF part to compose (from the package's model manifest, <c>WingSim.Packages.Model</c>).</summary>
/// <param name="Id">Part identifier.</param>
/// <param name="Path">The part's glb.</param>
/// <param name="Attach">Root node of this part → node of an earlier part it rides (rest-relative).</param>
/// <param name="CameraWithin">Drawn only with the camera this close (m) to the part; null = always.</param>
/// <param name="Batch">Batch the part's rigid nodes (<see cref="GltfLoadOptions.Batch"/>).</param>
/// <param name="CameraBeyond">Drawn only with the camera farther than this (m) from the part (a far LOD); null = no near limit.</param>
/// <param name="Interior">Surfaces inside the pressure hull: only the local lights with a shadow map reach them.</param>
public sealed record ComposerPart(string Id, string Path, IReadOnlyDictionary<string, string> Attach, double? CameraWithin, bool Batch,
    double? CameraBeyond = null, bool Interior = false);

/// <summary>
/// Composes glTF parts into one <see cref="ModelData"/> (research 14 E1 §3.1): nodes, meshes, materials, skins,
/// textures, draw lists and batches concatenated with their indices offset, so everything downstream (instance, animator,
/// lights, renderer) sees one model with named parts (<see cref="ModelData.Parts"/>). Every part is modelled in the same
/// model space; an attached root keeps its modelled position and follows its target node's motion from the target's rest
/// pose (an engine on its wing bone): its new rest local is its rest world times the target's inverse rest world.
/// </summary>
public static class ModelComposer
{
    public static ModelData Compose(GraphicsDevice device, IReadOnlyList<ComposerPart> parts, GltfLoadOptions options)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(options);
        if (parts.Count == 1 && parts[0].Attach.Count == 0)
            return WithPartInfo(GltfModelLoader.Load(device, parts[0].Path, options with { Batch = parts[0].Batch }), parts[0]);

        var loaded = new List<ModelData>();
        try
        {
            foreach (var p in parts)
                loaded.Add(GltfModelLoader.Load(device, p.Path, options with { Batch = p.Batch }));
        }
        catch
        {
            foreach (var m in loaded)
                m.Dispose();
            throw;
        }

        var nodes = new List<ModelNode>();
        var meshes = new List<ModelMesh>();
        var materials = new List<ModelMaterial>();
        var skins = new List<ModelSkin>();
        var textures = new List<Texture2D>();
        var order = new List<int>();
        var opaque = new List<ModelDrawItem>();
        var transparent = new List<ModelDrawItem>();
        var opaqueBatches = new List<ModelBatch>();
        var transparentBatches = new List<ModelBatch>();
        var partInfo = new List<ModelPart>();
        var restWorld = new List<Matrix>();
        var bounds = new BoundingBox(new Vector3(float.MaxValue), new Vector3(float.MinValue));

        for (int pi = 0; pi < loaded.Count; pi++)
        {
            var m = loaded[pi];
            var def = parts[pi];
            int nodeOffset = nodes.Count, meshOffset = meshes.Count, materialOffset = materials.Count, skinOffset = skins.Count;

            var localRest = new Matrix[m.Nodes.Count];
            foreach (int i in m.TraversalOrder)
            {
                var n = m.Nodes[i];
                localRest[i] = n.Parent >= 0 ? n.RestLocal * localRest[n.Parent] : n.RestLocal;
            }

            // Attachments: node name (this part) -> target (earlier parts). The node leaves its parent in the part (a
            // grouping root such as the exporter's "<part>_root") and keeps its rest pose in model space.
            var attach = new Dictionary<int, int>();
            foreach (var (root, target) in def.Attach)
            {
                int r = m.FindNode(root);
                if (r < 0)
                    throw new InvalidDataException($"model part '{def.Id}': attach names '{root}', which is not a node of the part.");
                int t = -1;
                for (int i = 0; i < nodes.Count; i++)
                {
                    if (string.Equals(nodes[i].Name, target, StringComparison.Ordinal))
                    {
                        t = i;
                        break;
                    }
                }
                if (t < 0)
                    throw new InvalidDataException($"model part '{def.Id}': attach target '{target}' is not a node of an earlier part.");
                attach[r] = t;
            }

            for (int i = 0; i < m.Nodes.Count; i++)
            {
                var n = m.Nodes[i];
                int parent = n.Parent >= 0 ? n.Parent + nodeOffset : -1;
                var rest = n.RestLocal;
                if (attach.TryGetValue(i, out int target))
                {
                    parent = target;
                    rest = localRest[i] * Matrix.Invert(restWorld[target]);
                }
                nodes.Add(new ModelNode
                {
                    Name = n.Name, Parent = parent, RestLocal = rest,
                    Mesh = n.Mesh >= 0 ? n.Mesh + meshOffset : -1, Skin = n.Skin >= 0 ? n.Skin + skinOffset : -1,
                });
                restWorld.Add(Matrix.Identity);
            }
            // Rest world of this part's nodes in the composed hierarchy (targets of later attachments).
            foreach (int i in m.TraversalOrder)
            {
                int g = i + nodeOffset;
                restWorld[g] = nodes[g].Parent >= 0 ? nodes[g].RestLocal * restWorld[nodes[g].Parent] : nodes[g].RestLocal;
            }

            var primMap = new Dictionary<ModelPrimitive, ModelPrimitive>();
            foreach (var mesh in m.Meshes)
            {
                var prims = new List<ModelPrimitive>();
                foreach (var p in mesh.Primitives)
                {
                    var q = new ModelPrimitive { Vertices = p.Vertices, Indices = p.Indices, PrimitiveCount = p.PrimitiveCount, Material = p.Material + materialOffset, Skinned = p.Skinned };
                    primMap[p] = q;
                    prims.Add(q);
                }
                meshes.Add(new ModelMesh { Name = mesh.Name, Primitives = prims });
            }
            materials.AddRange(m.Materials);
            foreach (var s in m.Skins)
                skins.Add(new ModelSkin { Joints = s.Joints.Select(j => j + nodeOffset).ToArray(), InverseBindMatrices = s.InverseBindMatrices });
            textures.AddRange(m.Textures);
            order.AddRange(m.TraversalOrder.Select(i => i + nodeOffset));
            opaque.AddRange(m.OpaqueDraws.Select(d => new ModelDrawItem(d.Node + nodeOffset, primMap[d.Primitive])));
            transparent.AddRange(m.TransparentDraws.Select(d => new ModelDrawItem(d.Node + nodeOffset, primMap[d.Primitive])));
            opaqueBatches.AddRange(m.OpaqueBatches.Select(b => Offset(b, pi, nodeOffset, materialOffset)));
            transparentBatches.AddRange(m.TransparentBatches.Select(b => Offset(b, pi, nodeOffset, materialOffset)));
            var (texBytes, bufBytes) = Memory(m);
            partInfo.Add(new ModelPart { Id = def.Id, FirstNode = nodeOffset, NodeCount = m.Nodes.Count, CameraWithin = def.CameraWithin, CameraBeyond = def.CameraBeyond, Interior = def.Interior, RestBounds = m.Bounds,
                                         TextureBytes = texBytes, BufferBytes = bufBytes });
            bounds = BoundingBox.CreateMerged(bounds, m.Bounds);
        }

        return new ModelData
        {
            Nodes = nodes,
            Meshes = meshes,
            Materials = materials,
            Skins = skins,
            TraversalOrder = ParentFirst(nodes, order),
            Bounds = bounds,
            Textures = textures,
            OpaqueDraws = opaque.OrderBy(d => d.Primitive.Material).ToArray(),
            TransparentDraws = transparent.OrderBy(d => d.Primitive.Material).ToArray(),
            OpaqueBatches = opaqueBatches.ToArray(),
            TransparentBatches = transparentBatches.ToArray(),
            Parts = partInfo,
        };
    }

    private static ModelBatch Offset(ModelBatch b, int part, int nodeOffset, int materialOffset) => new()
    {
        Vertices = b.Vertices, Indices = b.Indices, PrimitiveCount = b.PrimitiveCount, Material = b.Material + materialOffset,
        Part = part, FirstNode = b.FirstNode + nodeOffset, NodeCount = b.NodeCount,
    };

    private static ModelData WithPartInfo(ModelData m, ComposerPart def) => new()
    {
        Nodes = m.Nodes, Meshes = m.Meshes, Materials = m.Materials, Skins = m.Skins, TraversalOrder = m.TraversalOrder,
        Bounds = m.Bounds, Textures = m.Textures, OpaqueDraws = m.OpaqueDraws, TransparentDraws = m.TransparentDraws,
        OpaqueBatches = m.OpaqueBatches, TransparentBatches = m.TransparentBatches,
        Parts = [new ModelPart { Id = def.Id, FirstNode = 0, NodeCount = m.Nodes.Count, CameraWithin = def.CameraWithin, CameraBeyond = def.CameraBeyond, Interior = def.Interior, RestBounds = m.Bounds,
                                 TextureBytes = Memory(m).TextureBytes, BufferBytes = Memory(m).BufferBytes }],
    };

    /// <summary>Parent-first order of the composed nodes (an attached root comes after its target's part already).</summary>
    private static int[] ParentFirst(List<ModelNode> nodes, List<int> order)
    {
        var placed = new bool[nodes.Count];
        var result = new List<int>(nodes.Count);
        void Visit(int i)
        {
            if (placed[i])
                return;
            if (nodes[i].Parent >= 0)
                Visit(nodes[i].Parent);
            placed[i] = true;
            result.Add(i);
        }
        foreach (int i in order)
            Visit(i);
        return result.ToArray();
    }

    /// <summary>GPU memory of one loaded part: its textures with their mips and its vertex and index buffers, bytes.</summary>
    public static (long TextureBytes, long BufferBytes) Memory(ModelData model)
    {
        ArgumentNullException.ThrowIfNull(model);
        long buffers = 0;
        foreach (var mesh in model.Meshes)
        {
            foreach (var prim in mesh.Primitives)
            {
                buffers += (long)prim.Vertices.VertexCount * prim.Vertices.VertexDeclaration.VertexStride;
                buffers += (long)prim.Indices.IndexCount * (prim.Indices.IndexElementSize == IndexElementSize.SixteenBits ? 2 : 4);
            }
        }
        foreach (var b in model.OpaqueBatches.Concat(model.TransparentBatches))
            buffers += (long)b.Vertices.VertexCount * b.Vertices.VertexDeclaration.VertexStride + (long)b.Indices.IndexCount * 4;
        return (model.Textures.Sum(TextureBytes), buffers);
    }

    /// <summary>GPU size of a 2D texture with its mip chain (block formats: whole 4×4 blocks).</summary>
    public static long TextureBytes(Texture2D texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        long total = 0;
        int w = texture.Width, h = texture.Height;
        for (int level = 0; level < texture.LevelCount; level++)
        {
            total += texture.Format switch
            {
                SurfaceFormat.Dxt1 => (long)Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 8,
                SurfaceFormat.Dxt5 or SurfaceFormat.Dxt3 => (long)Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16,
                _ => (long)w * h * 4,
            };
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        return total;
    }
}
