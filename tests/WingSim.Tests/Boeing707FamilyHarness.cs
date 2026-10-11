using WingSim.Aircraft.Packages;
using WingSim.Core.Geodesy;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Simulation;
using WingSim.World;

namespace WingSim.Tests;

/// <summary>
/// Flies a four-engine 707-family package (KC-135R, E-3A) on a flat airport with simple autopilot loops, the
/// way <see cref="SimHarness"/> flies the 737: PD pitch hold with auto stabilizer trim, altitude/VS outer
/// loop and a PI autothrottle that moves every thrust lever together.
/// </summary>
public sealed class Boeing707FamilyHarness : IDisposable
{
    public const double Dt = 1.0 / 240.0;
    public const int Engines = 4;
    public static readonly GeodeticPosition Airport = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);

    private double _speedIntegral;

    public Boeing707FamilyHarness(string packageId)
    {
        World = new FlatAirportWorld(Airport, fieldElevation: 0);
        World.AddRunway(new Runway("09", Airport, Math.PI / 2, 3600, 45));
        string dir = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", packageId);
        Aircraft = AircraftEntity.Create(AircraftPackage.Load(dir), World, new AtmosphereModel(), new WindModel());
        this["controls.column_feel"] = 0; // autopilot servo drives the column position
    }

    public FlatAirportWorld World { get; }
    public AircraftEntity Aircraft { get; }

    public double this[string variable]
    {
        get => Aircraft.Instance.Variables[variable];
        set => Aircraft.Instance.Variables[variable] = value;
    }

    public void Run(double seconds, Action? perStep = null)
    {
        for (int i = 0; i < (int)Math.Round(seconds / Dt); i++)
        {
            perStep?.Invoke();
            Aircraft.Step(Dt);
        }
    }

    /// <summary>Distance from the airport origin along the ground, m.</summary>
    public double DistanceFromOrigin => World.Frame.EcefToLocal(Aircraft.State.PositionEcef) is var p
        ? Math.Sqrt(p.X * p.X + p.Y * p.Y)
        : 0;

    public void SetThrottles(double value)
    {
        for (int n = 1; n <= Engines; n++)
            this[$"controls.throttle.{n}"] = value;
    }

    public double MeanN1()
    {
        double sum = 0;
        for (int n = 1; n <= Engines; n++)
            sum += this[$"engines.{n}.n1_pct"];
        return sum / Engines;
    }

    public double TotalFuelFlow()
    {
        double sum = 0;
        for (int n = 1; n <= Engines; n++)
            sum += this[$"engines.{n}.ff_kgph"];
        return sum;
    }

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
            _speedIntegral = Math.Clamp(_speedIntegral + err * Dt * 0.01, -1, 1);
            SetThrottles(Math.Clamp(0.6 + 0.04 * err + _speedIntegral, 0, 1));
        }
    }

    /// <summary>Take-off rotation: a firm pull to start the nose moving, then tracking a rising pitch target.</summary>
    public void Rotate(double targetPitchDeg)
    {
        double err = targetPitchDeg - this["attitude.pitch_deg"];
        this["controls.pitch"] = Math.Clamp(0.35 + 0.25 * err - 0.12 * this["motion.q_dps"], -1, 1);
        this["controls.roll"] = Math.Clamp(-0.05 * this["attitude.roll_deg"], -1, 1);
    }

    public void HoldPitch(double targetPitchDeg)
    {
        double pitchErr = targetPitchDeg - this["attitude.pitch_deg"];
        double q = this["motion.q_dps"];
        double cmd = Math.Clamp(0.08 * pitchErr - 0.15 * q, -1, 1);
        this["controls.pitch"] = cmd;
        this["controls.stab_trim"] = Math.Clamp(this["controls.stab_trim"] + cmd * 0.25 * Dt, 0, 17);
        double roll = this["attitude.roll_deg"];
        this["controls.roll"] = Math.Clamp(-0.05 * roll - 0.08 * this["motion.p_dps"], -1, 1);
    }

    public void Dispose() => Aircraft.Dispose();
}
