using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Propulsion;
using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// En-route sanity of the 737 MAX 8 against published data: climb at the CLB rating, cruise fuel flow, the
/// thrust-limited ceiling and the idle descent. Sources (docs/research/02 §3.7–3.8 and docs/research/07): 737-800
/// QRH PI tables (max-climb rates, cruise N1), Aircraft Commerce 137 (737-8 burns ≈ 13–15 % less than the
/// 737-800), the EASA TCDS IM.A.120 ceiling (41 000 ft) and the 737 FCTM descent planning (≈ 3 nm per 1 000 ft).
/// </summary>
public sealed class ClimbCruiseDescentTests(ITestOutputHelper output)
{
    private static double PressureAltitudeFt(SimHarness sim) => sim["airdata.altitude_ft"]; // altimeter at 1013.25

    /// <summary>Speed on elevator: PI on the speed error (IAS, or Mach once it is reached), wings level, auto stab trim.</summary>
    private static void FlySpeed(SimHarness sim, ref double integral, double targetKias, double targetMach, double basePitch)
    {
        bool onMach = targetMach > 0 && sim["airdata.mach"] >= targetMach - 0.002;
        double error = onMach
            ? (sim["airdata.mach"] - targetMach) * 600   // ≈ kt per Mach unit at altitude
            : sim["airdata.ias_kt"] - targetKias;
        error = Math.Clamp(error, -15, 15);
        integral = Math.Clamp(integral + 0.02 * error * SimHarness.Dt, -12, 12);
        sim.HoldPitch(Math.Clamp(basePitch + 0.25 * error + integral, -8, 18));
    }

    private static void SetRatingThrust(SimHarness sim, int rating)
    {
        sim["fmc.thrust_rating"] = rating;
        foreach (var e in sim.Aircraft.FlightModel.Components.OfType<TurbofanComponent>())
            sim[$"controls.throttle.{e.Definition.Index}"] = e.ThrottleForN1(e.N1Limit);
    }

