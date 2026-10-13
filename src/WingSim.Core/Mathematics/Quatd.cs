using System.Runtime.CompilerServices;

namespace WingSim.Core.Mathematics;

/// <summary>
/// Double precision unit quaternion (Hamilton convention, active rotation).
/// Naming convention used across the code base: <c>qAToB</c> rotates a vector expressed in frame A
/// into frame B (<c>vB = qAToB.Rotate(vA)</c>) and composes as <c>qAToC = qBToC * qAToB</c>.
/// </summary>
public readonly struct Quatd
{
    /// <summary>Scalar part (cos θ/2 for a rotation by θ).</summary>
    public double W { get; }

    /// <summary>Vector part, X (axis·sin θ/2).</summary>
    public double X { get; }

    /// <summary>Vector part, Y.</summary>
    public double Y { get; }

    /// <summary>Vector part, Z.</summary>
    public double Z { get; }

    /// <summary>No rotation.</summary>
    public static readonly Quatd Identity = new(1, 0, 0, 0);

    /// <summary>Creates a quaternion from its components (not normalised).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quatd(double w, double x, double y, double z)
    {
        W = w;
        X = x;
        Y = y;
        Z = z;
    }

    /// <summary>Vector part (X, Y, Z).</summary>
    public Vec3d Vector => new(X, Y, Z);

    /// <summary>Euclidean norm (1 for a rotation).</summary>
    public double Norm => Math.Sqrt(W * W + X * X + Y * Y + Z * Z);

    /// <summary>Hamilton product: <c>qBToC * qAToB = qAToC</c> (the right operand is applied first).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Quatd operator *(Quatd a, Quatd b) => new(
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z,
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W);

    /// <summary>Component-wise sum (used by integrators before renormalising).</summary>
    public static Quatd operator +(Quatd a, Quatd b) => new(a.W + b.W, a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>Scales every component.</summary>
    public static Quatd operator *(Quatd a, double s) => new(a.W * s, a.X * s, a.Y * s, a.Z * s);

    /// <summary>Conjugate: the inverse rotation of a unit quaternion (<c>qBToA</c> from <c>qAToB</c>).</summary>
    public Quatd Conjugate() => new(W, -X, -Y, -Z);

    /// <summary>Unit-norm copy, or <see cref="Identity"/> when degenerate.</summary>
    public Quatd Normalized()
    {
        double n = Norm;
        return n > 1e-300 ? this * (1.0 / n) : Identity;
    }

    /// <summary>Rotates <paramref name="v"/> by this unit quaternion.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d Rotate(Vec3d v)
    {
        // v' = v + w*t + q x t, with t = 2 (q x v). 15 mul + 15 add, no matrix needed.
        double tx = 2.0 * (Y * v.Z - Z * v.Y);
        double ty = 2.0 * (Z * v.X - X * v.Z);
        double tz = 2.0 * (X * v.Y - Y * v.X);
        return new Vec3d(
            v.X + W * tx + (Y * tz - Z * ty),
            v.Y + W * ty + (Z * tx - X * tz),
            v.Z + W * tz + (X * ty - Y * tx));
    }

    /// <summary>Rotates by the inverse of this unit quaternion.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vec3d InverseRotate(Vec3d v) => Conjugate().Rotate(v);

    /// <summary>Rotation by <paramref name="angle"/> (rad, right-handed) about a unit axis.</summary>
    public static Quatd FromAxisAngle(Vec3d unitAxis, double angle)
    {
        double half = 0.5 * angle;
        double s = Math.Sin(half);
        return new Quatd(Math.Cos(half), unitAxis.X * s, unitAxis.Y * s, unitAxis.Z * s);
    }

    /// <summary>
    /// Aerospace 3-2-1 sequence (yaw ψ about Z, pitch θ about Y, roll φ about X).
    /// Returns the body-to-reference rotation (e.g. body to NED).
    /// </summary>
    public static Quatd FromEuler(double roll, double pitch, double yaw)
    {
        double cr = Math.Cos(roll * 0.5), sr = Math.Sin(roll * 0.5);
        double cp = Math.Cos(pitch * 0.5), sp = Math.Sin(pitch * 0.5);
        double cy = Math.Cos(yaw * 0.5), sy = Math.Sin(yaw * 0.5);
        return new Quatd(
            cr * cp * cy + sr * sp * sy,
            sr * cp * cy - cr * sp * sy,
            cr * sp * cy + sr * cp * sy,
            cr * cp * sy - sr * sp * cy);
    }

    /// <summary>Inverse of <see cref="FromEuler"/>. Returns (roll, pitch, yaw) in radians.</summary>
    public (double Roll, double Pitch, double Yaw) ToEuler()
    {
        double sinp = 2.0 * (W * Y - Z * X);
        double pitch = Math.Abs(sinp) >= 1.0 ? Math.CopySign(Math.PI / 2, sinp) : Math.Asin(sinp);
        double roll = Math.Atan2(2.0 * (W * X + Y * Z), 1.0 - 2.0 * (X * X + Y * Y));
        double yaw = Math.Atan2(2.0 * (W * Z + X * Y), 1.0 - 2.0 * (Y * Y + Z * Z));
        return (roll, pitch, yaw);
    }

    /// <summary>Direction cosine matrix equivalent to <see cref="Rotate"/>.</summary>
    public Mat3d ToMatrix()
    {
        double xx = X * X, yy = Y * Y, zz = Z * Z;
        double xy = X * Y, xz = X * Z, yz = Y * Z;
        double wx = W * X, wy = W * Y, wz = W * Z;
        return new Mat3d(
            1 - 2 * (yy + zz), 2 * (xy - wz), 2 * (xz + wy),
            2 * (xy + wz), 1 - 2 * (xx + zz), 2 * (yz - wx),
            2 * (xz - wy), 2 * (yz + wx), 1 - 2 * (xx + yy));
    }

    /// <summary>Converts an orthonormal rotation matrix into a quaternion (Shepperd's method).</summary>
    public static Quatd FromMatrix(in Mat3d m)
    {
        double trace = m.M11 + m.M22 + m.M33;
        if (trace > 0)
        {
            double s = Math.Sqrt(trace + 1.0) * 2;
            return new Quatd(0.25 * s, (m.M32 - m.M23) / s, (m.M13 - m.M31) / s, (m.M21 - m.M12) / s).Normalized();
        }
        if (m.M11 > m.M22 && m.M11 > m.M33)
        {
            double s = Math.Sqrt(1.0 + m.M11 - m.M22 - m.M33) * 2;
            return new Quatd((m.M32 - m.M23) / s, 0.25 * s, (m.M12 + m.M21) / s, (m.M13 + m.M31) / s).Normalized();
        }
        if (m.M22 > m.M33)
        {
            double s = Math.Sqrt(1.0 + m.M22 - m.M11 - m.M33) * 2;
            return new Quatd((m.M13 - m.M31) / s, (m.M12 + m.M21) / s, 0.25 * s, (m.M23 + m.M32) / s).Normalized();
        }
        {
            double s = Math.Sqrt(1.0 + m.M33 - m.M11 - m.M22) * 2;
            return new Quatd((m.M21 - m.M12) / s, (m.M13 + m.M31) / s, (m.M23 + m.M32) / s, 0.25 * s).Normalized();
        }
    }

    /// <summary>
    /// Time derivative of an attitude quaternion given the angular velocity of the rotating frame
    /// expressed in that frame (body rates): <c>q̇ = ½ q ⊗ (0, ω)</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quatd Derivative(Vec3d omegaBody) => new(
        0.5 * (-X * omegaBody.X - Y * omegaBody.Y - Z * omegaBody.Z),
        0.5 * (W * omegaBody.X + Y * omegaBody.Z - Z * omegaBody.Y),
        0.5 * (W * omegaBody.Y - X * omegaBody.Z + Z * omegaBody.X),
        0.5 * (W * omegaBody.Z + X * omegaBody.Y - Y * omegaBody.X));

    /// <summary>Spherical linear interpolation (shortest path).</summary>
    public static Quatd Slerp(Quatd a, Quatd b, double t)
    {
        double dot = a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        if (dot < 0)
        {
            b = b * -1.0;
            dot = -dot;
        }
        if (dot > 0.9995)
            return (a * (1 - t) + b * t).Normalized();
        double theta = Math.Acos(dot);
        double sinTheta = Math.Sin(theta);
        double wa = Math.Sin((1 - t) * theta) / sinTheta;
        double wb = Math.Sin(t * theta) / sinTheta;
        return (a * wa + b * wb).Normalized();
    }

    /// <inheritdoc />
    public override string ToString() => $"[{W:0.####}, ({X:0.####}, {Y:0.####}, {Z:0.####})]";
}
