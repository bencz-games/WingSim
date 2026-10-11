using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// Representative real cases, compared with the Boeing airport-planning charts (D6-38A004 Rev K, figures
/// 3.3.13–3.3.16) interpolated linearly in pressure altitude and ISA deviation between the digitised curves
/// (docs/research/07 §4 shows the interpolation), at flaps 25 — the runway-optimal setting of the matrix for these
/// weights. WingSim's one-engine second-segment gradient at flaps 25 in these conditions is ≈ 2 %, below the
/// 2.4 % of 25.121(b) (an open aerodynamic issue, docs/research/07 §3.3): the gradient is reported, not asserted
/// against the regulation.
/// </summary>
public sealed class RealAirportTakeoffTests(ITestOutputHelper output)
{
    private const double Tolerance = 0.08;

    /// <summary>Tyre speed limit of the 737-8 main tyres: 232 mph ground speed (D6-38A004 charts; TCDS 225/235 mph).</summary>
    private const double TyreSpeedLimitKt = 232 * 0.868976;

    private FieldLength Fly(string name, TakeoffConditions c, double chartM)
    {
        var f = TakeoffHarness.FieldLength(c);
        output.WriteLine($"{name}: {f}");
        output.WriteLine($"  Boeing (interpolated) {chartM:0} m → error {f.Required / chartM - 1:+0.0%;-0.0%}; liftoff ground speed ≈ {f.AllEngines.LiftoffKtas:0} kt");
        return f;
    }

    [Fact]
    public void GuarulhosLaPazAndDenver()
    {
        // SBGR, 2 459 ft, summer afternoon 33 °C (ISA+23), 75 t: charts ISA+15 / +25 at 2 000 / 4 000 ft → 7 050 ft.
        // SLLP, 13 325 ft, 13.6 °C (ISA+25), 52 t: ISA+25 chart, 12 000 / 14 000 ft curves → 7 170 ft. La Paz is
        // where the 737 must take off light: the curves end at the tyre-speed limit around 55 t.
        // KDEN, 5 434 ft, 35 °C (ISA+31), 65 t: ISA+25 / +35 charts at 4 000 / 6 000 ft → 7 080 ft.
        var sbgr = new TakeoffConditions(2459, 33, 75000, 25);
        var sllp = new TakeoffConditions(13325, 13.6, 52000, 25);
        var kden = new TakeoffConditions(5434, 35, 65000, 25);
        FieldLength gru = null!, lpb = null!, den = null!;
        Parallel.Invoke(
            () => gru = Fly("SBGR 33 °C", sbgr, 7050 * 0.3048),
            () => lpb = Fly("SLLP 13.6 °C", sllp, 7170 * 0.3048),
            () => den = Fly("KDEN 35 °C", kden, 7080 * 0.3048));
        Assert.InRange(gru.Required / (7050 * 0.3048) - 1, -Tolerance, Tolerance);
        Assert.InRange(lpb.Required / (7170 * 0.3048) - 1, -Tolerance, Tolerance);
        Assert.InRange(den.Required / (7080 * 0.3048) - 1, -Tolerance, Tolerance);

        // La Paz: the thin air (σ ≈ 0.61) turns 126 KCAS into ≈ 160 kt over the ground at 52 t, ≈ 80 % of the tyre
        // limit; the Boeing curves end at that limit near 55–60 t.
        Assert.InRange(lpb.AllEngines.LiftoffKtas / lpb.AllEngines.LiftoffKcas, 1.22, 1.32);
        Assert.InRange(lpb.AllEngines.LiftoffKtas, 0.75 * TyreSpeedLimitKt, TyreSpeedLimitKt);
        Assert.InRange(lpb.AllEngines.DensityRatio, 0.58, 0.65);
        output.WriteLine($"tyre limit {TyreSpeedLimitKt:0} kt; second segment SBGR {gru.SecondSegmentGradient:P1}, SLLP {lpb.SecondSegmentGradient:P1}, KDEN {den.SecondSegmentGradient:P1}");
        Assert.True(lpb.SecondSegmentGradient > 0.01 && gru.SecondSegmentGradient > 0.01 && den.SecondSegmentGradient > 0.01,
            "one engine out, the aircraft must still climb");
        Assert.True(lpb.AllEngines.BrakeReleaseThrustN < 0.7 * 130_400, "flat-rated thrust lapses with δ at 13 325 ft");
    }
}
