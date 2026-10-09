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
    public double X { get; }
    public double Y { get; }
    public double Z { get; }

    public static readonly Vec3d Zero = new(0, 0, 0);
    public static readonly Vec3d One = new(1, 1, 1);
    public static readonly Vec3d UnitX = new(1, 0, 0);
    public static readonly Vec3d UnitY = new(0, 1, 0);
    public static readonly Vec3d UnitZ = new(0, 0, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public double Length
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Math.Sqrt(X * X + Y * Y + Z * Z);
    }

    public double LengthSquared
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => X * X + Y * Y + Z * Z;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator +(Vec3d a, Vec3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator -(Vec3d a, Vec3d b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator -(Vec3d a) => new(-a.X, -a.Y, -a.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator *(Vec3d a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator *(double s, Vec3d a) => new(a.X * s, a.Y * s, a.Z * s);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d operator /(Vec3d a, double s)
    {
        double inv = 1.0 / s;
        return new(a.X * inv, a.Y * inv, a.Z * inv);
    }

    /// <summary>Component-wise product.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d Scale(Vec3d a, Vec3d b) => new(a.X * b.X, a.Y * b.Y, a.Z * b.Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Dot(Vec3d a, Vec3d b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d Cross(Vec3d a, Vec3d b) =>
        new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d Lerp(Vec3d a, Vec3d b, double t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Distance(Vec3d a, Vec3d b) => (a - b).Length;

    /// <summary>Returns the unit vector, or zero when the vector is degenerate.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d Normalized()
    {
        double len = Length;
        return len > 1e-300 ? this * (1.0 / len) : Zero;
    }

    /// <summary>Removes the component of this vector along the unit vector <paramref name="unitAxis"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d RejectFrom(Vec3d unitAxis) => this - unitAxis * Dot(this, unitAxis);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 ToVector3() => new((float)X, (float)Y, (float)Z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vec3d FromVector3(Vector3 v) => new(v.X, v.Y, v.Z);

    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);

    public bool Equals(Vec3d other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
    public override bool Equals(object? obj) => obj is Vec3d v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    public static bool operator ==(Vec3d a, Vec3d b) => a.Equals(b);
    public static bool operator !=(Vec3d a, Vec3d b) => !a.Equals(b);
    public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
}
