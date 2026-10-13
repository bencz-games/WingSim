using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.Initialization;
using WingSim.FlightDynamics.Performance;
using WingSim.FlightDynamics.Propulsion;
using WingSim.Packages.Performance;
using WingSim.Packages;
using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// The 737 MAX 8 take-off performance data (<c>performance.json</c>, the "AFM" the flight-setup calculator uses)
/// is a fit of the simulator's own FAR 25 take-offs (<see cref="TakeoffHarness"/>, validated against the Boeing
/// D6-38A004 charts in docs/research/07): per flap, field length = C + K·(W/W_ref)²/(σ·T/T_ref) (ground run
/// s ∝ V_LOF²/ā with V_LOF² ∝ W/σ and ā ∝ T/W) and second-segment gradient γ = A·T/W − B. The points are the
/// harness results of docs/research/07 §3.2 plus SBRJ (Santos Dumont) runs at 18 °C and flaps 1/10 points.
/// </summary>
public sealed class TakeoffPerformanceFitTests(ITestOutputHelper output)
{
    /// <summary>(flap, pressure altitude ft, ISA deviation K, mass t, FAR field length m, 2nd-segment gradient %).</summary>
    internal static readonly (int Flap, double Pa, double Isa, double MassT, double Fl, double Gradient)[] Points =
    [
        // docs/research/07 §3.2 (optimum-flap matrix, WingSim column)
        (25, 0, 0, 65.0, 1284, 6.7), (25, 0, 0, 70.0, 1481, 5.4), (25, 0, 0, 75.0, 1699, 4.2), (25, 0, 0, 82.6, 2072, 2.8),
        (25, 2000, 0, 70.0, 1654, 4.4), (15, 2000, 0, 82.6, 2487, 2.7), (25, 4000, 0, 65.0, 1608, 4.6), (25, 4000, 0, 75.0, 2137, 2.5),
        (5, 4000, 0, 82.6, 2880, 2.8), (25, 8000, 0, 65.0, 2048, 2.8), (15, 8000, 0, 70.0, 2554, 2.5), (5, 8000, 0, 75.0, 3036, 2.4),
        (25, 0, 15, 65.0, 1340, 6.7), (25, 0, 15, 75.0, 1776, 4.3), (25, 0, 15, 82.6, 2166, 2.8), (25, 4000, 15, 65.0, 1681, 4.6),
        (25, 4000, 15, 75.0, 2238, 2.5), (5, 4000, 15, 82.6, 3015, 2.8), (25, 8000, 15, 65.0, 2145, 2.8), (5, 8000, 15, 75.0, 3183, 2.4),
        (25, 0, 25, 70.0, 1765, 3.9), (25, 0, 25, 75.0, 2024, 2.9), (5, 0, 25, 82.6, 2729, 3.0), (15, 4000, 25, 70.0, 2406, 2.9),
        (5, 4000, 25, 75.0, 2858, 2.8), (1, 8000, 25, 70.0, 3911, 3.1), (25, 0, 35, 65.0, 1771, 3.4), (15, 0, 35, 70.0, 2205, 3.0),
        (5, 0, 35, 75.0, 2618, 2.9), (15, 4000, 35, 65.0, 2419, 2.5), (1, 4000, 35, 70.0, 3558, 3.3), (1, 8000, 35, 65.0, 3961, 2.8),
        // SBRJ, sea level, 18 °C (ISA+3), harness 2026-10-12
        (25, 0, 3, 66.77, 1361, 6.20), (25, 0, 3, 60.0, 1128, 8.94), (15, 0, 3, 66.77, 1464, 6.91), (15, 0, 3, 58.0, 1131, 9.91),
        (5, 0, 3, 66.77, 1557, 7.70), (10, 0, 3, 66.77, 1497, 7.28),
        // flaps 1 and 10 (harness 2026-10-12)
        (1, 0, 0, 65.0, 1823, 9.03), (1, 0, 15, 75.0, 2442, 6.66), (10, 4000, 15, 70.0, 2130, 4.57),
    ];

    private static readonly string PackageDir = Path.Combine(AppContext.BaseDirectory, "data", "aircraft", "b737-max8");

    internal static TakeoffPerformanceModel Model()
    {
        var package = AircraftPackage.Load(PackageDir);
        var fm = FlightDynamicsModel.Load(Path.Combine(package.Directory, package.Manifest.FlightModel!));
        return TakeoffPerformanceModel.Create(package.Performance!.Takeoff!, fm.Components.OfType<TurbofanComponent>().ToArray());
    }

