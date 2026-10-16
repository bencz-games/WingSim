using WingSim.FlightDynamics.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// Owner report: "at Santos Dumont the 737 barely gets airborne". The physics is right — at the default runway-start
/// load (66.8 t, flaps 5, 18 °C) the FAR take-off field length is 1 557 m and the all-engine lift-off alone takes
/// ≈ 1 000 m; SBRJ 02R/20L has 1 323 m (1 263 m from the line-up point). Real 737-800/MAX operations there use
/// flaps 15–25 at performance-limited weights. The flight setup now computes the take-off as an EFB does; these
/// tests check the calculator against the harness, the Boeing charts and the AFM correction rules.
/// </summary>
public sealed class TakeoffPerformanceCalculatorTests(ITestOutputHelper output)
{
    private static readonly TakeoffPerformanceModel Model = TakeoffPerformanceFitTests.Model();

    private static TakeoffInput Sdu(double mass, double headwind = 0, int rwycc = 6) =>
        new(1323 - 60, 0, 18, headwind, 0, rwycc, mass);

    /// <summary>SBRJ at the default load: flaps 5 does not fit; no flap setting allows 66.8 t; the limit is ≈ 64–65 t (flaps 25).</summary>
    [Fact]
    public void SantosDumontAtTheDefaultLoadIsOverweight()
    {
        var r = Model.Compute(Sdu(66770), "5");
        foreach (var f in r.Flaps)
            output.WriteLine($"flaps {f.Flap.Name,2}: required {f.Required:0} m, limit {f.LimitMass / 1000:0.0} t ({f.Limit}), V1/VR/V2 {f.V1:0}/{f.Vr:0}/{f.V2:0}, 2nd seg {f.ClimbGradient:P1}");
        Assert.InRange(r.Selected.Required, 1500, 1620);       // harness: 1 557 m
        Assert.False(r.WithinLimits);
        Assert.All(r.Flaps, f => Assert.True(f.LimitMass < 66770));
        Assert.Equal("25", r.Recommended.Flap.Name);           // the setting with the highest limit
        Assert.InRange(r.Recommended.LimitMass, 63000, 66000);
    }

