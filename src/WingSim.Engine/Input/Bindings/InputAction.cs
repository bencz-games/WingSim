namespace WingSim.Engine.Input.Bindings;

/// <summary>
/// Every bindable command. Values are persisted by name (settings.json), so members may be reordered or
/// added freely; a renamed member loses its user binding and falls back to the default.
/// </summary>
public enum InputAction
{
    // Flight controls (held).
    PitchDown,
    PitchUp,
    PitchCentre,
    RollLeft,
    RollRight,
    YawLeft,
    YawRight,
    TillerLeft,
    TillerRight,
    ThrottleIncrease,
    ThrottleDecrease,
    ThrottleIdle,
    ThrottleToga,
    Reverse,
    FlapsUp,
    FlapsRetractStep,
    FlapsExtendStep,
    FlapsFull,
    GearToggle,
    Speedbrake,
    SpeedbrakeArm,
    Brakes,
    ParkingBrake,
    TrimNoseDown,
    TrimNoseUp,
    RudderTrimLeft,
    RudderTrimRight,
    RudderTrimCentre,

    // Exterior lights.
    LandingLights,
    AllExteriorLights,
    NavLights,
    StrobeLights,
    BeaconLight,
    TaxiLight,
    TurnoffLights,
    LogoLights,
    WingLights,

    // Simulator.
    Menu,
    Pause,
    DebugOverlay,
    NextCamera,
    ResetRunway,
    ResetApproach,
    TimeForward,
    TimeBack,
    Screenshot,
    AirportLights,

    // Graphics / diagnostics.
    CycleAntiAliasing,
    ToggleVSync,
    ExposureDebug,
    CycleTonemapper,
}

/// <summary>Groups for the binding editor.</summary>
public enum InputCategory
{
    FlightControls,
    Lights,
    Simulator,
    Diagnostics,
}

/// <summary>Display names and categories of <see cref="InputAction"/> for the binding editor.</summary>
public static class InputActions
{
    private static readonly InputAction[] All = Enum.GetValues<InputAction>();

    /// <summary>Every action, in declaration order.</summary>
    public static ReadOnlySpan<InputAction> Values => All;

    public static int Count => All.Length;

    /// <summary>Editor category of an action.</summary>
    public static InputCategory CategoryOf(InputAction action) => action switch
    {
        <= InputAction.TrimNoseUp => InputCategory.FlightControls,
        <= InputAction.WingLights => InputCategory.Lights,
        <= InputAction.AirportLights => InputCategory.Simulator,
        _ => InputCategory.Diagnostics,
    };

    /// <summary>Human-readable label.</summary>
    public static string Label(InputAction action) => action switch
    {
        InputAction.PitchDown => "Pitch down (nose down)",
        InputAction.PitchUp => "Pitch up (nose up)",
        InputAction.PitchCentre => "Centre the column (keyboard hold mode)",
        InputAction.RollLeft => "Roll left",
        InputAction.RollRight => "Roll right",
        InputAction.YawLeft => "Rudder left",
        InputAction.YawRight => "Rudder right",
        InputAction.TillerLeft => "Nose-wheel tiller left",
        InputAction.TillerRight => "Nose-wheel tiller right",
        InputAction.ThrottleIncrease => "Thrust increase",
        InputAction.ThrottleDecrease => "Thrust decrease",
        InputAction.ThrottleIdle => "Thrust idle",
        InputAction.ThrottleToga => "Thrust TO/GA",
        InputAction.Reverse => "Reverse thrust (hold)",
        InputAction.FlapsUp => "Flaps up",
        InputAction.FlapsRetractStep => "Flaps retract one detent",
        InputAction.FlapsExtendStep => "Flaps extend one detent",
        InputAction.FlapsFull => "Flaps full",
        InputAction.GearToggle => "Landing gear up/down",
        InputAction.Speedbrake => "Speedbrake lever: one detent out (DOWN → ARMED → FLT DET → UP)",
        InputAction.SpeedbrakeArm => "Speedbrake lever: one detent in (UP → FLT DET → ARMED → DOWN)",
        InputAction.Brakes => "Wheel brakes (hold)",
        InputAction.ParkingBrake => "Parking brake",
        InputAction.TrimNoseDown => "Pitch trim nose down",
        InputAction.TrimNoseUp => "Pitch trim nose up",
        InputAction.RudderTrimLeft => "Rudder trim left",
        InputAction.RudderTrimRight => "Rudder trim right",
        InputAction.RudderTrimCentre => "Rudder trim centre",
        InputAction.LandingLights => "Landing lights",
        InputAction.AllExteriorLights => "All exterior lights",
        InputAction.NavLights => "Navigation lights",
        InputAction.StrobeLights => "Strobe lights",
        InputAction.BeaconLight => "Beacon",
        InputAction.TaxiLight => "Taxi light",
        InputAction.TurnoffLights => "Runway turnoff lights",
        InputAction.LogoLights => "Logo lights",
        InputAction.WingLights => "Wing lights",
        InputAction.Menu => "Menu / back",
        InputAction.Pause => "Pause",
        InputAction.DebugOverlay => "Debug overlay",
        InputAction.NextCamera => "Next camera",
        InputAction.ResetRunway => "Reset to runway",
        InputAction.ResetApproach => "Reset to approach",
        InputAction.TimeForward => "Time +30 min",
        InputAction.TimeBack => "Time −30 min",
        InputAction.Screenshot => "Screenshot",
        InputAction.AirportLights => "Airport lighting mode",
        InputAction.CycleAntiAliasing => "Cycle anti-aliasing",
        InputAction.ToggleVSync => "VSync on/off",
        InputAction.ExposureDebug => "Exposure debug view",
        InputAction.CycleTonemapper => "Cycle tonemapper",
        _ => action.ToString(),
    };

    public static string Label(InputCategory category) => category switch
    {
        InputCategory.FlightControls => "Flight controls",
        InputCategory.Lights => "Exterior lights",
        InputCategory.Simulator => "Simulator",
        _ => "Diagnostics",
    };
}
