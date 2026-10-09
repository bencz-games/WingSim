using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using SharpGLTF.Schema2;
using XnaMatrix = Microsoft.Xna.Framework.Matrix;
using XnaVector3 = Microsoft.Xna.Framework.Vector3;
using XnaVector4 = Microsoft.Xna.Framework.Vector4;

namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// Loads glTF 2.0 (.glb/.gltf) at runtime — no content pipeline — so packages keep their node names,
/// skins and extras and can be hot-reloaded. Supports the subset WingSim models use: triangles,
/// positions, normals, one skin influence set, metallic-roughness factors.
/// </summary>
public static class GltfModelLoader
{
    public static ModelData Load(GraphicsDevice device, string path)
    {
        var root = ModelRoot.Load(path);

        var materials = root.LogicalMaterials.Select(ToMaterial).ToList();
        if (materials.Count == 0)
            materials.Add(new ModelMaterial { Name = "default" });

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
                prims.Add(BuildPrimitive(device, p, placement, bounds));
            }
            meshes.Add(new ModelMesh { Name = mesh.Name ?? $"mesh{mesh.LogicalIndex}", Primitives = prims });
        }

        return new ModelData
        {
            Nodes = nodes,
            Meshes = meshes,
            Materials = materials,
            Skins = skins,
            TraversalOrder = order,
            Bounds = new BoundingBox(bounds.Min, bounds.Max),
        };
    }

    private static ModelPrimitive BuildPrimitive(GraphicsDevice device, MeshPrimitive p, VertexPlacement placement, BoundsAccumulator bounds)
    {
        var positions = p.GetVertexAccessor("POSITION").AsVector3Array();
        var normalAccessor = p.GetVertexAccessor("NORMAL");
        var jointsAccessor = p.GetVertexAccessor("JOINTS_0");
        var weightsAccessor = p.GetVertexAccessor("WEIGHTS_0");
        var indices = p.GetIndices();
        int count = positions.Count;

        var normals = normalAccessor?.AsVector3Array();
        bool skinned = jointsAccessor is not null && weightsAccessor is not null;

        VertexBuffer vb;
        if (skinned)
        {
            var joints = jointsAccessor!.AsVector4Array();
            var weights = weightsAccessor!.AsVector4Array();
            var data = new VertexSkinned[count];
            for (int i = 0; i < count; i++)
            {
                var pos = ToXna(positions[i]);
                var j = ToXna(joints[i]);
                var w = ToXna(weights[i]);
                bounds.Add(placement.Skinned(pos, j, w));
                data[i] = new VertexSkinned(pos, normals is null ? XnaVector3.Up : ToXna(normals[i]), j, w);
            }
            vb = new VertexBuffer(device, VertexSkinned.Declaration, count, BufferUsage.WriteOnly);
            vb.SetData(data);
        }
        else
        {
            var data = new VertexPositionNormalPacked[count];
            for (int i = 0; i < count; i++)
            {
                var pos = ToXna(positions[i]);
                bounds.Add(XnaVector3.Transform(pos, placement.World));
                data[i] = new VertexPositionNormalPacked(pos, normals is null ? XnaVector3.Up : ToXna(normals[i]));
            }
            vb = new VertexBuffer(device, VertexPositionNormalPacked.Declaration, count, BufferUsage.WriteOnly);
            vb.SetData(data);
        }

        IndexBuffer ib;
        if (count <= ushort.MaxValue)
        {
            var idx = new ushort[indices.Count];
            for (int i = 0; i < idx.Length; i++)
                idx[i] = (ushort)indices[i];
            ib = new IndexBuffer(device, IndexElementSize.SixteenBits, idx.Length, BufferUsage.WriteOnly);
            ib.SetData(idx);
        }
        else
        {
            var idx = new int[indices.Count];
            for (int i = 0; i < idx.Length; i++)
                idx[i] = (int)indices[i];
            ib = new IndexBuffer(device, IndexElementSize.ThirtyTwoBits, idx.Length, BufferUsage.WriteOnly);
            ib.SetData(idx);
        }

        return new ModelPrimitive
        {
            Vertices = vb,
            Indices = ib,
            PrimitiveCount = indices.Count / 3,
            Material = p.Material?.LogicalIndex ?? 0,
            Skinned = skinned,
        };
    }

    private static ModelMaterial ToMaterial(Material m)
    {
        var baseColor = m.FindChannel("BaseColor")?.Color ?? System.Numerics.Vector4.One;
        var mr = m.FindChannel("MetallicRoughness");
        float metallic = (float)(mr?.GetFactor("MetallicFactor") ?? 0f);
        float roughness = (float)(mr?.GetFactor("RoughnessFactor") ?? 0.5f);
        var emissive = m.FindChannel("Emissive")?.Color ?? System.Numerics.Vector4.Zero;
        return new ModelMaterial
        {
            Name = m.Name ?? $"material{m.LogicalIndex}",
            BaseColor = ToXna(baseColor),
            Metallic = metallic,
            Roughness = roughness,
            Emissive = new XnaVector3(emissive.X, emissive.Y, emissive.Z),
            AlphaBlend = m.Alpha == AlphaMode.BLEND,
            DoubleSided = m.DoubleSided,
        };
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

    private static XnaVector3 ToXna(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static XnaVector4 ToXna(System.Numerics.Vector4 v) => new(v.X, v.Y, v.Z, v.W);

    private static XnaMatrix ToXna(System.Numerics.Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14,
        m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34,
        m.M41, m.M42, m.M43, m.M44);
}
