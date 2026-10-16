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
        // Flown 2026-10-16 (HarnessPointsReport, 6.4 min) after FECHA 1.8: the high-lift lift curves, the DATCOM elevator,
        // the class II CG height, the CG-only THS, the Fowler moment and CONF 2 profile drag × 1.3.
        (1, 0, 0, 60, 1294, 7.45),
        (1, 0, 0, 70, 1695, 4.64),
        (1, 0, 0, 78, 2087, 3.04),
        (1, 0, 15, 70, 1766, 4.64),
        (1, 0, 15, 78, 2183, 3.04),
        (1, 4000, 0, 65, 1745, 4.74),
        (1, 4000, 0, 75, 2298, 2.66),
        (1, 8000, 0, 60, 1780, 4.97),
        (1, 8000, 0, 70, 2400, 2.72),
        (1, 4000, 25, 65, 2096, 3.23),
        (2, 0, 0, 60, 1206, 6.4),
        (2, 0, 0, 70, 1584, 3.56),
        (2, 0, 0, 78, 1947, 1.94),
        (2, 0, 15, 70, 1649, 3.55),
        (2, 0, 15, 78, 2029, 1.94),
        (2, 4000, 0, 65, 1627, 3.65),
        (2, 4000, 0, 75, 2142, 1.56),
        (2, 8000, 0, 60, 1662, 3.88),
        (2, 8000, 0, 70, 2222, 1.63),
        (2, 4000, 25, 65, 1956, 2.14),
        (3, 0, 0, 60, 1155, 5.53),
        (3, 0, 0, 70, 1532, 2.77),
        (3, 0, 0, 78, 1892, 1.2),
        (3, 0, 15, 70, 1608, 2.77),
        (3, 0, 15, 78, 1974, 1.21),
        (3, 4000, 0, 65, 1581, 2.88),
        (3, 4000, 0, 75, 2086, 0.47),
        (3, 8000, 0, 60, 1612, 3.12),
        (3, 8000, 0, 70, 2171, 1.03),
        (3, 4000, 25, 65, 1911, 1.4),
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
            double pa = (double)row[0], isa = (double)row[1], massT = (double)row[2], chart = (double)row[3], isaChart = (double)row[4];
            double oat = StandardAtmosphere.Temperature(pa * Units.FeetToMeters) - Units.CelsiusToKelvinOffset;
            var result = model.Compute(new TakeoffInput(chart, pa, oat + isa, 0, 0, 6, massT * 1000));
            double best = Best(result);
            output.WriteLine($"{pa,5} ft ISA{isa:+0;-0} {massT} t: calculator {best:0} m, chart {chart:0} m ({100 * (best / chart - 1):+0.0;-0.0} %), " +
                             $"V1/VR/V2 {result.Selected.V1:0}/{result.Selected.Vr:0}/{result.Selected.V2:0} CONF {result.Selected.Flap.Name}");
            // The hot-day residue (A320TakeoffFieldLengthTests): that point against the chart's ISA length × the model's hot factor.
            double reference = chart;
            if (isaChart > 0)
            {
                reference = isaChart * best / Best(model.Compute(new TakeoffInput(chart, pa, oat, 0, 0, 6, massT * 1000)));
                output.WriteLine($"      against the chart's ISA {isaChart:0} m × the hot factor: {reference:0} m ({100 * (best / reference - 1):+0.0;-0.0} %)");
            }
            Assert.InRange(best / reference, 0.95, 1.05);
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
    /// aft as the setting does (the same ≈ 0.27° per % MAC). The aft CG is 35 % MAC except in CONF 3, 32 %: after FECHA 1.8
    /// (high-lift lift curves, Fowler moment, CG height) the CONF 3 climb trim at 35 % is ≈ 4.4° DN (3.6° before), beyond
    /// the 4° DN travel (FCOM DSC-27): the CONF dependence of the climb trim FECHA 1.4 found, open in backlog 08.
    /// </summary>
    [Theory]
    [InlineData("1+F", 35.0)]
    [InlineData("2", 35.0)]
    [InlineData("3", 32.0)]
    public void TakeoffTrimPerConfFromTheTrimSolver(string conf, double aftCg)
    {
        var model = Model();
        var flap = model.Definition.Flaps.Single(f => f.Name == conf);
        var trims = new List<(double Cg, double Solver, double Setting)>();
        foreach (double cg in new[] { 20.0, 28.0, aftCg })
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
        Assert.InRange(solverSlope / settingSlope, 0.8, 1.25);
    }

    /// <summary>The shortest field length among the CONFs whose second segment meets CS 25.121(b) (2.4 %).</summary>
    private static double Best(TakeoffResult result) =>
        result.Flaps.Where(f => f.ClimbGradient >= 0.024).Select(f => f.Required).DefaultIfEmpty(double.NaN).Min();

    private static (double Slope, double Intercept) Fit((double X, double Y)[] pts)
    {
        double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
        double sxy = pts.Sum(p => (p.X - mx) * (p.Y - my)), sxx = pts.Sum(p => (p.X - mx) * (p.X - mx));
        double slope = sxy / sxx;
        return (slope, my - slope * mx);
    }
}
