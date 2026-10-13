using System.Numerics;
using System.Runtime.CompilerServices;

namespace WingSim.Core.Mathematics;

/// <summary>
/// Double precision 3D vector. The simulation runs entirely in double precision (positions are
/// ECEF coordinates in the order of 6.4e6 m, where float only resolves ~0.5 m). Rendering converts
/// to camera-relative <see cref="Vector3"/> at the very end of the pipeline.
/// </summary>
public readonly struct Vec3d : IEquatable<Vec3d>
{
    /// <summary>First component (body: forward; NED: north; ECEF: towards 0° lat/0° lon).</summary>
    public double X { get; }

    /// <summary>Second component (body: right wing; NED: east).</summary>
    public double Y { get; }

    /// <summary>Third component (body: down; NED: down; ECEF: towards the north pole).</summary>
    public double Z { get; }

    /// <summary>(0, 0, 0).</summary>
    public static readonly Vec3d Zero = new(0, 0, 0);

    /// <summary>(1, 1, 1).</summary>
    public static readonly Vec3d One = new(1, 1, 1);

    /// <summary>(1, 0, 0).</summary>
    public static readonly Vec3d UnitX = new(1, 0, 0);

    /// <summary>(0, 1, 0).</summary>
    public static readonly Vec3d UnitY = new(0, 1, 0);

    /// <summary>(0, 0, 1).</summary>
    public static readonly Vec3d UnitZ = new(0, 0, 1);

    /// <summary>Creates a vector from its components.</summary>
    /// <param name="x">X component.</param>
    /// <param name="y">Y component.</param>
    /// <param name="z">Z component.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    /// <summary>Euclidean length.</summary>
    public double Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Math.Sqrt(X * X + Y * Y + Z * Z);
    }

    /// <summary>Squared length (no square root: for comparisons and energies).</summary>
    public double LengthSquared
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => X * X + Y * Y + Z * Z;
    }

    /// <summary>Component-wise sum.</summary>
    /// <param name="a">First vector.</param>
    /// <param name="b">Second vector.</param>
    /// <returns><c>a + b</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator +(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>Component-wise difference.</summary>
    /// <param name="a">Minuend.</param>
    /// <param name="b">Subtrahend.</param>
    /// <returns><c>a − b</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator -(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    /// <summary>Negation.</summary>
    /// <param name="a">Vector.</param>
    /// <returns><c>−a</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator -(Vec3d a) => new(-a.X, -a.Y, -a.Z);

    /// <summary>Scales by a scalar.</summary>
    /// <param name="a">Vector.</param>
    /// <param name="s">Scale factor.</param>
    /// <returns><c>a·s</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator *(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>Scales by a scalar.</summary>
    /// <param name="s">Scale factor.</param>
    /// <param name="a">Vector.</param>
    /// <returns><c>s·a</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator *(double s, Vec3d a) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>Divides by a scalar (one division, three multiplications).</summary>
    /// <param name="a">Vector.</param>
    /// <param name="s">Divisor.</param>
    /// <returns><c>a/s</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator /(Vec3d a, double s)
    {
        double inv = 1.0 / s;
        return new(a.X * inv, a.Y * inv, a.Z * inv);
    }

    /// <summary>Component-wise product.</summary>
    /// <param name="a">First vector.</param>
    /// <param name="b">Second vector.</param>
    /// <returns>(aₓbₓ, a_y b_y, a_z b_z).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d Scale(Vec3d a, Vec3d b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);

    /// <summary>Dot product.</summary>
    /// <param name="a">First vector.</param>
    /// <param name="b">Second vector.</param>
    /// <returns><c>a·b</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    /// <summary>Cross product (right-handed).</summary>
    /// <param name="a">First vector.</param>
    /// <param name="b">Second vector.</param>
    /// <returns><c>a × b</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>Linear interpolation.</summary>
    /// <param name="a">Value at <paramref name="t"/> = 0.</param>
    /// <param name="b">Value at <paramref name="t"/> = 1.</param>
    /// <param name="t">Interpolation factor (not clamped).</param>
    /// <returns><c>a + (b − a)·t</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d Lerp(Vec3d a, Vec3d b, double t) => a + (b - a) * t;

    /// <summary>Distance between two points.</summary>
    /// <param name="a">First point.</param>
    /// <param name="b">Second point.</param>
    /// <returns><c>|a − b|</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Distance(Vec3d a, Vec3d b) => (a - b).Length;

    /// <summary>Returns the unit vector, or zero when the vector is degenerate.</summary>
    /// <returns>The normalised vector.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d Normalized()
    {
        double len = Length;
        return len > 1e-300 ? this * (1.0 / len) : Zero;
    }

    /// <summary>Removes the component of this vector along the unit vector <paramref name="unitAxis"/>.</summary>
    /// <param name="unitAxis">Unit axis.</param>
    /// <returns>The projection onto the plane normal to the axis.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d RejectFrom(Vec3d unitAxis) => this - unitAxis * Dot(this, unitAxis);

    /// <summary>Converts to single precision. Only for small, camera-relative values at the render edge.</summary>
    /// <returns>The <see cref="Vector3"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);

    /// <summary>Widens a single-precision vector.</summary>
    /// <param name="v">Vector.</param>
    /// <returns>The same vector in double precision.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d FromVector3(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>True when no component is NaN or infinite.</summary>
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    /// <summary>Exact component-wise equality.</summary>
    /// <param name="other">Vector to compare.</param>
    /// <returns>Whether all components are equal.</returns>
    public bool Equals(Vec3d other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Vec3d v && Equals(v);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);

    /// <summary>Exact component-wise equality.</summary>
    /// <param name="a">First vector.</param>
    /// <param name="b">Second vector.</param>
    /// <returns>Whether all components are equal.</returns>
    public static bool operator ==(Vec3d a, Vec3d b) => a.Equals(b);

    /// <summary>Exact component-wise inequality.</summary>
    /// <param name="a">First vector.</param>
    /// <param name="b">Second vector.</param>
    /// <returns>Whether any component differs.</returns>
    public static bool operator !=(Vec3d a, Vec3d b) => !a.Equals(b);

    /// <inheritdoc />
    public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
}
