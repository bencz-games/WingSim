using System.Globalization;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Performance;
using WingSim.FlightDynamics.Propulsion;
using WingSim.Packages;
using WingSim.Packages.Performance;
using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320's take-off performance data (<c>performance.json</c>, what the flight-setup calculator computes FLEX and
/// V1/VR/V2 from), as the 737's: a least-squares fit of the simulator's own CS 25 take-offs (<see cref="TakeoffHarness"/>
/// with <see cref="A320Takeoff.Profile"/>), per CONF: field length = C + K·(W/W_ref)²/(σ·T/T_ref), second-segment
/// gradient = A·T/W − B. The harness points are regenerated with WINGSIM_A320_PERFORMANCE=1
/// (<see cref="HarnessPointsReport"/>); the default suite checks the package against them, the calculator against the
/// Airbus AC charts and the take-off THS schedule against the trim solver.
/// </summary>
public sealed class A320PerformanceTests(ITestOutputHelper output)
{
    /// <summary>(CONF setting 1/2/3, pressure altitude ft, ISA deviation K, mass t, FAR field length m, 2nd-segment gradient %).</summary>
    internal static readonly (int Conf, double Pa, double Isa, double MassT, double Fl, double Gradient)[] Points =
    [
        // Flown 2026-10-16 (HarnessPointsReport, 5.6 min): the flaps' own profile drag and the CFM56-5B4 thrust law of FECHA 1.1/1.3.
        (1, 0, 0, 60, 1353, 7.76),
        (1, 0, 0, 70, 1760, 4.94),
        (1, 0, 0, 78, 2142, 3.27),
        (1, 0, 15, 70, 1833, 4.93),
        (1, 0, 15, 78, 2231, 3.26),
        (1, 4000, 0, 65, 1813, 5),
        (1, 4000, 0, 75, 2344, 2.88),
        (1, 8000, 0, 60, 1854, 5.22),
        (1, 8000, 0, 70, 2432, 2.93),
        (1, 4000, 25, 65, 2158, 3.44),
        (2, 0, 0, 60, 1249, 6.92),
        (2, 0, 0, 70, 1633, 4),
        (2, 0, 0, 78, 1976, 2.33),
        (2, 0, 15, 70, 1698, 3.99),
        (2, 0, 15, 78, 2057, 2.33),
        (2, 4000, 0, 65, 1687, 4.06),
        (2, 4000, 0, 75, 2161, 1.93),
        (2, 8000, 0, 60, 1732, 4.28),
        (2, 8000, 0, 70, 2243, 1.98),
        (2, 4000, 25, 65, 1996, 2.5),
        (3, 0, 0, 60, 1191, 6.02),
        (3, 0, 0, 70, 1551, 3.17),
        (3, 0, 0, 78, 1890, 1.56),
        (3, 0, 15, 70, 1614, 3.16),
        (3, 0, 15, 78, 1970, 1.56),
        (3, 4000, 0, 65, 1597, 3.26),
        (3, 4000, 0, 75, 2080, 1.18),
        (3, 8000, 0, 60, 1630, 3.49),
        (3, 8000, 0, 70, 2161, 1.24),
        (3, 4000, 25, 65, 1907, 1.75),
    ];

    internal static readonly (double Pa, double Isa, double MassT)[] Grid =
    [
        (0, 0, 60), (0, 0, 70), (0, 0, 78), (0, 15, 70), (0, 15, 78), (4000, 0, 65), (4000, 0, 75), (8000, 0, 60), (8000, 0, 70), (4000, 25, 65),
    ];

    internal static TakeoffPerformanceModel Model()
    {
        var package = AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", A320Harness.Id));
        var fm = FlightDynamicsModel.Load(Path.Combine(package.Directory, package.Manifest.FlightModel!));
        return TakeoffPerformanceModel.Create(package.Performance!.Takeoff!, fm.Components.OfType<TurbofanComponent>().ToArray());
    }

    private static (double X, double TOverW) Variables(TakeoffPerformanceModel model, double pa, double isa, double massKg)
    {
        double oat = StandardAtmosphere.Temperature(pa * Units.FeetToMeters) + isa;
        double thrust = model.StaticThrust(pa, oat);
        double sigma = TakeoffPerformanceModel.DensityRatio(pa, oat);
        double w = massKg / model.Definition.ReferenceMass;
        return (w * w / (sigma * thrust / model.ReferenceThrust), thrust / (massKg * 9.80665));
    }