    private static (double X, double TOverW, double Sigma) Variables(TakeoffPerformanceModel model, double pa, double isa, double massKg)
    {
        double oat = StandardAtmosphere.Temperature(pa * Units.FeetToMeters) + isa;
        double thrust = model.StaticThrust(pa, oat);
        double sigma = TakeoffPerformanceModel.DensityRatio(pa, oat);
        double w = massKg / model.Definition.ReferenceMass;
        return (w * w / (sigma * thrust / model.ReferenceThrust), thrust / (massKg * 9.80665), sigma);
    }

    /// <summary>Least-squares fit per flap; prints the coefficients and checks the package's against them.</summary>
    [Fact]
    public void PackageCoefficientsReproduceTheHarness()
    {
        var model = Model();
        int failures = 0;
        foreach (var flap in model.Definition.Flaps)
        {
            int deg = int.Parse(flap.Name, System.Globalization.CultureInfo.InvariantCulture);
            var pts = Points.Where(p => p.Flap == deg).ToArray();
            if (pts.Length >= 2)
            {
                var (k, c) = Fit(pts.Select(p => (Variables(model, p.Pa, p.Isa, p.MassT * 1000).X, p.Fl)).ToArray());
                var (a, b) = Fit(pts.Select(p => (Variables(model, p.Pa, p.Isa, p.MassT * 1000).TOverW, p.Gradient / 100)).ToArray());
                output.WriteLine($"flap {deg}: fit K {k:0.0} m, C {c:0.0} m; climb A {a:0.0000}, B {-b:0.0000} ({pts.Length} points)");
            }
            foreach (var p in pts)
            {
                var v = Variables(model, p.Pa, p.Isa, p.MassT * 1000);
                double fl = flap.FieldLengthC + flap.FieldLengthK * v.X;
                double gradient = flap.ClimbA * v.TOverW - flap.ClimbB;
                output.WriteLine($"   {p.Pa,5} ft ISA{p.Isa:+0;-0} {p.MassT,5:0.0} t: harness {p.Fl,5:0} m / {p.Gradient:0.0} %, model {fl,5:0} m ({100 * (fl / p.Fl - 1):+0.0;-0.0} %) / {100 * gradient:0.0} %");
                if (Math.Abs(fl / p.Fl - 1) > 0.05 || Math.Abs(100 * gradient - p.Gradient) > 0.7)
                    failures++;
            }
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

    /// <summary>
    /// The trim the TrimSolver needs to hold the initial climb at V2 + 15 kt with take-off thrust (climb angle iterated
    /// until the thrust levers are fully forward), gear down, for a cargo-heavy (forward) or cabin-heavy (aft) load.
    /// </summary>
    internal static (double Trim, double Cg) SolverTakeoffTrim(TakeoffFlapDefinition flap, double cabin, double cargo)
    {
        var model = Model();
        using var sim = new SimHarness();
        sim["payload.cabin.kg"] = cabin;
        sim["payload.cargo.kg"] = cargo;
        foreach (var (k, v) in flap.State)
            sim[k] = v;
        sim.Aircraft.FlightModel.Mass.SyncFromBus();
        var (_, _, v2) = model.Speeds(flap, sim.Aircraft.FlightModel.Mass.Properties.Mass);
        double gamma = 8 * Math.PI / 180;
        for (int i = 0; i < 4; i++)
        {
            var r = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 300 }, Math.PI / 2, TrimSpeed.Kcas(v2 + 15), gamma, gearDown: true);
            Assert.True(r.Converged, r.ToString());
            gamma += (1.0 - sim["controls.throttle.1"]) * 0.25;
        }
        return (sim["controls.stab_trim"], sim["mass.cg_x_m"]);
    }

    /// <summary>The package's take-off trim schedule reproduces the TrimSolver at a forward and an aft CG (±0.3 u).</summary>
    [Theory]
    [InlineData("5")]
    [InlineData("25")]
    public void TakeoffTrimMatchesTheTrimSolver(string flapName)
    {
        var model = Model();
        var flap = model.Definition.Flaps.Single(f => f.Name == flapName);
        foreach (var (cabin, cargo) in new[] { (0.0, 14500.0), (14500.0, 0.0), (12000.0, 2500.0) })
        {
            var (trim, cg) = SolverTakeoffTrim(flap, cabin, cargo);
            double table = model.StabTrim(flap, cg);
            double mac = 100 * (model.Definition.Lemac - cg) / model.Definition.Mac;
            output.WriteLine($"flaps {flapName}, CG {cg:0.000} m ({mac:0.0} % MAC): solver {trim:0.00} u, package {table:0.00} u");
            Assert.Equal(trim, table, 0.3);
        }
    }
}
