using System.Runtime.CompilerServices;

namespace WingSim.Core.Mathematics;

/// <summary>
/// Small scalar helpers shared by physics and rendering. The rate limit (<see cref="MoveTowards"/>) and the exact
/// first-order lag (<see cref="FirstOrderLag"/>) are the building blocks of actuators and engine dynamics: keep them
/// here so every model discretises the same way.
/// </summary>
public static class MathUtil
{
    /// <summary>Radians per degree.</summary>
    public const double DegToRad = Math.PI / 180.0;

    /// <summary>Degrees per radian.</summary>
    public const double RadToDeg = 180.0 / Math.PI;

    /// <summary>2π.</summary>
    public const double TwoPi = 2.0 * Math.PI;

    /// <summary>Linear interpolation <c>a + (b − a)·t</c> (t not clamped).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>Clamps to [0, 1].</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Clamp01(double x) => x < 0 ? 0 : x > 1 ? 1 : x;

    /// <summary>Hermite step: 0 below <paramref name="edge0"/>, 1 above <paramref name="edge1"/>, C¹ in between.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SmoothStep(double edge0, double edge1, double x)
    {
        double t = Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>Wraps an angle to [-π, π).</summary>
    public static double WrapPi(double a)
    {
        a = Math.IEEERemainder(a, TwoPi);
        return a >= Math.PI ? a - TwoPi : a;
    }

    /// <summary>Wraps an angle to [0, 2π).</summary>
    public static double Wrap2Pi(double a)
    {
        a %= TwoPi;
        return a < 0 ? a + TwoPi : a;
    }

    /// <summary>Moves <paramref name="current"/> towards <paramref name="target"/> by at most <paramref name="maxDelta"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double MoveTowards(double current, double target, double maxDelta)
    {
        double d = target - current;
        return Math.Abs(d) <= maxDelta ? target : current + Math.Sign(d) * maxDelta;
    }

    /// <summary>Exact discretisation of a first order lag: <c>x += (target - x)(1 - e^(-dt/τ))</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double FirstOrderLag(double current, double target, double timeConstant, double dt) =>
        timeConstant <= 0 ? target : current + (target - current) * (1.0 - Math.Exp(-dt / timeConstant));

    /// <summary>Smooth sign-like saturation used for friction regularisation (x / (|x| + ε) is too soft).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SoftSaturate(double x, double scale) => Math.Tanh(x / scale);
}
