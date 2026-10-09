using System.Numerics;

namespace WingSim.Engine.Graphics.Models;

/// <summary>
/// Per-vertex tangents for normal mapping, following the MikkTSpace construction (Mikkelsen 2008) that
/// glTF prescribes when a mesh ships without TANGENT: per-corner tangents from the UV gradient, projected
/// into the plane of the corner's vertex normal, weighted by the corner angle, accumulated over the
/// triangles that share a vertex <em>and</em> the same UV orientation; vertices where mirrored and
/// non-mirrored triangles meet are split so each side keeps its own handedness. The bitangent sign goes
/// in w: <c>bitangent = cross(normal, tangent.xyz) · w</c>.
/// <para>
/// This reproduces MikkTSpace on the usual cases (continuous charts, mirrored seams) so normal maps baked
/// against MikkTSpace shade without seams. It does not reproduce MikkTSpace's splitting of a vertex whose
/// same-handedness triangles still disagree by more than its angular threshold; those vertices get the
/// averaged frame.
/// </para>
/// </summary>
public static class TangentGenerator
{
    /// <summary>Result: tangents for every (possibly split) vertex and the vertex each one copies.</summary>
    /// <param name="Tangents">xyz = unit tangent, w = ±1 bitangent sign; one per output vertex.</param>
    /// <param name="SourceVertex">Input vertex each output vertex was copied from (identity for the first N).</param>
    /// <param name="Indices">Triangle indices into the output vertices.</param>
    public readonly record struct Result(Vector4[] Tangents, int[] SourceVertex, int[] Indices);

    /// <summary>
    /// Generates tangents. glTF UVs have v pointing down the image while tangent-space normal maps use
    /// +Y = up, so the bitangent is built along −v (as MikkTSpace sees Blender's flipped UVs).
    /// </summary>
    public static Result Generate(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Vector3> normals, ReadOnlySpan<Vector2> uvs, ReadOnlySpan<int> indices)
    {
        int vertexCount = positions.Length;
        // Two accumulators per vertex: [2v] = positive orientation, [2v+1] = negative (mirrored UVs).
        var tangentSum = new Vector3[vertexCount * 2];
        var used = new bool[vertexCount * 2];

        int triangles = indices.Length / 3;
        var cornerSlot = new byte[indices.Length]; // orientation chosen for each corner
        for (int t = 0; t < triangles; t++)
        {
            int i0 = indices[3 * t], i1 = indices[3 * t + 1], i2 = indices[3 * t + 2];
            var p0 = positions[i0];
            var e1 = positions[i1] - p0;
            var e2 = positions[i2] - p0;
            // Flip v: tangent space "up" is towards the top of the image.
            float du1 = uvs[i1].X - uvs[i0].X, dv1 = uvs[i0].Y - uvs[i1].Y;
            float du2 = uvs[i2].X - uvs[i0].X, dv2 = uvs[i0].Y - uvs[i2].Y;
            float signedArea = du1 * dv2 - du2 * dv1;

            // Unnormalised gradient of u over the triangle (MikkTSpace's vOs). Degenerate UVs fall back
            // to the first edge, as MikkTSpace does for triangles without a usable parameterisation.
            Vector3 os = MathF.Abs(signedArea) > 1e-20f ? (e1 * dv2 - e2 * dv1) * MathF.Sign(signedArea) : e1;
            byte orientation = signedArea >= 0 ? (byte)0 : (byte)1;

            for (int c = 0; c < 3; c++)
            {
                int v = indices[3 * t + c];
                var n = normals[v];
                var projected = os - n * Vector3.Dot(n, os);
                float len = projected.Length();
                if (len > 1e-20f)
                    projected /= len;

                // Corner angle weight.
                var a = positions[indices[3 * t + (c + 1) % 3]] - positions[v];
                var b = positions[indices[3 * t + (c + 2) % 3]] - positions[v];
                float denom = a.Length() * b.Length();
                float angle = denom > 1e-30f ? MathF.Acos(Math.Clamp(Vector3.Dot(a, b) / denom, -1f, 1f)) : 0f;

                tangentSum[2 * v + orientation] += projected * angle;
                used[2 * v + orientation] = true;
                cornerSlot[3 * t + c] = orientation;
            }
        }

        // Each vertex keeps its first used orientation; the other one (if any) becomes a new vertex.
        var outputOf = new int[vertexCount * 2];
        var source = new List<int>(vertexCount);
        for (int v = 0; v < vertexCount; v++)
            source.Add(v);
        for (int v = 0; v < vertexCount; v++)
        {
            bool pos = used[2 * v], neg = used[2 * v + 1];
            outputOf[2 * v] = v;
            outputOf[2 * v + 1] = v;
            if (pos && neg)
            {
                outputOf[2 * v + 1] = source.Count;
                source.Add(v);
            }
        }

        var tangents = new Vector4[source.Count];
        for (int v = 0; v < vertexCount; v++)
        {
            for (int o = 0; o < 2; o++)
            {
                if (!used[2 * v + o])
                    continue;
                int target = outputOf[2 * v + o];
                tangents[target] = Finish(tangentSum[2 * v + o], normals[v], o == 0 ? 1f : -1f);
            }
            if (!used[2 * v] && !used[2 * v + 1])
                tangents[v] = Finish(Vector3.Zero, normals[v], 1f);
        }

        var outIndices = new int[indices.Length];
        for (int k = 0; k < indices.Length; k++)
            outIndices[k] = outputOf[2 * indices[k] + cornerSlot[k]];
        return new Result(tangents, source.ToArray(), outIndices);
    }

    /// <summary>Any unit vector perpendicular to <paramref name="n"/> (used where UVs cannot define one).</summary>
    public static Vector3 AnyPerpendicular(Vector3 n)
    {
        var axis = MathF.Abs(n.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
        var t = axis - n * Vector3.Dot(n, axis);
        float len = t.Length();
        return len > 1e-12f ? t / len : Vector3.UnitX;
    }

    private static Vector4 Finish(Vector3 sum, Vector3 n, float sign)
    {
        // Re-orthogonalise against the vertex normal (the sum of projected tangents is nearly tangent).
        var t = sum - n * Vector3.Dot(n, sum);
        float len = t.Length();
        t = len > 1e-12f ? t / len : AnyPerpendicular(n);
        return new Vector4(t, sign);
    }
}
