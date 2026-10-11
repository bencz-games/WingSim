using Xunit.Abstractions;

namespace WingSim.Tests.Performance;

/// <summary>
/// FAR 25 take-off field length of the 737 MAX 8 flown in the full simulation against the Boeing airport-planning
/// charts (D6-38A004 Rev K, figures 3.3.13–3.3.16): the anchors of the chart family and the hot-day signature of
/// the flat-rated engine. The flap setting is the optimum found by the full matrix (<see cref="TakeoffMatrixReport"/>,
/// docs/research/07 §3).
/// </summary>
public sealed class TakeoffFieldLengthTests(ITestOutputHelper output)
{
    /// <summary>
    /// Allowed deviation from the chart (task target 5–8 %). The points below are runway limited at the flap
    /// setting the matrix found optimal; the matrix's larger errors sit where WingSim's one-engine second-segment
    /// gradient forces a lower flap than Boeing's (docs/research/07 §3.3).
    /// </summary>
    public const double Tolerance = 0.08;

    private FieldLength Fly(TakeoffConditions c, double chartM)
    {
        var f = TakeoffHarness.FieldLength(c);
        output.WriteLine(f.ToString());
        output.WriteLine($"Boeing {chartM:0} m → error {f.Required / chartM - 1:+0.0%;-0.0%}");
        return f;
    }

    [Fact]
    public void StandardDayAndTheFlatRatingCorner()
    {
        // Sea level, MTOW: ISA (6 660 ft) and ISA+15 = 30 °C, the corner point (7 000 ft).
        FieldLength isa = null!, hot = null!;
        Parallel.Invoke(
            () => isa = Fly(TakeoffConditions.Isa(0, 0, 82600, 25), 6660 * 0.3048),
            () => hot = Fly(TakeoffConditions.Isa(0, 15, 82600, 25), 7000 * 0.3048));
        Assert.InRange(isa.Required / (6660 * 0.3048) - 1, -Tolerance, Tolerance);
        Assert.InRange(hot.Required / (7000 * 0.3048) - 1, -Tolerance, Tolerance);
        // Flat rated: thrust is the same at 15 and 30 °C, so the field grows only with the TAS (√(T/T0) → +2.6 %
        // in speed, ≈ +5 % in distance). Boeing: ×1.051.
        double ratio = hot.Required / isa.Required;
        output.WriteLine($"ISA+15 / ISA = {ratio:0.000} (Boeing 1.051); thrust {hot.AllEngines.BrakeReleaseThrustN / isa.AllEngines.BrakeReleaseThrustN:0.000}, " +
                         $"VLOF TAS {hot.AllEngines.LiftoffKtas / isa.AllEngines.LiftoffKtas:0.000}");
        Assert.InRange(ratio, 1.02, 1.09);
        Assert.InRange(hot.AllEngines.BrakeReleaseThrustN / isa.AllEngines.BrakeReleaseThrustN, 0.995, 1.005);
    }

    [Fact]
    public void HotAndHighLengthenTheRoll()
    {
        // Above the corner (ISA+35, 50 °C, 65 t: 5 780 ft) and high (8 000 ft ISA, 75 t: 9 420 ft).
        FieldLength hot = null!, high = null!, reference = null!;
        Parallel.Invoke(
            () => hot = Fly(TakeoffConditions.Isa(0, 35, 65000, 25), 5780 * 0.3048),
            () => high = Fly(TakeoffConditions.Isa(8000, 0, 75000, 15), 9420 * 0.3048),
            () => reference = Fly(TakeoffConditions.Isa(0, 0, 70000, 25), 4900 * 0.3048));
        Assert.InRange(hot.Required / (5780 * 0.3048) - 1, -Tolerance, Tolerance);
        Assert.InRange(high.Required / (9420 * 0.3048) - 1, -Tolerance, Tolerance);
        // Same KCAS, higher TAS: VLOF(TAS)/VLOF(CAS) ≈ 1/√σ at 8 000 ft (σ = 0.786 → ×1.128).
        double tasGain = high.AllEngines.LiftoffKtas / high.AllEngines.LiftoffKcas;
        Assert.InRange(tasGain, 1.10, 1.15);
        // Thrust lapse: ≈ 0.79 of the sea-level thrust at 8 000 ft, ≈ 0.80 at 50 °C (1 %/K above the corner).
        Assert.InRange(high.AllEngines.BrakeReleaseThrustN / reference.AllEngines.BrakeReleaseThrustN, 0.75, 0.82);
        Assert.InRange(hot.AllEngines.BrakeReleaseThrustN / reference.AllEngines.BrakeReleaseThrustN, 0.77, 0.83);
        // Second segment: thinner air and less thrust cut the one-engine gradient.
        Assert.True(high.SecondSegmentGradient < reference.SecondSegmentGradient - 0.01, "8 000 ft must cut the second-segment gradient");
        Assert.True(high.Required > reference.Required * 1.6);
    }
}
