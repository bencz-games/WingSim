using WingSim.Sdk.Variables;

namespace WingSim.Simulation;

/// <summary>Phase of flight the exterior light switches are set up for (<see cref="ExteriorLightSwitches.ApplyDefaults"/>).</summary>
public enum LightingPhase
{
    /// <summary>At the gate or parked: position and beacon only (beacon with engines running).</summary>
    Parked,

    /// <summary>Taxiing: plus taxi and logo lights.</summary>
    Taxi,

    /// <summary>Lined up on the runway / take-off: everything for take-off (landing, turnoff, taxi, strobes, logo).</summary>
    Runway,

    /// <summary>Approach and landing below 10 000 ft: as for take-off.</summary>
    Approach,

    /// <summary>Climb/cruise above 10 000 ft: position, strobes and beacon.</summary>
    Cruise,
}

/// <summary>
/// Standard exterior-light switch variables (the cockpit's light panel) shared by the input bindings,
/// start-up presets and aircraft packages. A package declares the ones its airplane has (variables.json)
/// and maps them to lamps in lights.json; switches a package lacks are simply ignored here.
/// </summary>
public static class ExteriorLightSwitches
{
    public const string Nav = "lights.nav";
    public const string Strobe = "lights.strobe";
    public const string Beacon = "lights.beacon";
    public const string LandingL = "lights.landing.L";
    public const string LandingR = "lights.landing.R";
    public const string TurnoffL = "lights.turnoff.L";
    public const string TurnoffR = "lights.turnoff.R";
    public const string Taxi = "lights.taxi";
    public const string Logo = "lights.logo";
    public const string Wing = "lights.wing";

    /// <summary>Every standard switch, in panel order.</summary>
    public static IReadOnlyList<string> All { get; } = [Nav, Strobe, Beacon, LandingL, LandingR, TurnoffL, TurnoffR, Taxi, Logo, Wing];

    /// <summary>
    /// Sets the switches the way a crew would for <paramref name="phase"/> (typical airline SOP: beacon
    /// whenever an engine runs; strobes and landing lights on entering the runway; landing, turnoff and taxi
    /// lights on approach; logo lights below 10 000 ft). Without a running engine only the position lights
    /// are on (ground power). The wing lights stay off: they are for ice inspection.
    /// </summary>
    public static void ApplyDefaults(VariableBus bus, LightingPhase phase)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bool engines = AnyEngineRunning(bus);
        bool takeoffOrLanding = engines && phase is LightingPhase.Runway or LightingPhase.Approach;
        Set(bus, Nav, true);
        Set(bus, Beacon, engines);
        Set(bus, Strobe, engines && phase is LightingPhase.Runway or LightingPhase.Approach or LightingPhase.Cruise);
        Set(bus, LandingL, takeoffOrLanding);
        Set(bus, LandingR, takeoffOrLanding);
        Set(bus, TurnoffL, takeoffOrLanding);
        Set(bus, TurnoffR, takeoffOrLanding);
        Set(bus, Taxi, engines && phase is LightingPhase.Taxi or LightingPhase.Runway or LightingPhase.Approach);
        Set(bus, Logo, engines && phase is LightingPhase.Taxi or LightingPhase.Runway or LightingPhase.Approach);
        Set(bus, Wing, false);
    }

    /// <summary>Whether any <c>engines.N.running</c> variable (N = 1…8) is set; true when the package has no engine outputs.</summary>
    public static bool AnyEngineRunning(VariableBus bus)
    {
        ArgumentNullException.ThrowIfNull(bus);
        bool any = false;
        for (int i = 1; i <= 8; i++)
        {
            if (!bus.TryResolve($"engines.{i}.running", out var handle))
                continue;
            if (bus[handle] >= 0.5)
                return true;
            any = true;
        }
        return !any;
    }

    private static void Set(VariableBus bus, string name, bool on)
    {
        if (bus.TryResolve(name, out var handle))
            bus[handle] = on ? 1 : 0;
    }
}
