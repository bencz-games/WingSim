using Microsoft.Xna.Framework;
using SharpGLTF.Schema2;
using XnaMatrix = Microsoft.Xna.Framework.Matrix;
using XnaVector3 = Microsoft.Xna.Framework.Vector3;
using XnaVector4 = Microsoft.Xna.Framework.Vector4;

namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// The rest pose of a glTF scene, without a GPU: node hierarchy, rest world matrices, skin palettes and where
/// every vertex of every mesh instance lands in model space. <see cref="GltfModelLoader"/> takes its nodes,
/// skins and model bounds (which frame the cameras) from here, and the scale tests measure the packages with
/// exactly the same transforms, so what is tested is what is drawn.
/// </summary>
public sealed class GltfRestPose
{
    private readonly XnaMatrix[][] _palettes;

    private GltfRestPose(List<ModelNode> nodes, List<ModelSkin> skins, int[] order, XnaMatrix[] world, XnaMatrix[][] palettes)
    {
        Nodes = nodes;
        Skins = skins;
        TraversalOrder = order;
        RestWorld = world;
        _palettes = palettes;
    }

    public IReadOnlyList<ModelNode> Nodes { get; }
    public IReadOnlyList<ModelSkin> Skins { get; }

    /// <summary>Node indices sorted so that every parent precedes its children.</summary>
    public int[] TraversalOrder { get; }

    /// <summary>Rest transform of each node into model space (row-vector convention).</summary>
    public IReadOnlyList<XnaMatrix> RestWorld { get; }

    public static GltfRestPose From(ModelRoot root)
    {
        ArgumentNullException.ThrowIfNull(root);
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

        var order = ParentFirstOrder(nodes);
        var world = new XnaMatrix[nodes.Count];
        foreach (int i in order)
            world[i] = nodes[i].Parent >= 0 ? nodes[i].RestLocal * world[nodes[i].Parent] : nodes[i].RestLocal;
        var palettes = skins.Select(s => s.Joints.Select((j, k) => s.InverseBindMatrices[k] * world[j]).ToArray()).ToArray();
        return new GltfRestPose(nodes, skins, order, world, palettes);
    }

    /// <summary>
    /// Where the vertices of <paramref name="meshIndex"/> land in model space at rest: one placement per node that
    /// instances the mesh (rigid: the node's world transform; skinned: bind-pose skinning with the node's skin).
    /// </summary>
    public VertexPlacement[] PlacementsOf(int meshIndex)
    {
        var placements = new List<VertexPlacement>();
        for (int n = 0; n < Nodes.Count; n++)
        {
            if (Nodes[n].Mesh == meshIndex)
                placements.Add(new VertexPlacement(RestWorld[n], Nodes[n].Skin >= 0 ? _palettes[Nodes[n].Skin] : null));
        }
        return placements.Count > 0 ? placements.ToArray() : [new VertexPlacement(XnaMatrix.Identity, null)];
    }

    /// <summary>
    /// Calls <paramref name="visit"/> with the model-space rest position of every vertex of every triangle primitive,
    /// once per mesh instance, with the index of the instancing node (−1 for a mesh no node uses).
    /// </summary>
    public void ForEachVertex(ModelRoot root, Action<int, XnaVector3> visit)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(visit);
        foreach (var mesh in root.LogicalMeshes)
        {
            var owners = new List<int>();
            for (int n = 0; n < Nodes.Count; n++)
            {
                if (Nodes[n].Mesh == mesh.LogicalIndex)
                    owners.Add(n);
            }
            var placements = PlacementsOf(mesh.LogicalIndex);
            foreach (var p in mesh.Primitives)
            {
                if (p.DrawPrimitiveType != SharpGLTF.Schema2.PrimitiveType.TRIANGLES)
                    continue;
                var positions = p.GetVertexAccessor("POSITION")!.AsVector3Array();
                var ja = p.GetVertexAccessor("JOINTS_0");
                var wa = p.GetVertexAccessor("WEIGHTS_0");
                var joints = ja is not null && wa is not null ? ja.AsVector4Array() : null;
                var weights = ja is not null && wa is not null ? wa.AsVector4Array() : null;
                for (int k = 0; k < placements.Length; k++)
                {
                    int node = k < owners.Count ? owners[k] : -1;
                    for (int i = 0; i < positions.Count; i++)
                    {
                        var pos = ToXna(positions[i]);
                        visit(node, joints is null ? placements[k].Rigid(pos) : placements[k].Skinned(pos, ToXna(joints[i]), ToXna(weights![i])));
                    }
                }
            }
        }
    }

    /// <summary>Model-space bounding box of the rest pose, every mesh instance included.</summary>
    public BoundingBox Bounds(ModelRoot root)
    {
        var min = new XnaVector3(float.MaxValue);
        var max = new XnaVector3(float.MinValue);
        ForEachVertex(root, (_, p) =>
        {
            min = XnaVector3.Min(min, p);
            max = XnaVector3.Max(max, p);
        });
        return new BoundingBox(min, max);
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

    private static XnaVector3 ToXna(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static XnaVector4 ToXna(System.Numerics.Vector4 v) => new(v.X, v.Y, v.Z, v.W);

    private static XnaMatrix ToXna(System.Numerics.Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44);
}

/// <summary>Where a mesh instance's vertices end up in model space at rest.</summary>
/// <param name="World">Rest world transform of the instancing node (rigid meshes).</param>
/// <param name="Palette">Bind-pose skin palette (skinned meshes), else null.</param>
public readonly record struct VertexPlacement(XnaMatrix World, XnaMatrix[]? Palette)
{
    public XnaVector3 Rigid(XnaVector3 p) => XnaVector3.Transform(p, World);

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
