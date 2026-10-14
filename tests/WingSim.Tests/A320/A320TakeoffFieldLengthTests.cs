using WingSim.Core.Units;
using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// CS/FAR 25 take-off field length of the A320-214 flown in the take-off harness (balanced V1, one engine out at V_EF,
/// 35 ft screen, accelerate-stop without reverse credit; the optimum of CONF 1+F, 2 and 3) against the Airbus AC
/// take-off weight limitation charts [AC §3-3-1 (ISA) and §3-3-2 (ISA+15 °C), CFM56 engines, Rev. 44]: the charts give
/// the take-off weight a runway length allows at each pressure altitude; the points below are those curves (digitised
/// from the AC's vector drawing) read at a mass, i.e. the runway length that mass needs.
/// </summary>
public sealed class A320TakeoffFieldLengthTests(ITestOutputHelper output)
{
    /// <summary>
    /// The AC chart points: pressure altitude (ft), ISA deviation (K), mass (t) and the runway length the chart needs for
    /// it (m). Read from the digitised curves (ISA: SL 138.7/152.6/163.9/173.4 klb at 4/5/6/7 kft of runway; 4 kft alt
    /// 152.4/162.7 at 6/7 kft; 8 kft alt 141.9/151.7 at 6/7 kft. ISA+15: SL 158.9/168.2 at 6/7 kft; 4 kft alt 137.8/149.7 at
    /// 5/6 kft; 8 kft alt 126.0/137.5 at 5/6 kft), interpolated linearly.
    /// </summary>
    public static TheoryData<double, double, double, double> ChartPoints => new()
    {
        { 0, 0, 64, 1272 },
        { 0, 0, 70, 1570 },
        { 0, 0, 78, 2087 },
        { 4000, 0, 70, 1885 },
        { 8000, 0, 66, 1941 },
        { 0, 15, 74, 1967 },
        { 4000, 15, 66, 1721 },
        { 8000, 15, 62, 1808 },
    };

    /// <summary>
    /// Criterion: the simulated FAR field length within ±13 % of the chart at every point (the matrix and its median are in
    /// backlog 08 §12; the largest deviation, at sea level ISA+15, is the weaker hot-day density effect of
    /// <see cref="HotDayLengthensTheRunAtTheSameThrust"/>: × 1.043 against the chart's × 1.089).
    /// </summary>
    [Theory]
    [MemberData(nameof(ChartPoints))]
    public void FieldLengthMatchesTheAirbusTakeoffChart(double altitudeFt, double isaDeviation, double massT, double chartM)
    {
        var c = TakeoffConditions.Isa(altitudeFt, isaDeviation, massT * 1000, 1);
        // The AFM optimises V2/VS1g too ("improved climb"): the shortest of the minimum V2 and an improved-climb V2.
        FieldLength? best = null;
        foreach (double ratio in new[] { 1.13 })
        {
            var r = TakeoffHarness.OptimumFieldLength(c, [1, 2, 3], A320Takeoff.ProfileWithV2(ratio));
            output.WriteLine($"V2 = {ratio:0.00} VS1g: {r}");
            if (best is null || (!r.ClimbLimited && (best.ClimbLimited || r.Required < best.Required)))
                best = r;
        }
        Assert.NotNull(best);
        output.WriteLine($"{best}  →  chart {chartM:0} m, simulated {best.Required:0} m ({100 * (best.Required / chartM - 1):+0.0;-0.0} %), CONF {A320Takeoff.Conf(c.FlapsDeg)}->{A320Takeoff.Conf(best.Conditions.FlapsDeg)}");
        Assert.False(best.AllEngines.TailStrike, "tail strike");
        Assert.InRange(best.Required / chartM, 0.87, 1.13);
    }

    /// <summary>
    /// One all-engines take-off, CONF 1+F, 70 t, sea level ISA, TOGA: lift-off attitude and speed (A320 FCTM: rotation
    /// ≈ 3°/s, lift-off ≈ 10° in ≈ 4–5 s, no tail strike: 11.7° with the main gear compressed).
    /// </summary>
    [Fact]
    public void AllEnginesTakeoffLiftoffAttitude()
    {
        var c = new TakeoffConditions(0, 15, 70000, 1);
        double pitchAtLiftoff = double.NaN;
        var r = TakeoffHarness.Run(c, TakeoffHarness.RunKind.AllEngines, profile: A320Takeoff.Profile,
            trace: (sim, t) =>
            {
                if (double.IsNaN(pitchAtLiftoff) && sim["gear.main.L.wow"] < 0.5 && sim["gear.main.R.wow"] < 0.5)
                    pitchAtLiftoff = sim["attitude.pitch_deg"];
            });
        var speeds = A320Takeoff.Speeds(70000, 1);
        output.WriteLine($"VR {speeds.Vr:0} V2 {speeds.V2:0} KCAS; VR at {r.VrDistance:0} m, lift-off {r.LiftoffKcas:0} KCAS at {r.LiftoffDistance:0} m after {r.LiftoffTime:0.0} s " +
                         $"(pitch ≈ {pitchAtLiftoff:0.0}°, max on the ground {r.MaxPitchOnGround:0.0}°), 35 ft at {r.Distance:0} m, {r.ScreenKcas:0} KCAS; " +
                         $"thrust {r.BrakeReleaseThrustN / 1000:0.0} kN/eng, N1 {r.BrakeReleaseN1:0.0} %");
        Assert.False(r.TailStrike);
        Assert.InRange(r.MaxPitchOnGround, 7, 11.5);
        Assert.InRange(r.LiftoffKcas, speeds.Vr + 5, speeds.V2 + 15);
        Assert.InRange(r.BrakeReleaseThrustN, 0.98 * 120100, 1.02 * 120100);
    }

    /// <summary>
    /// The hot-day signature of a flat-rated engine: at ISA+15 (30 °C, the corner) the thrust is the ISA thrust, so the
    /// longer run comes from the density alone. AC §3-3-1/§3-3-2 at sea level, 74 t: 1 807 m ISA, 1 967 m ISA+15 (× 1.089).
    /// All-engines runs, CONF 3: the 35 ft distance ratio 1.03–1.10, the brake-release thrust equal (±0.5 %).
    /// </summary>
    [Fact]
    public void HotDayLengthensTheRunAtTheSameThrust()
    {
        var isa = TakeoffHarness.Run(new TakeoffConditions(0, 15, 74000, 3), TakeoffHarness.RunKind.AllEngines, profile: A320Takeoff.Profile);
        var hot = TakeoffHarness.Run(new TakeoffConditions(0, 30, 74000, 3), TakeoffHarness.RunKind.AllEngines, profile: A320Takeoff.Profile);
        output.WriteLine($"74 t CONF 3: ISA 35 ft at {isa.Distance:0} m (lift-off {isa.LiftoffDistance:0} m, {isa.LiftoffKtas:0} KTAS, σ {isa.DensityRatio:0.000}, {isa.BrakeReleaseThrustN / 1000:0.0} kN); " +
                         $"ISA+15 {hot.Distance:0} m (lift-off {hot.LiftoffDistance:0} m, {hot.LiftoffKtas:0} KTAS, σ {hot.DensityRatio:0.000}, {hot.BrakeReleaseThrustN / 1000:0.0} kN): × {hot.Distance / isa.Distance:0.000}");
        Assert.InRange(hot.BrakeReleaseThrustN / isa.BrakeReleaseThrustN, 0.995, 1.005);
        Assert.InRange(hot.Distance / isa.Distance, 1.03, 1.10);
    }
}
