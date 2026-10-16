using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Analysis;
using WingSim.Packages;
using WingSim.Simulation;
using WingSim.World;

namespace WingSim.Tests;

/// <summary>
/// Creates an aircraft (the 737 MAX 8 unless a package id is given) on a flat airport and runs it with optional simple
/// autopilot loops.
/// </summary>
public sealed class SimHarness : IDisposable
{
    public const double Dt = 1.0 / 240.0;
    public static readonly GeodeticPosition Airport = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);
    public const string DefaultPackage = "b737-max8";

    public SimHarness() : this(0, new AtmosphereModel(), new WindModel(), 3000)
    {
    }

    /// <summary>The default harness stepped at <paramref name="stepHz"/> instead of 240 Hz (step-convergence tests).</summary>
    public SimHarness(int stepHz) : this(Airport, Math.PI / 2, 0, new AtmosphereModel(), new WindModel(), 3000, stepHz)
    {
    }

    /// <summary>
    /// A 737 MAX 8 at an airport whose field is <paramref name="fieldElevation"/> m above MSL (the runway is
    /// paved for <paramref name="runwayLength"/> m from the airport origin), in the given atmosphere and wind.
    /// </summary>
    public SimHarness(double fieldElevation, AtmosphereModel atmosphere, WindModel wind, double runwayLength = 6000)
        : this(Airport, Math.PI / 2, fieldElevation, atmosphere, wind, runwayLength)
    {
    }

    /// <summary>
    /// A 737 MAX 8 at an airport at <paramref name="origin"/> (latitude/longitude) whose runway starts at the
    /// origin and runs along the true heading <paramref name="runwayHeadingRad"/>.
    /// </summary>
    public SimHarness(GeodeticPosition origin, double runwayHeadingRad, double fieldElevation, AtmosphereModel atmosphere, WindModel wind,
        double runwayLength = 6000, int stepHz = 240, string packageId = DefaultPackage)
    {
        StepSeconds = 1.0 / stepHz;
        Origin = origin with { Height = fieldElevation };
        World = new FlatAirportWorld(Origin, fieldElevation);
        World.AddRunway(new Runway("RW", Origin, runwayHeadingRad, runwayLength, 45));
        Atmosphere = atmosphere;
        Wind = wind;
        var package = AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", packageId));
        Aircraft = AircraftEntity.Create(package, World, atmosphere, wind);
        if (package.Manifest.Cockpit?.TrimRange is [var lo, var hi])
            (TrimMin, TrimMax) = (lo, hi);
        // The harness autopilot drives the column like an autopilot servo (position), not through the
        // pilot's force feel; tests of the feel system switch it back on.
        if (Aircraft.Instance.Variables.TryResolve("controls.column_feel", out _))
            this["controls.column_feel"] = 0;
    }

    /// <summary>
    /// <paramref name="packageId"/> at the default flat airport (sea level, ISA, calm, 6 km runway), stepped at 240 Hz.
    /// </summary>
    public static SimHarness ForPackage(string packageId, double fieldElevation = 0, AtmosphereModel? atmosphere = null, WindModel? wind = null) =>
        new(Airport, Math.PI / 2, fieldElevation, atmosphere ?? new AtmosphereModel(), wind ?? new WindModel(), 6000, 240, packageId);

    /// <summary>Pitch trim travel of the package (<c>cockpit.trimRange</c>; the 737's 0–17 units by default).</summary>
    public double TrimMin { get; }

    public double TrimMax { get; } = 17;

    /// <summary>The fixed physics step of this harness, s (<see cref="Dt"/> unless built with another rate).</summary>
    public double StepSeconds { get; }

    /// <summary>The airport origin (runway start) at field elevation.</summary>
    public GeodeticPosition Origin { get; }

    public FlatAirportWorld World { get; }
    public AtmosphereModel Atmosphere { get; }
    public WindModel Wind { get; }
    public AircraftEntity Aircraft { get; }
    public double this[string variable] { get => Aircraft.Instance.Variables[variable]; set => Aircraft.Instance.Variables[variable] = value; }

    public void Run(double seconds, Action? perStep = null)
    {
        for (int i = 0; i < (int)Math.Round(seconds / StepSeconds); i++)
        {
            perStep?.Invoke();
            Aircraft.Step(StepSeconds);
        }
    }

    /// <summary>Distance travelled from the airport origin along the ground, m.</summary>
    public double DistanceFromOrigin => World.Frame.EcefToLocal(Aircraft.State.PositionEcef) is var p
        ? Math.Sqrt(p.X * p.X + p.Y * p.Y)
        : 0;

    // ---- Simple autopilot (PD pitch, altitude/VS outer loop, PI speed, auto stab trim) ----
    private double _speedIntegral;

    /// <summary>Clears the autopilot's integrators (a flight restarted on the same aircraft starts like a new one).</summary>
    public void ResetAutopilot() => _speedIntegral = 0;

    public void HoldAltitudeAndSpeed(double altitudeM, double iasKt, bool autoThrottle = true, double maxPitchDeg = 15)
    {
        double h = this["airdata.altitude_msl_m"];
        double vsMps = this["airdata.vs_fpm"] / 196.85;
        double targetVs = Math.Clamp((altitudeM - h) * 0.08, -10, 10);
        double targetPitch = Math.Clamp(this["attitude.pitch_deg"] + (targetVs - vsMps) * 0.6, -10, maxPitchDeg);
        HoldPitch(targetPitch);
        if (autoThrottle)
        {
            double err = iasKt - this["airdata.ias_kt"];
            _speedIntegral = Math.Clamp(_speedIntegral + err * StepSeconds * 0.01, -1, 1);
            double thr = Math.Clamp(0.6 + 0.04 * err + _speedIntegral, 0, 1);
            this["controls.throttle.1"] = thr;
            this["controls.throttle.2"] = thr;
        }
    }

    /// <summary>
    /// Take-off rotation as a pilot flies it: a firm pull to start the nose moving, then tracking a pitch
    /// target that rises at the FCTM rate (a pitch-hold loop alone is far too gentle on the ground).
    /// </summary>
    public void Rotate(double targetPitchDeg, double feedForward = 0.35)
    {
        double err = targetPitchDeg - this["attitude.pitch_deg"];
        this["controls.pitch"] = Math.Clamp(feedForward + 0.25 * err - 0.12 * this["motion.q_dps"], -1, 1);
        this["controls.roll"] = Math.Clamp(-0.05 * this["attitude.roll_deg"], -1, 1);
    }

    public void HoldPitch(double targetPitchDeg)
    {
        double pitchErr = targetPitchDeg - this["attitude.pitch_deg"];
        double q = this["motion.q_dps"];
        double cmd = Math.Clamp(0.08 * pitchErr - 0.15 * q, -1, 1);
        this["controls.pitch"] = cmd;
        // Auto trim: run the stabiliser so the column returns to neutral (as the 737 autopilot does).
        this["controls.stab_trim"] = Math.Clamp(this["controls.stab_trim"] + cmd * 0.25 * StepSeconds, TrimMin, TrimMax);
        HoldWingsLevel();
    }

    /// <summary>Wings level on the roll control (proportional on bank, damped by the roll rate).</summary>
    public void HoldWingsLevel()
    {
        double roll = this["attitude.roll_deg"];
        this["controls.roll"] = Math.Clamp(-0.05 * roll - 0.08 * this["motion.p_dps"], -1, 1);
    }

    /// <summary>A numerical wind tunnel frozen at the current condition (optionally moved to <paramref name="heightMsl"/>).</summary>
    public AeroProbe Probe(double? heightMsl = null) =>
        new(Aircraft.FlightModel, Aircraft.Instance.Variables, Aircraft.State, heightMsl);

    public void Dispose() => Aircraft.Dispose();
}
