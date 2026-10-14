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

    // Engines: lever selection (E, then 1..4 or E), per-lever thrust and reverse, detents, start controls.
    EngineSelect,
    EngineSelect1,
    EngineSelect2,
    EngineSelect3,
    EngineSelect4,
    EngineSelectAll,
    ThrottleDetentUp,
    ThrottleDetentDown,
    ReverseToggleSelected,
    Throttle1Increase,
    Throttle1Decrease,
    Throttle2Increase,
    Throttle2Decrease,
    Throttle3Increase,
    Throttle3Decrease,
    Throttle4Increase,
    Throttle4Decrease,
    Reverse1,
    Reverse2,
    Reverse3,
    Reverse4,
    EngineControlToggle1,
    EngineControlToggle2,
    EngineControlToggle3,
    EngineControlToggle4,
    EngineControlNext1,
    EngineControlNext2,
    EngineControlNext3,
    EngineControlNext4,
    EngineControlPrev1,
    EngineControlPrev2,
    EngineControlPrev3,
    EngineControlPrev4,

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
    Engines,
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
        <= InputAction.RudderTrimCentre => InputCategory.FlightControls,
        <= InputAction.EngineControlPrev4 => InputCategory.Engines,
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
        InputAction.ThrottleIncrease => "Thrust increase (selected levers)",
        InputAction.ThrottleDecrease => "Thrust decrease (selected levers)",
        InputAction.ThrottleIdle => "Thrust idle (selected levers)",
        InputAction.ThrottleToga => "Thrust TO/GA (selected levers)",
        InputAction.Reverse => "Reverse thrust (hold, selected levers)",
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
        InputAction.EngineSelect => "Select engines (then 1–4, or again for all)",
        InputAction.EngineSelect1 => "…engine 1 (after Select engines)",
        InputAction.EngineSelect2 => "…engine 2 (after Select engines)",
        InputAction.EngineSelect3 => "…engine 3 (after Select engines)",
        InputAction.EngineSelect4 => "…engine 4 (after Select engines)",
        InputAction.EngineSelectAll => "…all engines (after Select engines)",
        InputAction.ThrottleDetentUp => "Thrust levers: next detent up (TO/GA without detents)",
        InputAction.ThrottleDetentDown => "Thrust levers: next detent down (idle without detents)",
        InputAction.ReverseToggleSelected => "Reverse thrust on/off (selected levers)",
        InputAction.Throttle1Increase => "Thrust lever 1 increase",
        InputAction.Throttle1Decrease => "Thrust lever 1 decrease",
        InputAction.Throttle2Increase => "Thrust lever 2 increase",
        InputAction.Throttle2Decrease => "Thrust lever 2 decrease",
        InputAction.Throttle3Increase => "Thrust lever 3 increase",
        InputAction.Throttle3Decrease => "Thrust lever 3 decrease",
        InputAction.Throttle4Increase => "Thrust lever 4 increase",
        InputAction.Throttle4Decrease => "Thrust lever 4 decrease",
        InputAction.Reverse1 => "Reverse thrust engine 1 (hold)",
        InputAction.Reverse2 => "Reverse thrust engine 2 (hold)",
        InputAction.Reverse3 => "Reverse thrust engine 3 (hold)",
        InputAction.Reverse4 => "Reverse thrust engine 4 (hold)",
        InputAction.EngineControlToggle1 => "Engine 1 start lever / master (toggle)",
        InputAction.EngineControlToggle2 => "Engine 2 start lever / master (toggle)",
        InputAction.EngineControlToggle3 => "Engine 3 start lever / master (toggle)",
        InputAction.EngineControlToggle4 => "Engine 4 start lever / master (toggle)",
        InputAction.EngineControlNext1 => "Engine 1 start selector: next position",
        InputAction.EngineControlNext2 => "Engine 2 start selector: next position",
        InputAction.EngineControlNext3 => "Engine 3 start selector: next position",
        InputAction.EngineControlNext4 => "Engine 4 start selector: next position",
        InputAction.EngineControlPrev1 => "Engine 1 start selector: previous position",
        InputAction.EngineControlPrev2 => "Engine 2 start selector: previous position",
        InputAction.EngineControlPrev3 => "Engine 3 start selector: previous position",
        InputAction.EngineControlPrev4 => "Engine 4 start selector: previous position",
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

    /// <summary>
    /// The second key of the engine-select chord (E, then 1..4 or E within a second): it only acts after
    /// <see cref="InputAction.EngineSelect"/>, so sharing a key with an ordinary action (1 and 2 are also the flap
    /// keys) is not a conflict.
    /// </summary>
    public static bool IsChordSecond(InputAction action) => action is >= InputAction.EngineSelect1 and <= InputAction.EngineSelectAll;

    /// <summary>
    /// Actions without a default key: per-lever thrust and reverse and the per-engine start controls are for quadrant
    /// buttons; the keyboard reaches them through the engine selection and the Engines menu.
    /// </summary>
    public static bool UnboundByDefault(InputAction action) =>
        action is >= InputAction.ReverseToggleSelected and <= InputAction.EngineControlPrev4;

    /// <summary>The lever (0-based) of a per-lever action, or −1.</summary>
    public static int LeverOf(InputAction action) => action switch
    {
        >= InputAction.EngineSelect1 and <= InputAction.EngineSelect4 => action - InputAction.EngineSelect1,
        >= InputAction.Throttle1Increase and <= InputAction.Throttle4Decrease => (action - InputAction.Throttle1Increase) / 2,
        >= InputAction.Reverse1 and <= InputAction.Reverse4 => action - InputAction.Reverse1,
        >= InputAction.EngineControlToggle1 and <= InputAction.EngineControlToggle4 => action - InputAction.EngineControlToggle1,
        >= InputAction.EngineControlNext1 and <= InputAction.EngineControlNext4 => action - InputAction.EngineControlNext1,
        >= InputAction.EngineControlPrev1 and <= InputAction.EngineControlPrev4 => action - InputAction.EngineControlPrev1,
        _ => -1,
    };

    public static string Label(InputCategory category) => category switch
    {
        InputCategory.FlightControls => "Flight controls",
        InputCategory.Engines => "Engines",
        InputCategory.Lights => "Exterior lights",
        InputCategory.Simulator => "Simulator",
        _ => "Diagnostics",
    };
}