    /// <summary>At 60 t the runway allows a take-off; Auto picks the smallest flap that fits, with V-speeds of the harness.</summary>
    [Fact]
    public void SantosDumontAtSixtyTonnes()
    {
        var r = Model.Compute(Sdu(60000));
        output.WriteLine($"60 t: flaps {r.Selected.Flap.Name}, required {r.Selected.Required:0} m of {r.Input.RunwayAvailable:0}, " +
                         $"V1/VR/V2 {r.Selected.V1:0}/{r.Selected.Vr:0}/{r.Selected.V2:0}, limit {r.Selected.LimitMass / 1000:0.0} t, assumed {r.AssumedTemperatureC}");
        Assert.True(r.WithinLimits);
        Assert.True(r.Selected.Required <= r.Input.RunwayAvailable);
        Assert.True(r.Selected.Flap.Name is "10" or "15" or "25", r.Selected.Flap.Name);
        // Speeds as the harness flies them (TakeoffSpeeds.For: the same AFM rules).
        var harness = TakeoffSpeeds.For(60000, int.Parse(r.Selected.Flap.Name, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(harness.V2, r.Selected.V2, 0.6);
        Assert.Equal(harness.Vr, r.Selected.Vr, 0.6);
    }

    /// <summary>Boeing D6-38A004 (737-8, optimum flaps, max thrust): 1 320 m at 65 t SL ISA, 2 030 m at MTOW, 1 951 m at 65 t / 8 000 ft.</summary>
    [Theory]
    [InlineData(0, 15, 65000, 1320)]
    [InlineData(0, 15, 82600, 2030)]
    [InlineData(8000, -0.85, 65000, 1951)]
    public void OptimumFlapFieldLengthMatchesTheBoeingChart(double pa, double oat, double mass, double boeing)
    {
        var input = new TakeoffInput(10000, pa, oat, 0, 0, 6, mass);
        var best = Model.Compute(input).Flaps.Where(f => f.ClimbGradient >= 0.024).Min(f => f.Required);
        output.WriteLine($"{pa} ft {oat} °C {mass / 1000} t: calculator {best:0} m, Boeing {boeing} m ({100 * (best / boeing - 1):+0.0;-0.0} %)");
        Assert.InRange(best / boeing, 0.92, 1.08);
    }

    /// <summary>AFM corrections: 50 % headwind credit, 150 % tailwind penalty, wet runway, contaminated runway flagged.</summary>
    [Fact]
    public void WindAndRunwayCorrections()
    {
        double Required(TakeoffInput i) => Model.Compute(i, "25").Selected.Required;
        double calm = Required(Sdu(62000)), head = Required(Sdu(62000, 10)), tail = Required(Sdu(62000, -10));
        double wet = Required(Sdu(62000, 0, 5));
        output.WriteLine($"62 t F25: calm {calm:0} m, 10 kt head {head:0} m, 10 kt tail {tail:0} m, wet {wet:0} m");
        Assert.InRange(head / calm, 0.90, 0.96);   // ≈ (1 − 5/138)²
        Assert.InRange(tail / calm, 1.18, 1.26);   // ≈ (1 + 15/138)²
        Assert.Equal(1.13, wet / calm, 3);
        Assert.True(Model.Compute(Sdu(62000, 0, 3)).Contaminated);
        Assert.False(Model.Compute(Sdu(55000, 0, 3)).WithinLimits);
    }

    /// <summary>
    /// Assumed temperature (AC 25-13): on a long runway at a light weight the calculator reduces thrust by up to 25 %
    /// via an assumed temperature well above the OAT; on a limiting runway none is allowed.
    /// </summary>
    [Fact]
    public void AssumedTemperatureOnlyWhenThereIsMargin()
    {
        var longRunway = Model.Compute(new TakeoffInput(3700, 2459, 22, 0, 0, 6, 62000), "5");   // SBGR 10L, 62 t
        var limiting = Model.Compute(Sdu(64000), "25");
        output.WriteLine($"SBGR 3 700 m, 62 t F5: assumed {longRunway.AssumedTemperatureC} °C; SBRJ 64 t F25: {limiting.AssumedTemperatureC}");
        Assert.NotNull(longRunway.AssumedTemperatureC);
        Assert.InRange(longRunway.AssumedTemperatureC!.Value, 40, 92);
        double oatK = 22 + 273.15;
        double reduction = 1 - Model.StaticThrust(2459, oatK, longRunway.AssumedTemperatureC.Value + 273.15) / Model.StaticThrust(2459, oatK);
        Assert.InRange(reduction, 0.0, 0.2501);
        Assert.Null(limiting.AssumedTemperatureC);
    }

    /// <summary>
    /// The calculator's static thrust is the engine's own (TurbofanComponent.StaticTakeoffThrust): per engine 130.4 kN
    /// flat to ISA+15, 117.3 kN at 40 °C (−1 %/K above the corner), 115.8 kN at 4 000 ft ISA+15 — the values the
    /// harness measures on the brakes (docs/research/07 §2.2, SBRJ/flaps 10 runs).
    /// </summary>
    [Theory]
    [InlineData(0, 15, 130.4)]
    [InlineData(0, 30, 130.4)]
    [InlineData(0, 40, 117.3)]
    [InlineData(4000, 22.1, 115.8)]
    public void StaticThrustIsTheEnginesBrakeReleaseThrust(double pa, double oatC, double kn)
    {
        double perEngine = Model.StaticThrust(pa, oatC + 273.15) / 2 / 1000;
        output.WriteLine($"{pa} ft {oatC} °C: {perEngine:0.0} kN per engine (harness {kn})");
        Assert.Equal(kn, perEngine, 0.6);
    }

    /// <summary>
    /// Take-off trim from the CG: the default load (CG 24 % MAC) gets ≈ 4.0 u with flaps 5 (3.6 u before the derived Fowler
    /// flap moment of research 14 FECHA 1.8; the 737 FCOM tables, ≈ 8.5 → 2.5 u from 9 to 33 % MAC, give ≈ 4.8 u at 24 %);
    /// a forward CG more nose-up trim, an aft CG less (≈ 2.9 u per 10 % MAC, the FCOM's ≈ 2.5).
    /// </summary>
    [Fact]
    public void TakeoffTrimFollowsTheCg()
    {
        var mid = Model.Compute(Sdu(60000) with { CgX = -18.572 }, "5");
        var fwd = Model.Compute(Sdu(60000) with { CgX = -18.25 }, "5");
        var aft = Model.Compute(Sdu(60000) with { CgX = -18.80 }, "5");
        output.WriteLine($"flaps 5: CG {mid.CgPercentMac:0.0} % MAC → {mid.Selected.StabTrim:0.00} u; {fwd.CgPercentMac:0.0} % → {fwd.Selected.StabTrim:0.00} u; {aft.CgPercentMac:0.0} % → {aft.Selected.StabTrim:0.00} u");
        Assert.InRange(mid.CgPercentMac, 22, 26);
        Assert.InRange(mid.Selected.StabTrim, 3.5, 5.0);
        Assert.True(fwd.Selected.StabTrim > mid.Selected.StabTrim && mid.Selected.StabTrim > aft.Selected.StabTrim);
        double perTenPercent = (fwd.Selected.StabTrim - aft.Selected.StabTrim) / ((aft.CgPercentMac - fwd.CgPercentMac) / 10);
        Assert.InRange(perTenPercent, 2.0, 3.5);
    }
}
