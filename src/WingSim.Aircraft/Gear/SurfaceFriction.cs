using WingSim.Physics.Contact;

namespace WingSim.Aircraft.Gear;

/// <summary>Grip of a surface relative to dry pavement, as seen by one tyre at one speed.</summary>
public readonly record struct SurfaceGrip(double PeakFactor, double SlidingFactor, double RollingFactor)
{
    public static readonly SurfaceGrip Dry = new(1, 1, 1);
}

/// <summary>
/// Per-surface friction (in the spirit of JSBSim's FGSurface: friction factors and rolling resistance per
/// surface, studied, not copied) plus runway contamination.
/// <para>
/// Contamination is described with the ICAO GRF / FAA TALPA Runway Condition Code (RWYCC 6 = dry … 0 = nil)
/// and the contaminant depth, both read from the variable bus (<c>runway.rwycc</c>,
/// <c>runway.contaminant_depth_mm</c>) so the weather/environment layer or the UI can drive them without
/// the gear knowing where they come from. RWYCC only applies to paved surfaces.
/// </para>
/// <para>
/// Peak-μ factors per code are estimates [est] chosen so that the dry-tyre μ_peak of 0.8 maps to the
/// tyre–runway friction implied by the TALPA braking-action categories (good ≈ 0.55 falling with speed,
/// medium ≈ 0.3, poor ≈ 0.12, nil ≈ 0.06), with the wet-runway speed dependence of Yager et al. (1990,
/// 737/727 tests) and dynamic hydroplaning above V_p = 9·√p kt (Horne &amp; Dreher, NASA TN D-2056) when the
/// standing water or slush is deeper than ≈ 3 mm.
/// </para>
/// </summary>
public static class SurfaceFriction
{
    /// <summary>RWYCC for a dry runway (the default when nothing sets the condition).</summary>
    public const int Dry = 6;

    /// <summary>Contaminant depth from which dynamic hydroplaning is possible, mm.</summary>
    public const double HydroplaningDepth = 3.0;

    /// <summary>Residual friction factor of a fully hydroplaning tyre (μ ≈ 0.05–0.1).</summary>
    public const double HydroplaningFloor = 0.1;

    /// <summary>
    /// Grip for <paramref name="surface"/> under condition code <paramref name="rwycc"/> at ground speed
    /// <paramref name="speed"/> (m/s) for a tyre whose dynamic hydroplaning speed is <paramref name="hydroplaningSpeed"/>.
    /// </summary>
    public static SurfaceGrip Evaluate(SurfaceType surface, double rwycc, double depthMm, double speed, double hydroplaningSpeed)
    {
        // Unpaved surfaces: soft ground has less grip and much more rolling resistance (×3–5 on grass).
        switch (surface)
        {
            case SurfaceType.Grass:
                return new SurfaceGrip(0.55, 0.5, 4);
            case SurfaceType.Dirt:
                return new SurfaceGrip(0.65, 0.6, 3);
            case SurfaceType.Gravel:
                // Compacted gravel: grip between dirt and pavement, loose stones roll and slide [est].
                return new SurfaceGrip(0.7, 0.6, 2.5);
            case SurfaceType.Water:
                return new SurfaceGrip(0.08, 0.08, 20);
        }

        int code = (int)Math.Clamp(Math.Round(rwycc), 0, 6);
        double v = Math.Abs(speed);
        double vp = Math.Max(hydroplaningSpeed, 1);
        double factor = code switch
        {
            6 => 1.0,
            5 => 0.70 - 0.30 * Math.Min(v / vp, 1.2), // wet: viscous film, μ falls with speed
            4 => 0.45,
            3 => 0.35,
            2 => 0.28,
            1 => 0.15,
            _ => 0.07,
        };
        if (depthMm >= HydroplaningDepth && code <= 5)
            factor *= Math.Max(HydroplaningFloor, 1 - (v / vp) * (v / vp));
        // Locked-wheel (sliding) friction degrades in proportion; contaminants also add rolling drag (slush,
        // standing water) — modelled here only as extra rolling resistance [est].
        double rolling = code <= 2 ? 1 + Math.Min(depthMm, 13) * 0.3 : 1;
        return new SurfaceGrip(factor, factor, rolling);
    }
}