    /// <summary>
    /// Steady climb at the CLB rating: trimmed level at the speed of the schedule, CLB thrust, 20 s to settle, rate of
    /// climb and fuel flow measured over 10 s. Returns (ft/min, kg/h).
    /// </summary>
    private static (double Roc, double FuelFlow) ClimbPoint(double mass, double altitudeFt, TrimSpeed speed, double kias, double mach)
    {
        using var sim = new SimHarness();
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altitudeFt * Units.FeetToMeters }, Math.PI / 2, speed,
            grossMassKg: mass);
        Assert.True(trim.Converged, trim.Message);
        double integral = 0, basePitch = sim["attitude.pitch_deg"];
        sim.Run(20, () =>
        {
            SetRatingThrust(sim, 1);
            FlySpeed(sim, ref integral, kias, mach, basePitch);
        });
        double h0 = sim["airdata.altitude_msl_m"], v0 = sim["airdata.tas_mps"], ff = 0;
        sim.Run(10, () =>
        {
            SetRatingThrust(sim, 1);
            FlySpeed(sim, ref integral, kias, mach, basePitch);
            ff += (sim["engines.1.ff_kgph"] + sim["engines.2.ff_kgph"]) / 2400;
        });
        double h1 = sim["airdata.altitude_msl_m"], v1 = sim["airdata.tas_mps"];
        // Specific excess power (energy height rate), then the rate of climb on the schedule: at constant CAS the
        // TAS grows with height and takes part of the energy (acceleration factor 1 + (V/g)·dV/dh).
        double ps = (h1 - h0 + (v1 * v1 - v0 * v0) / (2 * Units.StandardGravity)) / 10;
        double h = 0.5 * (h0 + h1), v = 0.5 * (v0 + v1);
        double dvdh = (ScheduleTas(h + 50, kias, mach) - ScheduleTas(h - 50, kias, mach)) / 100;
        double roc = ps / (1 + v / Units.StandardGravity * dvdh);
        return (roc * Units.MpsToFeetPerMinute, ff);
    }

    /// <summary>ISA true airspeed of the climb schedule (CAS, or Mach) at a height.</summary>
    private static double ScheduleTas(double h, double kias, double mach)
    {
        double t = StandardAtmosphere.Temperature(h), p = StandardAtmosphere.Pressure(h);
        double a = Math.Sqrt(1.4 * StandardAtmosphere.GasConstant * t);
        if (mach > 0)
            return mach * a;
        const double a0 = 340.294, p0 = 101325;
        double c = kias * Units.KnotsToMps;
        double qc = p0 * (Math.Pow(1 + 0.2 * (c / a0) * (c / a0), 3.5) - 1);
        return a * Math.Sqrt(5 * (Math.Pow(qc / p + 1, 2.0 / 7.0) - 1));
    }

    /// <summary>
    /// Climb from 1 500 ft to FL350 at 70 t, ISA, CLB thrust, 250 KIAS below FL100, 280 KIAS, then M0.78: rates at
    /// the schedule points and time/fuel by integrating dh/ROC (the FPPM method). 737-800 QRH (S8) max-climb rates
    /// at 70 t: 3 600 ft/min near sea level; the MAX has ≈ 9 % more thrust for a similar drag. Time and fuel:
    /// 737-800 FPPM-class figures are ≈ 20–24 min and ≈ 1.8–2.0 t from brake release; the MAX burns ≈ 13 % less
    /// (Aircraft Commerce 137) [B].
    /// </summary>
    [Fact]
    public void ClimbToFl350()
    {
        const double mass = 70000;
        (double Ft, TrimSpeed Speed, double Kias, double Mach)[] schedule =
        [
            (1500, TrimSpeed.Kcas(250), 250, 0), (5000, TrimSpeed.Kcas(250), 250, 0), (9900, TrimSpeed.Kcas(250), 250, 0),
            (10100, TrimSpeed.Kcas(280), 280, 0), (15000, TrimSpeed.Kcas(280), 280, 0), (20000, TrimSpeed.Kcas(280), 280, 0),
            (25000, TrimSpeed.Kcas(280), 280, 0), (30000, TrimSpeed.FromMach(0.78), 0, 0.78), (35000, TrimSpeed.FromMach(0.78), 0, 0.78),
        ];
        var points = new (double Roc, double Ff)[schedule.Length];
        Parallel.For(0, schedule.Length, i => points[i] = ClimbPoint(mass, schedule[i].Ft, schedule[i].Speed, schedule[i].Kias, schedule[i].Mach));
        double minutes = 0, fuel = 0;
        for (int i = 0; i < schedule.Length; i++)
        {
            output.WriteLine($"{schedule[i].Ft,6:0} ft: ROC {points[i].Roc,5:0} ft/min, fuel flow {points[i].Ff,5:0} kg/h");
            if (i == 0)
                continue;
            double dh = schedule[i].Ft - schedule[i - 1].Ft;
            if (dh < 500)
            {
                // Level acceleration 250 → 280 KIAS at FL100: ≈ 40 s and ≈ 30 kg at CLB thrust [est].
                minutes += 40.0 / 60;
                fuel += points[i].Ff * 40 / 3600;
                continue;
            }
            // Trapezoid on 1/ROC (time) and FF/ROC (fuel) per foot.
            double t = dh * 0.5 * (1 / points[i].Roc + 1 / points[i - 1].Roc);
            minutes += t;
            fuel += t / 60 * 0.5 * (points[i].Ff + points[i - 1].Ff);
        }
        output.WriteLine($"1 500 ft → FL350 at 70 t: {minutes:0.0} min, {fuel:0} kg");
        Assert.InRange(points[1].Roc, 2800, 4600);   // 5 000 ft (737-800 QRH ≈ 3 600 at 70 t near SL)
        Assert.InRange(points[5].Roc, 1800, 3400);   // FL200
        Assert.InRange(points[7].Roc, 900, 2300);    // FL300
        Assert.InRange(points[8].Roc, 300, 1600);    // FL350: still above the 300 ft/min ceiling criterion
        Assert.InRange(minutes, 14, 26);
        Assert.InRange(fuel, 1100, 2000);
    }

    [Theory]
    // Cruise M0.79 at FL350: the 737-800 burns ≈ 2.4–2.6 t/h at 65–70 t; the MAX ≈ 13 % less (S17) [B].
    [InlineData(60000, 1750, 2150)]
    [InlineData(70000, 1950, 2400)]
    [InlineData(78000, 2150, 2650)]
    public void CruiseFuelFlowAtM079(double mass, double minKgPerH, double maxKgPerH)
    {
        using var sim = new SimHarness();
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 10668 }, Math.PI / 2, TrimSpeed.FromMach(0.79), grossMassKg: mass);
        Assert.True(trim.Converged, trim.Message);
        double ff = sim["engines.1.ff_kgph"] + sim["engines.2.ff_kgph"];
        output.WriteLine($"FL350 M0.79 at {mass / 1000:0} t: {ff:0} kg/h, N1 {sim["engines.1.n1_pct"]:0.0} %, α {sim["airdata.alpha_deg"]:0.00}°");
        Assert.InRange(ff, minKgPerH, maxKgPerH);
    }

    /// <summary>
    /// Residual climb at the CLB rating, M0.78: the thrust-limited ceiling is where it falls to 300 ft/min. 737
    /// FCOM-class maximum altitudes: ≈ 41 000 ft (certified, TCDS) up to ≈ 62 t, ≈ 38 000 ft at 70 t, ≈ 35 000 ft
    /// at 80 t [B].
    /// </summary>
    [Theory]
    [InlineData(60000, 41000, true)]
    [InlineData(70000, 36000, true)]
    [InlineData(70000, 41000, false)]
    [InlineData(80000, 39000, false)]
    public void ThrustLimitedCeiling(double mass, double altitudeFt, bool canClimb)
    {
        using var sim = new SimHarness();
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altitudeFt * Units.FeetToMeters }, Math.PI / 2,
            TrimSpeed.FromMach(0.78), grossMassKg: mass);
        double residual;
        if (!trim.Converged)
        {
            residual = -1000; // cannot even hold the altitude
        }
        else
        {
            double pitch = 0, basePitch = sim["attitude.pitch_deg"];
            sim.Run(20, () =>
            {
                SetRatingThrust(sim, 1);
                FlySpeed(sim, ref pitch, 0, 0.78, basePitch);
            });
            double h0 = sim["airdata.altitude_msl_m"];
            sim.Run(20, () =>
            {
                SetRatingThrust(sim, 1);
                FlySpeed(sim, ref pitch, 0, 0.78, basePitch);
            });
            residual = (sim["airdata.altitude_msl_m"] - h0) / 20 * Units.MpsToFeetPerMinute;
        }
        output.WriteLine($"{mass / 1000:0} t at {altitudeFt:0} ft, M0.78, CLB: residual {residual:0} ft/min (N1 {sim["engines.1.n1_pct"]:0.0} %, limit {sim["engines.1.n1_limit_pct"]:0.0} %)");
        if (canClimb)
            Assert.True(residual >= 300, $"should reach {altitudeFt} ft at {mass} kg");
        else
            Assert.True(residual < 300, $"should be above the thrust-limited ceiling at {mass} kg");
    }

    /// <summary>
    /// Idle descent at 280 KIAS through FL250–FL150 (70 t, clean): 737 typical 2 000–3 000 ft/min and the FCTM
    /// planning figure of ≈ 3 nm per 1 000 ft.
    /// </summary>
    [Fact]
    public void IdleDescent()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 7620 }, Math.PI / 2, TrimSpeed.Kcas(280), grossMassKg: 65000);
        double pitch = 0, basePitch = sim["attitude.pitch_deg"];
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        sim.Run(20, () => FlySpeed(sim, ref pitch, 280, 0, basePitch));
        double h0 = sim["airdata.altitude_msl_m"], s0 = sim.DistanceFromOrigin;
        sim.Run(120, () => FlySpeed(sim, ref pitch, 280, 0, basePitch));
        double dh = h0 - sim["airdata.altitude_msl_m"], ds = sim.DistanceFromOrigin - s0;
        double fpm = dh / 120 * Units.MpsToFeetPerMinute;
        double nmPer1000 = ds / 1852 / (dh * Units.MetersToFeet / 1000);
        output.WriteLine($"idle 280 KIAS: {fpm:0} ft/min, {nmPer1000:0.00} nm per 1 000 ft, IAS {sim["airdata.ias_kt"]:0}, N1 {sim["engines.1.n1_pct"]:0.0} %");
        Assert.InRange(fpm, 1800, 3200);
        Assert.InRange(nmPer1000, 2.5, 3.6);
    }
}
