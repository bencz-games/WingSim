using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Control;
using WingSim.Sdk.Scripting;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// Base of the measuring components (research 14 A4 decision 1): the physics of a measurement — the pressure at a port,
/// the angle of a vane, the specific force at an inertial unit, the first radar return — computed from the true state
/// after each step (<see cref="SensorFrame"/>) and published on the bus as the raw signal a real sensor delivers.
/// The avionics that turn those signals into air data, attitude and navigation (and vote, monitor and flag them) are
/// package scripts. A sensor adds no load; it never changes the flight.
/// </summary>
public abstract class SensorComponent : FlightComponent
{
    /// <summary>Creates a sensor component.</summary>
    /// <param name="name">Component name.</param>
    protected SensorComponent(string name) : base(name)
    {
    }

    /// <inheritdoc />
    public sealed override void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage)
    {
    }

    /// <inheritdoc />
    public sealed override void PostStep(StepContext env, in RigidBodyState state)
    {
        if (env.Sensors is { } frame)
            Measure(env, frame);
    }

    /// <summary>Measures the end-of-step truth and publishes the readings.</summary>
    /// <param name="env">The step's environment (ground, radio, atmosphere).</param>
    /// <param name="frame">The true state at the end of the step.</param>
    protected abstract void Measure(StepContext env, SensorFrame frame);

    /// <summary>A failure variable registered by this component (0 = serviceable).</summary>
    /// <param name="bus">The aircraft's bus.</param>
    /// <param name="name">Variable name under <c>failures.</c>.</param>
    /// <param name="description">One line for the instructor station.</param>
    /// <returns>The variable.</returns>
    protected VarRef RegisterFailure(VariableBus bus, string name, string description) =>
        new(bus, bus.Register(name, "", 0, Name, description));

    /// <summary>A <see cref="Sensor"/> stage bound to a failure variable (the A1 failure modes).</summary>
    /// <param name="bus">The aircraft's bus.</param>
    /// <param name="failureVar">Failure variable name; empty for none.</param>
    /// <param name="seed">Noise seed.</param>
    /// <param name="description">Description of the failure variable.</param>
    /// <returns>The sensor stage.</returns>
    protected Sensor CreateSensorStage(VariableBus bus, string failureVar, ulong seed, string description)
    {
        var sensor = new Sensor(0, seed);
        if (failureVar.Length > 0)
            sensor.BindFailure(RegisterFailure(bus, failureVar, description));
        return sensor;
    }

    /// <summary>Unit vector from a JSON array, or the default.</summary>
    /// <param name="a">The array (3 numbers) or null.</param>
    /// <param name="fallback">Default vector.</param>
    /// <returns>The normalised vector.</returns>
    internal static Vec3d Unit(double[]? a, Vec3d fallback) =>
        a is { Length: 3 } ? Vec(a).Normalized() : fallback;

    /// <summary>A stable 64-bit seed from a component name and an index (FNV-1a).</summary>
    /// <param name="name">Name.</param>
    /// <param name="salt">Extra word.</param>
    /// <returns>The seed.</returns>
    internal static ulong Seed(string name, ulong salt)
    {
        ulong h = 0xCBF2_9CE4_8422_2325UL ^ salt;
        foreach (char c in name)
            h = (h ^ c) * 0x0000_0100_0000_01B3UL;
        return h == 0 ? 1 : h;
    }
}
