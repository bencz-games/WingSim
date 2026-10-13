using WingSim.Core.Mathematics;

namespace WingSim.Physics.RigidBody;

/// <summary>Mass and inertia tensor about the centre of gravity, in body axes.</summary>
/// <remarks>
/// Immutable: the flight model rebuilds it when fuel or payload change, so the integrator sees one consistent set for
/// the whole step. The inverse is computed once here because the Euler equation needs it at every RK stage.
/// </remarks>
public readonly struct MassProperties
{
    /// <summary>Total mass, kg.</summary>
    public double Mass { get; }

    /// <summary>Inertia tensor about the CG in body axes, kg·m².</summary>
    public Mat3d Inertia { get; }

    /// <summary>Inverse of <see cref="Inertia"/>, precomputed for the rotational equation of motion.</summary>
    public Mat3d InverseInertia { get; }

    /// <summary>Creates the mass properties; the inertia tensor must be invertible.</summary>
    /// <param name="mass">Total mass, kg (positive).</param>
    /// <param name="inertia">Inertia tensor about the CG, body axes, kg·m².</param>
    public MassProperties(double mass, in Mat3d inertia)
    {
        if (mass <= 0)
            throw new ArgumentOutOfRangeException(nameof(mass), "Mass must be positive.");
        Mass = mass;
        Inertia = inertia;
        InverseInertia = inertia.Inverted();
    }
}

/// <summary>Force and moment about the CG, both in body axes.</summary>
/// <remarks>
/// Every force-producing component accumulates into one wrench per RK stage; forces applied away from the CG add their
/// moment through <see cref="AddForceAtPoint"/>, which is how asymmetric thrust or a single main gear produces yaw.
/// </remarks>
public struct Wrench
{
    /// <summary>Resultant force, body axes, N.</summary>
    public Vec3d Force { get; set; }

    /// <summary>Resultant moment about the CG, body axes, N·m.</summary>
    public Vec3d Moment { get; set; }

    /// <summary>Creates a wrench from a force and a moment about the CG (body axes).</summary>
    /// <param name="force">Force, N.</param>
    /// <param name="moment">Moment about the CG, N·m.</param>
    public Wrench(Vec3d force, Vec3d moment)
    {
        Force = force;
        Moment = moment;
    }

    /// <summary>Adds a force applied at <paramref name="pointBody"/> (offset from CG, body axes).</summary>
    /// <param name="forceBody">Force, body axes, N.</param>
    /// <param name="pointBody">Point of application relative to the CG, body axes, m.</param>
    public void AddForceAtPoint(Vec3d forceBody, Vec3d pointBody)
    {
        Force += forceBody;
        Moment += Vec3d.Cross(pointBody, forceBody);
    }

    /// <summary>Adds another wrench about the same CG.</summary>
    /// <param name="other">Wrench to add.</param>
    public void Add(in Wrench other)
    {
        Force += other.Force;
        Moment += other.Moment;
    }

    /// <summary>Sum of two wrenches about the same CG.</summary>
    /// <param name="a">First wrench.</param>
    /// <param name="b">Second wrench.</param>
    /// <returns>The component-wise sum.</returns>
    public static Wrench operator +(Wrench a, Wrench b) => new(a.Force + b.Force, a.Moment + b.Moment);
}
