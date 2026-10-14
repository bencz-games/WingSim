using System.Numerics;
using SharpGLTF.Schema2;

namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// CPU-side vertex streams of one triangle primitive, as the renderer consumes them: every stream has one
/// entry per vertex and is always present (missing glTF attributes get neutral values), tangents are
/// complete (authored, generated, or an arbitrary perpendicular when the material has no normal map).
/// Free of MonoGame types so the extraction and the tangent generation can be unit-tested.
/// </summary>
public sealed class PrimitiveGeometry
{
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }

    /// <summary>xyz = unit tangent, w = bitangent sign (glTF convention).</summary>
    public required Vector4[] Tangents { get; init; }
    public required Vector2[] TexCoords0 { get; init; }
    public required Vector2[] TexCoords1 { get; init; }

    /// <summary>JOINTS_0 / WEIGHTS_0, or null for rigid primitives.</summary>
    public Vector4[]? Joints { get; init; }
    public Vector4[]? Weights { get; init; }

    /// <summary>Cockpit lamp light ID per vertex (custom attribute <c>_LIGHTID</c>), or null.</summary>
    public float[]? LightIds { get; init; }
    public required int[] Indices { get; init; }

    /// <summary>How the tangents were obtained (diagnostics and tests).</summary>
    public required TangentSource TangentSource { get; init; }

    public int VertexCount => Positions.Length;
    public bool Skinned => Joints is not null && Weights is not null;
}

public enum TangentSource
{
    /// <summary>From the glTF TANGENT attribute.</summary>
    Authored,

    /// <summary>Generated with <see cref="TangentGenerator"/> (normal-mapped material without TANGENT).</summary>
    Generated,

    /// <summary>Arbitrary perpendicular to the normal: the material has no normal map, so the frame is never used.</summary>
    Arbitrary,
}

/// <summary>Reads glTF triangle primitives into <see cref="PrimitiveGeometry"/>.</summary>
public static class GltfGeometryReader
{
    /// <param name="primitive">A TRIANGLES primitive.</param>
    /// <param name="normalMapTexCoord">UV set of the material's normal map, or −1 when it has none.</param>
    public static PrimitiveGeometry Read(MeshPrimitive primitive, int normalMapTexCoord)
    {
        var positions = ToArray(primitive.GetVertexAccessor("POSITION")!.AsVector3Array());
        int count = positions.Length;
        var normals = primitive.GetVertexAccessor("NORMAL") is { } na ? ToArray(na.AsVector3Array()) : Fill(count, Vector3.UnitY);
        var uv0 = primitive.GetVertexAccessor("TEXCOORD_0") is { } t0 ? ToArray(t0.AsVector2Array()) : new Vector2[count];
        var uv1 = primitive.GetVertexAccessor("TEXCOORD_1") is { } t1 ? ToArray(t1.AsVector2Array()) : new Vector2[count];
        Vector4[]? joints = null, weights = null;
        if (primitive.GetVertexAccessor("JOINTS_0") is { } ja && primitive.GetVertexAccessor("WEIGHTS_0") is { } wa)
        {
            joints = ToArray(ja.AsVector4Array());
            weights = ToArray(wa.AsVector4Array());
        }
        var indices = primitive.GetIndices() is { } list ? ToIntArray(list) : Sequence(count);
        float[]? lightIds = primitive.GetVertexAccessor("_LIGHTID") is { } la ? ToArray(la.AsScalarArray()) : null;
        for (int i = 0; i < normals.Length; i++)
        {
            float len = normals[i].Length();
            normals[i] = len > 1e-12f ? normals[i] / len : Vector3.UnitY;
        }

        if (primitive.GetVertexAccessor("TANGENT") is { } ta)
        {
            var tangents = ToArray(ta.AsVector4Array());
            for (int i = 0; i < tangents.Length; i++)
                tangents[i] = Sanitize(tangents[i], normals[i]);
            return new PrimitiveGeometry
            {
                Positions = positions, Normals = normals, Tangents = tangents, TexCoords0 = uv0, TexCoords1 = uv1,
                Joints = joints, Weights = weights, LightIds = lightIds, Indices = indices, TangentSource = TangentSource.Authored,
            };
        }

        if (normalMapTexCoord < 0)
        {
            var tangents = new Vector4[count];
            for (int i = 0; i < count; i++)
                tangents[i] = new Vector4(TangentGenerator.AnyPerpendicular(normals[i]), 1f);
            return new PrimitiveGeometry
            {
                Positions = positions, Normals = normals, Tangents = tangents, TexCoords0 = uv0, TexCoords1 = uv1,
                Joints = joints, Weights = weights, LightIds = lightIds, Indices = indices, TangentSource = TangentSource.Arbitrary,
            };
        }

        // Normal-mapped without authored tangents: generate them from the normal map's UV set.
        var generated = TangentGenerator.Generate(positions, normals, normalMapTexCoord == 1 ? uv1 : uv0, indices);
        var map = generated.SourceVertex;
        return new PrimitiveGeometry
        {
            Positions = Remap(positions, map),
            Normals = Remap(normals, map),
            Tangents = generated.Tangents,
            TexCoords0 = Remap(uv0, map),
            TexCoords1 = Remap(uv1, map),
            Joints = joints is null ? null : Remap(joints, map),
            Weights = weights is null ? null : Remap(weights, map),
            LightIds = lightIds is null ? null : Remap(lightIds, map),
            Indices = generated.Indices,
            TangentSource = TangentSource.Generated,
        };
    }

    /// <summary>Authored tangents can be unnormalised or carry w = 0; repair them rather than shade NaNs.</summary>
    private static Vector4 Sanitize(Vector4 t, Vector3 n)
    {
        var xyz = new Vector3(t.X, t.Y, t.Z);
        xyz -= n * Vector3.Dot(n, xyz);
        float len = xyz.Length();
        xyz = len > 1e-12f ? xyz / len : TangentGenerator.AnyPerpendicular(n);
        return new Vector4(xyz, t.W < 0 ? -1f : 1f);
    }

    private static T[] Remap<T>(T[] values, int[] map)
    {
        if (map.Length == values.Length)
            return values; // no vertex was split: the map is the identity
        var result = new T[map.Length];
        for (int i = 0; i < map.Length; i++)
            result[i] = values[map[i]];
        return result;
    }

    private static T[] ToArray<T>(IList<T> list)
    {
        var a = new T[list.Count];
        list.CopyTo(a, 0);
        return a;
    }

    private static int[] ToIntArray(IList<uint> list)
    {
        var a = new int[list.Count];
        for (int i = 0; i < a.Length; i++)
            a[i] = (int)list[i];
        return a;
    }

    private static int[] Sequence(int count)
    {
        var a = new int[count];
        for (int i = 0; i < count; i++)
            a[i] = i;
        return a;
    }

    private static T[] Fill<T>(int count, T value)
    {
        var a = new T[count];
        Array.Fill(a, value);
        return a;
    }
}
