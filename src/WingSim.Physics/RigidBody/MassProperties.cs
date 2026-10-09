using WingSim.Core.Mathematics;

namespace WingSim.Physics.RigidBody;

/// <summary>Mass and inertia tensor about the centre of gravity, in body axes.</summary>
public readonly struct MassProperties
{
    public double Mass { get; }
    public Mat3d Inertia { get; }
    public Mat3d InverseInertia { get; }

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
public struct Wrench
{
    public Vec3d Force { get; set; }
    public Vec3d Moment { get; set; }

    public Wrench(Vec3d force, Vec3d moment)
    {
        Force = force;
        Moment = moment;
    }

    /// <summary>Adds a force applied at <paramref name="pointBody"/> (offset from CG, body axes).</summary>
    public void AddForceAtPoint(Vec3d forceBody, Vec3d pointBody)
    {
        Force += forceBody;
        Moment += Vec3d.Cross(pointBody, forceBody);
    }

    public void Add(in Wrench other)
    {
        Force += other.Force;
        Moment += other.Moment;
    }

    public static Wrench operator +(Wrench a, Wrench b) => new(a.Force + b.Force, a.Moment + b.Moment);
}
