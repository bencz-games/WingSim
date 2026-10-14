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
        // Flown 2026-10-14 (HarnessPointsReport, 16.5 min).
        (1, 0, 0, 60, 1340, 8.18),
        (1, 0, 0, 70, 1739, 5.35),
        (1, 0, 0, 78, 2109, 3.68),
        (1, 0, 15, 70, 1810, 5.34),
        (1, 0, 15, 78, 2197, 3.68),
        (1, 4000, 0, 65, 1820, 5.15),
        (1, 4000, 0, 75, 2347, 3.05),
        (1, 8000, 0, 60, 1910, 4.96),
        (1, 8000, 0, 70, 2501, 2.77),
        (1, 4000, 25, 65, 2156, 3.68),
        (2, 0, 0, 60, 1230, 7.53),
        (2, 0, 0, 70, 1599, 4.6),
        (2, 0, 0, 78, 1945, 2.87),
        (2, 0, 15, 70, 1665, 4.58),
        (2, 0, 15, 78, 2025, 2.86),
        (2, 4000, 0, 65, 1681, 4.38),
        (2, 4000, 0, 75, 2153, 2.26),
        (2, 8000, 0, 60, 1776, 4.19),
        (2, 8000, 0, 70, 2292, 1.98),
        (2, 4000, 25, 65, 1987, 2.88),
        (3, 0, 0, 60, 1163, 7.07),
        (3, 0, 0, 70, 1508, 4.11),
        (3, 0, 0, 78, 1824, 2.49),
        (3, 0, 15, 70, 1569, 4.1),
        (3, 0, 15, 78, 1900, 2.49),
        (3, 4000, 0, 65, 1575, 3.95),
        (3, 4000, 0, 75, 2034, 1.88),
        (3, 8000, 0, 60, 1649, 3.79),
        (3, 8000, 0, 70, 2172, 1.61),
        (3, 4000, 25, 65, 1865, 2.51),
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

    /// <summary>The calculator (no flight) against the AC take-off charts of <see cref="A320TakeoffFieldLengthTests"/>: ±13 %.</summary>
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
            Assert.InRange(best / chart, 0.87, 1.13);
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
    /// The take-off THS: the trim the TrimSolver needs to hold the initial climb at V2 + 15 kt with TOGA, gear down, in each
    /// take-off CONF, at a forward, a mid and an aft CG, against the package's schedule (±0.3°).
    /// </summary>
    [Theory]
    [InlineData("1+F")]
    [InlineData("2")]
    [InlineData("3")]
    public void TakeoffTrimMatchesTheTrimSolver(string conf)
    {
        var model = Model();
        var flap = model.Definition.Flaps.Single(f => f.Name == conf);
        int failures = 0;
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
            output.WriteLine($"CONF {conf} CG {sim["mass.cg_pct_mac"]:0.0} % MAC (x {sim["mass.cg_x_m"]:0.000}): solver THS {trim:0.00}° UP, package {table:0.00}° UP");
            if (Math.Abs(trim - table) > 0.3)
                failures++;
        }
        Assert.Equal(0, failures);
    }

    private static (double Slope, double Intercept) Fit((double X, double Y)[] pts)
    {
        double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
        double sxy = pts.Sum(p => (p.X - mx) * (p.Y - my)), sxx = pts.Sum(p => (p.X - mx) * (p.X - mx));
        double slope = sxy / sxx;
        return (slope, my - slope * mx);
    }
}
