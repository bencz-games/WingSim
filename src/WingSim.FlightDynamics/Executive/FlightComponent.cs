using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Auxiliary;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Executive;

/// <summary>Quantities that are constant during one fixed step (evaluated at the start-of-step state).</summary>
public sealed class StepContext
{
    public double Dt { get; internal set; }
    public double Time { get; internal set; }
    public AtmosphereSample Air { get; internal set; }

    /// <summary>Wind (air velocity) in NED, m/s.</summary>
    public Vec3d WindNed { get; internal set; }

    /// <summary>Rotation NED → ECEF at the current position (constant over a step).</summary>
    public Quatd NedToEcef { get; internal set; }

    /// <summary>
    /// Orthometric height of the CG (above mean sea level), m: the ellipsoidal height minus
    /// <see cref="GeoidUndulation"/>. The atmosphere, the wind and the engines' altitude schedules use this one.
    /// </summary>
    public double AltitudeMsl { get; internal set; }

    /// <summary>Geoid undulation N below the CG at the start of the step (mean sea level above the ellipsoid), m.</summary>
    public double GeoidUndulation { get; internal set; }

    public double HeightAboveGround { get; internal set; }

    /// <summary>Centre of gravity in datum coordinates (moves with fuel burn).</summary>
    public Vec3d Cg { get; internal set; }

    public double Mass { get; internal set; }

    /// <summary>Inverse inertia tensor about the CG, body axes (contact models: effective mass at a point).</summary>
    public Mat3d InverseInertia { get; internal set; } = Mat3d.Identity;

    public IGroundProvider Ground { get; internal set; } = null!;

    /// <summary>True airspeed of the CG (velocity relative to the air mass), m/s.</summary>
    public double TrueAirspeed { get; internal set; }

    /// <summary>
    /// Flight conditions at the CG at the start of the step (Mach, q̄, CAS, EAS, α, β, TAT), consistent with
    /// <see cref="TrueAirspeed"/>. Slow dynamics (engines, gear drag) read these instead of recomputing them.
    /// </summary>
    public AirData AirData { get; internal set; }

    /// <summary>False once every tank is empty: engines flame out.</summary>
    public bool FuelAvailable { get; internal set; } = true;

    /// <summary>
    /// The true end-of-step state the sensors measure (<see cref="Sensors.SensorFrame"/>), filled before the components'
    /// <c>PostStep</c>; null when the aircraft has no sensor component.
    /// </summary>
    public Sensors.SensorFrame? Sensors { get; internal set; }

    /// <summary>The radio navigation environment (navaids, line of sight), or null: the receivers then read no signal.</summary>
    public Core.Navigation.IRadioEnvironment? Radio { get; internal set; }
}

/// <summary>Everything a component needs to compute its loads for one integrator stage.</summary>
public readonly ref struct LoadContext
{
    public LoadContext(in RigidBodyState state, StepContext env, Vec3d airVelocityBody, Vec3d angularRateBody)
    {
        State = state;
        Step = env;
        AirVelocityBody = airVelocityBody;
        AngularRateBody = angularRateBody;
    }

    public RigidBodyState State { get; }
    public StepContext Step { get; }

    /// <summary>Velocity of the CG relative to the air mass, body axes (wind removed).</summary>
    public Vec3d AirVelocityBody { get; }

    /// <summary>Angular rate relative to the Earth, body axes.</summary>
    public Vec3d AngularRateBody { get; }

    /// <summary>Datum position → CG-relative body vector.</summary>
    public Vec3d FromCg(Vec3d datumPosition) => datumPosition - Step.Cg;

    /// <summary>Air-relative velocity of a point given in datum coordinates (rigid-body kinematics).</summary>
    public Vec3d AirVelocityAt(Vec3d datumPosition) => AirVelocityBody + Vec3d.Cross(AngularRateBody, FromCg(datumPosition));
}

/// <summary>
/// A piece of the flight model (wing, engine, strut…). Lifecycle per fixed step:
/// <see cref="PreStep"/> → (<see cref="AddLoads"/> × 4 RK stages) → <see cref="PostStep"/>.
/// Components talk to the rest of the aircraft only through the variable bus.
/// </summary>
public abstract class FlightComponent
{
    protected FlightComponent(string name) => Name = name;

    public string Name { get; }

    /// <summary>Register outputs and resolve inputs. Called once, before the bus is frozen.</summary>
    public abstract void Bind(VariableBus bus);

    /// <summary>Slow dynamics (spool-up, actuators, wheel spin). Called once per step before integration.</summary>
    public virtual void PreStep(StepContext env, in RigidBodyState state)
    {
    }

    /// <summary>Adds loads about the CG in body axes. Must not mutate state unless <paramref name="isFirstStage"/>.</summary>
    public abstract void AddLoads(in LoadContext ctx, ref Wrench loads, bool isFirstStage);

    /// <summary>Publish outputs, detect events. Called once per step after integration.</summary>
    public virtual void PostStep(StepContext env, in RigidBodyState state)
    {
    }

    /// <summary>
    /// Clears latched damage (collapsed gear, strikes, overstress, crash) when the aircraft is placed for a
    /// new flight: a reset is a fresh, serviceable airframe.
    /// </summary>
    public virtual void Repair()
    {
    }

    /// <summary>
    /// A new flight (JSBSim's <c>InitModel</c> on a reset): every internal dynamic state (lags, filters, separation, modal
    /// states, spool, histories) back to what it was right after <see cref="Bind"/>, so a placed aircraft is bit for bit an
    /// aircraft that was just created. Bus outputs are rewritten by the next step.
    /// </summary>
    public virtual void Reset()
    {
    }

    /// <summary>Spinning parts (fans, rotors) for gyroscopic coupling, body axes.</summary>
    public virtual Vec3d AngularMomentumBody => Vec3d.Zero;

    /// <summary>Fuel demand during the last step, kg/s (engines).</summary>
    public virtual double FuelFlow => 0.0;

    internal static Vec3d Vec(double[] a) => a.Length == 3
        ? new Vec3d(a[0], a[1], a[2])
        : throw new FormatException("Expected a 3-component vector.");
}
