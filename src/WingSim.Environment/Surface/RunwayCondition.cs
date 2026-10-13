namespace WingSim.Environment.Surface;

/// <summary>Runway surface contaminant (ICAO GRF terminology).</summary>
public enum RunwayContaminant
{
    /// <summary>No contaminant.</summary>
    Dry = 0,
    /// <summary>Damp or wet, water depth ≤ 3 mm.</summary>
    Wet,
    /// <summary>Wet runway reported as slippery.</summary>
    SlipperyWet,
    /// <summary>Frost (ice crystals, typically &lt; 1 mm).</summary>
    Frost,
    /// <summary>Standing water deeper than 3 mm.</summary>
    StandingWater,
    /// <summary>Slush (water-saturated snow).</summary>
    Slush,
    /// <summary>Dry snow.</summary>
    DrySnow,
    /// <summary>Wet snow.</summary>
    WetSnow,
    /// <summary>Compacted snow (RWYCC depends on OAT).</summary>
    CompactedSnow,
    /// <summary>Dry or wet snow on top of compacted snow.</summary>
    SnowOnCompactedSnow,
    /// <summary>Ice.</summary>
    Ice,
    /// <summary>Wet ice (RWYCC 0).</summary>
    WetIce,
    /// <summary>Water on top of compacted snow.</summary>
    WaterOnCompactedSnow,
    /// <summary>Dry or wet snow on top of ice.</summary>
    SnowOnIce,
}

/// <summary>
/// Condition of one runway third: contaminant, depth, coverage and the resulting Runway Condition Code.
/// Data only — the landing-gear model turns it into tyre friction, contaminant drag and aquaplaning.
/// </summary>
/// <param name="Rwycc">Runway Condition Code 0 (nil braking) – 6 (dry).</param>
/// <param name="Contaminant">Dominant contaminant.</param>
/// <param name="Depth">Contaminant depth, m.</param>
/// <param name="Coverage">Fraction of the third covered, 0–1.</param>
/// <param name="Grooved">Grooved or porous-friction-course surface (14 CFR 25.109(d)).</param>
public readonly record struct RunwayCondition(int Rwycc, RunwayContaminant Contaminant, double Depth = 0, double Coverage = 1, bool Grooved = false)
{
    /// <summary>Dry runway, RWYCC 6.</summary>
    public static RunwayCondition Dry => new(6, RunwayContaminant.Dry);

    /// <summary>
    /// Assesses the RWYCC with the ICAO Runway Condition Assessment Matrix (RCAM; PANS-Aerodromes,
    /// ICAO Doc 9981, and Circular 355 — Global Reporting Format, applicable since Nov 2021):
    /// 6 dry; 5 frost, wet (≤ 3 mm), slush/dry snow/wet snow ≤ 3 mm; 4 compacted snow at OAT ≤ −15 °C;
    /// 3 slippery wet, dry/wet snow &gt; 3 mm, snow on compacted snow, compacted snow at OAT &gt; −15 °C;
    /// 2 standing water or slush &gt; 3 mm; 1 ice; 0 wet ice, water on compacted snow, snow on ice.
    /// A contaminant covering 25 % or less of the third is reported as RWYCC 6.
    /// </summary>
    /// <param name="contaminant">Contaminant.</param>
    /// <param name="depth">Depth, m.</param>
    /// <param name="outsideAirTemperature">OAT, K (only matters for compacted snow).</param>
    /// <param name="coverage">Coverage 0–1.</param>
    /// <param name="grooved">Grooved surface.</param>
    public static RunwayCondition Assess(RunwayContaminant contaminant, double depth = 0, double outsideAirTemperature = 273.15,
        double coverage = 1, bool grooved = false)
    {
        const double threeMm = 0.003;
        bool deep = depth > threeMm;
        int code = contaminant switch
        {
            RunwayContaminant.Dry => 6,
            RunwayContaminant.Frost => 5,
            RunwayContaminant.Wet => deep ? 2 : 5,
            RunwayContaminant.SlipperyWet => 3,
            RunwayContaminant.StandingWater => deep ? 2 : 5,
            RunwayContaminant.Slush => deep ? 2 : 5,
            RunwayContaminant.DrySnow or RunwayContaminant.WetSnow => deep ? 3 : 5,
            RunwayContaminant.CompactedSnow => outsideAirTemperature <= 273.15 - 15 ? 4 : 3,
            RunwayContaminant.SnowOnCompactedSnow => 3,
            RunwayContaminant.Ice => 1,
            RunwayContaminant.WetIce or RunwayContaminant.WaterOnCompactedSnow or RunwayContaminant.SnowOnIce => 0,
            _ => 6,
        };
        if (contaminant != RunwayContaminant.Dry && coverage <= 0.25)
            code = 6;
        return new RunwayCondition(code, contaminant, depth, Math.Clamp(coverage, 0, 1), grooved);
    }

    /// <summary>
    /// Indicative airplane braking coefficient μ_B (with anti-skid, not tyre peak μ) for the RWYCC:
    /// 6 ≈ 0.40, 5 ≈ 0.25, 4 ≈ 0.20, 3 ≈ 0.15, 2 ≈ 0.10, 1 ≈ 0.07, 0 ≈ 0.05 (doc 03 §7.4).
    /// <b>Estimate</b> for calibration only — check against AMC 25.1591 / AC 25-32 before tuning the gear.
    /// For wet runways the 14 CFR 25.109(c) μ(V, tyre pressure) curve is the better source.
    /// </summary>
    public double IndicativeBrakingCoefficient => Rwycc switch
    {
        >= 6 => 0.40,
        5 => 0.25,
        4 => 0.20,
        3 => 0.15,
        2 => 0.10,
        1 => 0.07,
        _ => 0.05,
    };
}

/// <summary>
/// Runway condition report: one <see cref="RunwayCondition"/> per third (touchdown, midpoint, roll-out),
/// as in the GRF "RWYCC 5/5/3" format.
/// </summary>
public readonly record struct RunwayConditionReport(RunwayCondition Touchdown, RunwayCondition Midpoint, RunwayCondition Rollout)
{
    /// <summary>Dry runway, 6/6/6.</summary>
    public static RunwayConditionReport Dry => Uniform(RunwayCondition.Dry);

    /// <summary>The same condition on all three thirds.</summary>
    public static RunwayConditionReport Uniform(RunwayCondition condition) => new(condition, condition, condition);

    /// <summary>Worst third (lowest RWYCC).</summary>
    public RunwayCondition Lowest
    {
        get
        {
            var worst = Touchdown;
            if (Midpoint.Rwycc < worst.Rwycc) worst = Midpoint;
            if (Rollout.Rwycc < worst.Rwycc) worst = Rollout;
            return worst;
        }
    }

    /// <summary>Condition at a fraction 0–1 of the runway length from the threshold in use.</summary>
    public RunwayCondition At(double fractionOfLength) => fractionOfLength < 1.0 / 3 ? Touchdown
        : fractionOfLength < 2.0 / 3 ? Midpoint : Rollout;
}
