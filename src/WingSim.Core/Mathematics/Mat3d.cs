using System.Runtime.CompilerServices;

namespace WingSim.Core.Mathematics;

/// <summary>
/// Row-major 3x3 double matrix used for inertia tensors and direction cosine matrices.
/// Multiplication convention is column-vector: <c>v' = M * v</c>.
/// </summary>
public readonly struct Mat3d
{
    /// <summary>Row 1, column 1.</summary>
    public double M11 { get; }

    /// <summary>Row 1, column 2.</summary>
    public double M12 { get; }

    /// <summary>Row 1, column 3.</summary>
    public double M13 { get; }

    /// <summary>Row 2, column 1.</summary>
    public double M21 { get; }

    /// <summary>Row 2, column 2.</summary>
    public double M22 { get; }

    /// <summary>Row 2, column 3.</summary>
    public double M23 { get; }

    /// <summary>Row 3, column 1.</summary>
    public double M31 { get; }

    /// <summary>Row 3, column 2.</summary>
    public double M32 { get; }

    /// <summary>Row 3, column 3.</summary>
    public double M33 { get; }

    /// <summary>The identity matrix.</summary>
    public static readonly Mat3d Identity = new(1, 0, 0, 0, 1, 0, 0, 0, 1);

    /// <summary>The zero matrix.</summary>
    public static readonly Mat3d Zero;

    /// <summary>Creates a matrix from its nine elements, row by row.</summary>
    public Mat3d(double m11, double m12, double m13,
                 double m21, double m22, double m23,
                 double m31, double m32, double m33)
    {
        M11 = m11; M12 = m12; M13 = m13;
        M21 = m21; M22 = m22; M23 = m23;
        M31 = m31; M32 = m32; M33 = m33;
    }

    /// <summary>Matrix whose rows are the given vectors.</summary>
    public static Mat3d FromRows(Vec3d r1, Vec3d r2, Vec3d r3) =>
        new(r1.X, r1.Y, r1.Z, r2.X, r2.Y, r2.Z, r3.X, r3.Y, r3.Z);

    /// <summary>Matrix whose columns are the given vectors (e.g. the axes of a frame expressed in another).</summary>
    public static Mat3d FromColumns(Vec3d c1, Vec3d c2, Vec3d c3) =>
        new(c1.X, c2.X, c3.X, c1.Y, c2.Y, c3.Y, c1.Z, c2.Z, c3.Z);

    /// <summary>Diagonal matrix (principal moments of inertia).</summary>
    public static Mat3d Diagonal(double a, double b, double c) => new(a, 0, 0, 0, b, 0, 0, 0, c);

    /// <summary>First row.</summary>
    public Vec3d Row1 => new(M11, M12, M13);

    /// <summary>Second row.</summary>
    public Vec3d Row2 => new(M21, M22, M23);

    /// <summary>Third row.</summary>
    public Vec3d Row3 => new(M31, M32, M33);

    /// <summary>First column.</summary>
    public Vec3d Column1 => new(M11, M21, M31);

    /// <summary>Second column.</summary>
    public Vec3d Column2 => new(M12, M22, M32);

    /// <summary>Third column.</summary>
    public Vec3d Column3 => new(M13, M23, M33);

    /// <summary>Matrix × column vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator *(in Mat3d m, Vec3d v) => new(
        m.M11 * v.X + m.M12 * v.Y + m.M13 * v.Z,
        m.M21 * v.X + m.M22 * v.Y + m.M23 * v.Z,
        m.M31 * v.X + m.M32 * v.Y + m.M33 * v.Z);

    /// <summary>Matrix product <c>a·b</c> (applies <c>b</c> first to a column vector).</summary>
    public static Mat3d operator *(in Mat3d a, in Mat3d b) => new(
        a.M11 * b.M11 + a.M12 * b.M21 + a.M13 * b.M31,
        a.M11 * b.M12 + a.M12 * b.M22 + a.M13 * b.M32,
        a.M11 * b.M13 + a.M12 * b.M23 + a.M13 * b.M33,
        a.M21 * b.M11 + a.M22 * b.M21 + a.M23 * b.M31,
        a.M21 * b.M12 + a.M22 * b.M22 + a.M23 * b.M32,
        a.M21 * b.M13 + a.M22 * b.M23 + a.M23 * b.M33,
        a.M31 * b.M11 + a.M32 * b.M21 + a.M33 * b.M31,
        a.M31 * b.M12 + a.M32 * b.M22 + a.M33 * b.M32,
        a.M31 * b.M13 + a.M32 * b.M23 + a.M33 * b.M33);

    /// <summary>Element-wise sum (adds inertia contributions).</summary>
    public static Mat3d operator +(in Mat3d a, in Mat3d b) => new(
        a.M11 + b.M11, a.M12 + b.M12, a.M13 + b.M13,
        a.M21 + b.M21, a.M22 + b.M22, a.M23 + b.M23,
        a.M31 + b.M31, a.M32 + b.M32, a.M33 + b.M33);

    /// <summary>Scales every element.</summary>
    public static Mat3d operator *(in Mat3d a, double s) => new(
        a.M11 * s, a.M12 * s, a.M13 * s,
        a.M21 * s, a.M22 * s, a.M23 * s,
        a.M31 * s, a.M32 * s, a.M33 * s);

    /// <summary>Transpose (the inverse of a rotation matrix).</summary>
    public Mat3d Transposed() => new(M11, M21, M31, M12, M22, M32, M13, M23, M33);

    /// <summary>Determinant.</summary>
    public double Determinant =>
        M11 * (M22 * M33 - M23 * M32) - M12 * (M21 * M33 - M23 * M31) + M13 * (M21 * M32 - M22 * M31);

    /// <summary>Inverse by the adjugate; throws <see cref="InvalidOperationException"/> when singular.</summary>
    public Mat3d Inverted()
    {
        double det = Determinant;
        if (Math.Abs(det) < 1e-300)
            throw new InvalidOperationException("Matrix is singular.");
        double inv = 1.0 / det;
        return new Mat3d(
            (M22 * M33 - M23 * M32) * inv, (M13 * M32 - M12 * M33) * inv, (M12 * M23 - M13 * M22) * inv,
            (M23 * M31 - M21 * M33) * inv, (M11 * M33 - M13 * M31) * inv, (M13 * M21 - M11 * M23) * inv,
            (M21 * M32 - M22 * M31) * inv, (M12 * M31 - M11 * M32) * inv, (M11 * M22 - M12 * M21) * inv);
    }

    /// <summary>Skew-symmetric matrix such that <c>Skew(a) * b == Cross(a, b)</c>.</summary>
    public static Mat3d Skew(Vec3d a) => new(0, -a.Z, a.Y, a.Z, 0, -a.X, -a.Y, a.X, 0);

    /// <summary>Inertia contribution of a point mass at offset <paramref name="r"/> (parallel axis theorem).</summary>
    public static Mat3d PointMassInertia(double mass, Vec3d r)
    {
        double xx = r.X * r.X, yy = r.Y * r.Y, zz = r.Z * r.Z;
        return new Mat3d(
            mass * (yy + zz), -mass * r.X * r.Y, -mass * r.X * r.Z,
            -mass * r.X * r.Y, mass * (xx + zz), -mass * r.Y * r.Z,
            -mass * r.X * r.Z, -mass * r.Y * r.Z, mass * (xx + yy));
    }
}
