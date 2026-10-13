using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Initialization;
using WingSim.Packages;
using WingSim.Simulation;
using WingSim.World;

namespace WingSim.Tests;

/// <summary>
/// Any aircraft package on the flat test airport with a simple autopilot, for packages whose cockpit differs from
/// the 737's (number of power levers, pitch trim in degrees on an elevator). Every power lever is set directly.
/// </summary>
public sealed class PackageHarness : IDisposable
{
    public const double Dt = 1.0 / 240.0;
    public static readonly GeodeticPosition Airport = SimHarness.Airport;

    public PackageHarness(string id)
    {
        World = new FlatAirportWorld(Airport, fieldElevation: 0);
        World.AddRunway(new Runway("09", Airport, Math.PI / 2, 4000, 60));
        Package = AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", id));
        Aircraft = AircraftEntity.Create(Package, World, new AtmosphereModel(), new WindModel());
        Engines = Package.Manifest.Cockpit?.Engines ?? 2;
        if (Package.Manifest.Cockpit?.TrimRange is { Length: 2 } range)
            (TrimMin, TrimMax) = (range[0], range[1]);
    }

    public FlatAirportWorld World { get; }
    public AircraftPackage Package { get; }
    public AircraftEntity Aircraft { get; }
    public int Engines { get; }
    public double TrimMin { get; }
    public double TrimMax { get; } = 17;

    public double this[string variable] { get => Aircraft.Instance.Variables[variable]; set => Aircraft.Instance.Variables[variable] = value; }

    public bool Has(string variable) => Aircraft.Instance.Variables.TryResolve(variable, out _);

    /// <summary>Applies the package's start state (startStates) for a start situation.</summary>
    public void ApplyStartState(string start)
    {
        if (!Package.Manifest.StartStates.TryGetValue(start, out var state))
            return;
        foreach (var (name, value) in state)
        {
            if (Has(name))
                this[name] = value;
        }
    }

    public double Throttle
    {
        set
        {
            for (int n = 1; n <= Engines; n++)
                this[$"controls.throttle.{n}"] = value;
        }
    }

    public void Run(double seconds, Action? perStep = null)
    {
        for (int i = 0; i < (int)Math.Round(seconds / Dt); i++)
        {
            perStep?.Invoke();
            Aircraft.Step(Dt);
        }
    }

    public double DistanceFromOrigin => World.Frame.EcefToLocal(Aircraft.State.PositionEcef) is var p ? Math.Sqrt(p.X * p.X + p.Y * p.Y) : 0;

    public TrimResult Trim(double altitudeM, TrimSpeed speed, double gammaRad = 0, bool gearDown = false, double? mass = null) =>
        Aircraft.PlaceInAir(Airport with { Height = altitudeM }, Math.PI / 2, speed, gammaRad, gearDown, mass, 0.04, 0.6);

    // ---- Simple autopilot ----------------------------------------------------------------------------
    private double _speedIntegral;

    public void HoldPitch(double targetPitchDeg, bool autoTrim = true)
    {
        double err = targetPitchDeg - this["attitude.pitch_deg"];
        double cmd = Math.Clamp(0.08 * err - 0.15 * this["motion.q_dps"], -1, 1);
        this["controls.pitch"] = cmd;
        if (autoTrim)
            this["controls.stab_trim"] = Math.Clamp(this["controls.stab_trim"] + cmd * 1.0 * Dt, TrimMin, TrimMax);
        HoldWingsLevel();
    }

    public void HoldWingsLevel() =>
        this["controls.roll"] = Math.Clamp(-0.05 * this["attitude.roll_deg"] - 0.08 * this["motion.p_dps"], -1, 1);

    public void HoldAltitudeAndSpeed(double altitudeM, double iasKt, double maxPitchDeg = 15, bool autoThrottle = true)
    {
        double h = this["airdata.altitude_msl_m"];
        double vs = this["airdata.vs_fpm"] / 196.85;
        double targetVs = Math.Clamp((altitudeM - h) * 0.08, -10, 10);
        HoldPitch(Math.Clamp(this["attitude.pitch_deg"] + (targetVs - vs) * 0.6, -10, maxPitchDeg));
        if (!autoThrottle)
            return;
        double err = iasKt - this["airdata.ias_kt"];
        _speedIntegral = Math.Clamp(_speedIntegral + err * Dt * 0.01, -1, 1);
        Throttle = Math.Clamp(0.5 + 0.04 * err + _speedIntegral, 0, 1);
    }

    public void Rotate(double targetPitchDeg)
    {
        double err = targetPitchDeg - this["attitude.pitch_deg"];
        this["controls.pitch"] = Math.Clamp(0.35 + 0.25 * err - 0.12 * this["motion.q_dps"], -1, 1);
        HoldWingsLevel();
    }

    public double IasKt => this["airdata.ias_kt"];
    public double TasKt => this["airdata.tas_mps"] * Units.MpsToKnots;

    public void Dispose() => Aircraft.Dispose();
}