    /// <summary>Opt-in (≈ 10 CPU-minutes): flies the grid for each CONF and prints the <see cref="Points"/> rows and the fitted coefficients.</summary>
    [Fact]
    public void HarnessPointsReport()
    {
        if (System.Environment.GetEnvironmentVariable("WINGSIM_A320_PERFORMANCE") != "1")
        {
            output.WriteLine("set WINGSIM_A320_PERFORMANCE=1 to fly the A320 take-off grid");
            return;
        }
        var model = Model();
        var rows = new List<(int Conf, double Pa, double Isa, double MassT, double Fl, double Gradient)>();
        foreach (int conf in new[] { 1, 2, 3 })
        {
            foreach (var g in Grid)
            {
                var r = TakeoffHarness.FieldLength(TakeoffConditions.Isa(g.Pa, g.Isa, g.MassT * 1000, conf), A320Takeoff.Profile);
                if (double.IsFinite(r.Required) && r.SecondSegmentGradient > 0)
                    rows.Add((conf, g.Pa, g.Isa, g.MassT, Math.Round(r.Required), Math.Round(100 * r.SecondSegmentGradient, 2)));
                output.WriteLine(r.ToString());
            }
        }
        foreach (var p in rows)
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"        ({p.Conf}, {p.Pa}, {p.Isa}, {p.MassT}, {p.Fl}, {p.Gradient}),"));
        foreach (int conf in new[] { 1, 2, 3 })
        {
            var pts = rows.Where(p => p.Conf == conf).ToArray();
            if (pts.Length < 2)
                continue;
            var (k, c) = Fit(pts.Select(p => (Variables(model, p.Pa, p.Isa, p.MassT * 1000).X, p.Fl)).ToArray());
            var (a, b) = Fit(pts.Select(p => (Variables(model, p.Pa, p.Isa, p.MassT * 1000).TOverW, p.Gradient / 100)).ToArray());
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"CONF {A320Takeoff.Conf(conf)}: K {k:0.0} C {c:0.0} A {a:0.0000} B {-b:0.0000} ({pts.Length} points)"));
        }
    }

    /// <summary>The package's coefficients reproduce every harness point within ±5 % (field) and ±0.7 % (gradient).</summary>
    [Fact]
    public void PackageCoefficientsReproduceTheHarness()
    {
        var model = Model();
        int failures = 0;
        foreach (var p in Points)
        {
            var flap = model.Definition.Flaps.Single(f => f.Name == A320Takeoff.Conf(p.Conf));
            var v = Variables(model, p.Pa, p.Isa, p.MassT * 1000);
            double fl = flap.FieldLengthC + flap.FieldLengthK * v.X;
            double gradient = flap.ClimbA * v.TOverW - flap.ClimbB;
            output.WriteLine($"CONF {flap.Name,-3} {p.Pa,5} ft ISA{p.Isa:+0;-0} {p.MassT,4:0} t: harness {p.Fl,5:0} m / {p.Gradient:0.0} %, model {fl,5:0} m ({100 * (fl / p.Fl - 1):+0.0;-0.0} %) / {100 * gradient:0.0} %");
            if (Math.Abs(fl / p.Fl - 1) > 0.05 || Math.Abs(100 * gradient - p.Gradient) > 0.7)
                failures++;
        }
        Assert.NotEmpty(Points);
        Assert.Equal(0, failures);
    }

    /// <summary>The calculator (no flight) against the AC take-off charts of <see cref="A320TakeoffFieldLengthTests"/>: ±5 % (research 14 FECHA 1.1).</summary>
    [Fact]
    public void CalculatorMatchesTheAirbusCharts()
    {
        var model = Model();
        foreach (var row in A320TakeoffFieldLengthTests.ChartPoints)
        {
            double pa = (double)row[0], isa = (double)row[1], massT = (double)row[2], chart = (double)row[3];
            double oat = StandardAtmosphere.Temperature(pa * Units.FeetToMeters) - Units.CelsiusToKelvinOffset + isa;
            var result = model.Compute(new TakeoffInput(chart, pa, oat, 0, 0, 6, massT * 1000));
            double best = result.Flaps.Where(f => f.ClimbGradient >= 0.024).Select(f => f.Required).DefaultIfEmpty(double.NaN).Min();
            output.WriteLine($"{pa,5} ft ISA{isa:+0;-0} {massT} t: calculator {best:0} m, chart {chart:0} m ({100 * (best / chart - 1):+0.0;-0.0} %), " +
                             $"V1/VR/V2 {result.Selected.V1:0}/{result.Selected.Vr:0}/{result.Selected.V2:0} CONF {result.Selected.Flap.Name}");
            Assert.InRange(best / chart, 0.95, 1.05);
        }
    }

    /// <summary>
    /// FLEX: on a long runway (3 500 m) at sea level, 15 °C and 66 t the calculator offers an assumed temperature above the
    /// corner (30 °C) and at most 25 % below TOGA thrust (AC 25-13); none on a wet runway.
    /// </summary>
    [Fact]
    public void FlexTemperatureOnALongRunway()
    {
        var model = Model();
        var dry = model.Compute(new TakeoffInput(3500, 0, 15, 0, 0, 6, 66000));
        var wet = model.Compute(new TakeoffInput(3500, 0, 15, 0, 0, 5, 66000));
        output.WriteLine($"FLEX {dry.AssumedTemperatureC:0} °C with CONF {dry.Selected.Flap.Name}, V1/VR/V2 {dry.Selected.V1:0}/{dry.Selected.Vr:0}/{dry.Selected.V2:0}; wet: {wet.AssumedTemperatureC?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
        Assert.NotNull(dry.AssumedTemperatureC);
        Assert.InRange(dry.AssumedTemperatureC!.Value, 31, 75);
        double full = model.StaticThrust(0, 288.15), reduced = model.StaticThrust(0, 288.15, dry.AssumedTemperatureC.Value + 273.15);
        Assert.True(reduced >= 0.75 * full - 1);
        Assert.Null(wet.AssumedTemperatureC);
    }

    /// <summary>
    /// The physical trim of each take-off CONF, an output beside the package's setting (research 14 FECHA 1.4): the THS the
    /// TrimSolver needs to hold the initial climb at V2 + 15 kt with TOGA, gear down, at a forward, a mid and an aft CG.
    /// The package sets the THS by the CG alone (performance.json trimByCg, the Airbus rotation setting,
    /// A320TakeoffRotationTests); the climb trim differs by CONF (≈ 1.9° between 1+F and 3) and the fly-by-wire trims
    /// itself after lift-off. Checked: the solver holds the climb at every CG, and the climb trim falls as the CG moves
    /// aft as the setting does, a little less steeply (≈ 0.25–0.28° against the setting's 0.34° per % MAC: on the ground
    /// the main gear's arm shrinks as the CG moves aft, so the rotation setting needs more nose-down; FECHA 1.8).
    /// </summary>
    [Theory]
    [InlineData("1+F")]
    [InlineData("2")]
    [InlineData("3")]
    public void TakeoffTrimPerConfFromTheTrimSolver(string conf)
    {
        var model = Model();
        var flap = model.Definition.Flaps.Single(f => f.Name == conf);
        var trims = new List<(double Cg, double Solver, double Setting)>();
        foreach (double cg in new[] { 20.0, 28.0, 35.0 })
        {
            using var sim = A320Harness.Create();
            A320Harness.Load(sim, 66000, cg);
            A320Harness.SetConf(sim, conf);
            var (_, _, v2) = model.Speeds(flap, sim["mass.total_kg"]);
            // The climb angle TOGA holds: bisection on γ for the steepest trim with the levers still below TOGA (the
            // Airbus lever's N1 is piecewise linear through the detents, so a proportional step on the lever overshoots).
            double lo = 0, hi = 20 * Math.PI / 180;
            for (int i = 0; i < 10; i++)
            {
                double mid = 0.5 * (lo + hi);
                var r = A320Harness.Trim(sim, 300, TrimSpeed.Kcas(v2 + 15), mid, gearDown: true);
                if (r.Converged && sim["controls.throttle.1"] < 0.999)
                    lo = mid;
                else
                    hi = mid;
            }
            var final = A320Harness.Trim(sim, 300, TrimSpeed.Kcas(v2 + 15), lo, gearDown: true);
            Assert.True(final.Converged, final.ToString());
            output.WriteLine($"CONF {conf}: γ {lo * 180 / Math.PI:0.0}° at V2 + 15 = {v2 + 15:0} KCAS, lever {sim["controls.throttle.1"]:0.000}");
            double trim = sim["controls.stab_trim"], table = model.StabTrim(flap, sim["mass.cg_x_m"]);
            output.WriteLine($"CONF {conf} CG {sim["mass.cg_pct_mac"]:0.0} % MAC (x {sim["mass.cg_x_m"]:0.000}): solver THS {trim:0.00}° UP, package setting {table:0.00}° UP");
            trims.Add((sim["mass.cg_pct_mac"], trim, table));
        }
        double solverSlope = (trims[^1].Solver - trims[0].Solver) / (trims[^1].Cg - trims[0].Cg);
        double settingSlope = (trims[^1].Setting - trims[0].Setting) / (trims[^1].Cg - trims[0].Cg);
        output.WriteLine($"CONF {conf}: climb trim {solverSlope:0.000}°/% MAC, setting {settingSlope:0.000}°/% MAC");
        Assert.InRange(solverSlope / settingSlope, 0.6, 1.0);
    }

    private static (double Slope, double Intercept) Fit((double X, double Y)[] pts)
    {
        double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
        double sxy = pts.Sum(p => (p.X - mx) * (p.Y - my)), sxx = pts.Sum(p => (p.X - mx) * (p.X - mx));
        double slope = sxy / sxx;
        return (slope, my - slope * mx);
    }
}
