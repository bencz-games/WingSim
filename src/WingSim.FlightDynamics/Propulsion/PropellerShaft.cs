using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>What the pitch-change mechanism is asked to do (published by the engine as <c>engines.N.prop_mode</c>).</summary>
public enum PropellerMode
{
    /// <summary>Constant speed: the governor moves the blades to hold <c>prop_rpm_cmd</c> (never below the flight low-pitch stop).</summary>
    Governing = 0,

    /// <summary>Beta (ground) range: the blade angle follows <c>prop_beta_cmd</c>; only an overspeed governor remains.</summary>
    Beta = 1,

    /// <summary>Feathering pump drives the blades to the feather angle (also the NTS / autofeather action).</summary>
    Feather = 2,
}

/// <summary>
/// The shaft interface between an engine and its propeller, through the variable bus (components only talk
/// through the bus). For engine index N:
/// <list type="bullet">
/// <item>engine → propeller: <c>engines.N.shaft_torque_nm</c> (torque delivered to the propeller shaft, after the
/// reduction gear), <c>engines.N.drive_inertia</c> (engine rotor inertia reflected to the propeller shaft),
/// <c>engines.N.prop_mode</c>, <c>engines.N.prop_rpm_cmd</c>, <c>engines.N.prop_beta_cmd</c> and
/// <c>engines.N.hold_steady</c> (trim: jump to the steady operating point);</item>
/// <item>propeller → engine: <c>engines.N.prop_rpm</c> (shaft speed) and <c>engines.N.prop_torque_nm</c> (aerodynamic
/// torque absorbed).</item>
/// </list>
/// The engine must be listed before its propeller in <c>flight_model.json</c>, so the torque it computes from
/// the last shaft speed is used in the same step.
/// </summary>
public static class PropellerShaft
{
    public static string ShaftTorque(int index) => $"engines.{index}.shaft_torque_nm";
    public static string DriveInertia(int index) => $"engines.{index}.drive_inertia";
    public static string Mode(int index) => $"engines.{index}.prop_mode";
    public static string RpmCommand(int index) => $"engines.{index}.prop_rpm_cmd";
    public static string BetaCommand(int index) => $"engines.{index}.prop_beta_cmd";
    public static string HoldSteady(int index) => $"engines.{index}.hold_steady";
    public static string Rpm(int index) => $"engines.{index}.prop_rpm";
    public static string AeroTorque(int index) => $"engines.{index}.prop_torque_nm";
    public static string Thrust(int index) => $"engines.{index}.prop_thrust_n";

    /// <summary>Handles of the engine side of the interface (registered by the engine with itself as owner).</summary>
    public readonly record struct DriverHandles(VarHandle Torque, VarHandle Inertia, VarHandle Mode, VarHandle RpmCommand,
        VarHandle BetaCommand, VarHandle HoldSteady, VarHandle PropRpm, VarHandle PropTorque, VarHandle PropThrust);

    /// <summary>Registers the engine side; the propeller's outputs are declared too so the engine can read them.</summary>
    public static DriverHandles RegisterDriver(VariableBus bus, int index, string owner, double rpmCommand, double inertia)
    {
        ArgumentNullException.ThrowIfNull(bus);
        return new DriverHandles(
            bus.Register(ShaftTorque(index), "N·m", 0, owner, "Torque delivered to the propeller shaft"),
            bus.Register(DriveInertia(index), "kg·m²", inertia, owner, "Engine rotor inertia reflected to the propeller shaft"),
            bus.Register(Mode(index), "enum", 0, owner, "Pitch control: 0 governing, 1 beta, 2 feather"),
            bus.Register(RpmCommand(index), "rpm", rpmCommand, owner, "Governed propeller speed"),
            bus.Register(BetaCommand(index), "deg", 0, owner, "Blade angle command in the beta range"),
            bus.Register(HoldSteady(index), "bool", 0, owner, "Trim: jump to the steady operating point"),
            bus.Register(Rpm(index), "rpm", rpmCommand),
            bus.Register(AeroTorque(index), "N·m"),
            bus.Register(Thrust(index), "N"));
    }
}
