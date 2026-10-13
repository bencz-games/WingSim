using WingSim.Physics.Contact;

namespace WingSim.FlightDynamics.GroundReactions;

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
/// The factors scale the dry tyre peak μ (<see cref="DryTyreFriction"/>) so that the wheel braking coefficient the
/// anti-skid reaches is the one the regulations assign to each code: FAA AC 25-32 (2015) table 2, fully modulating
/// anti-skid.
/// <list type="bullet">
/// <item>6 (dry): a speed-dependent fit, calibrated against the Boeing 737-8 certified landing distances (D6-38A004).</item>
/// <item>5 (wet, 3 mm or less): 14 CFR 25.109(c), μ_t/max(V, tyre pressure) × 0.8 anti-skid efficiency.</item>
/// <item>4: 0.203. 3: 0.163. 1 (ice, POOR): 0.083. 0 (NIL, no operations): 0.04 [est].</item>
/// <item>2 (more than 3 mm of water or slush): half the 25.109(c) value, at most 0.163, below 0.85·V_p, and
/// 0.053 above it. V_p = 9·√p kt is the dynamic hydroplaning speed (Horne &amp; Dreher, NASA TN D-2056).</item>
/// </list>
/// A contaminant deeper than 3 mm under a better code is treated as code 2, as AC 25-32 classifies it.
/// </para>
/// </summary>
public static class SurfaceFriction
{
    /// <summary>RWYCC for a dry runway (the default when nothing sets the condition).</summary>
    public const int Dry = 6;

    /// <summary>Contaminant depth from which dynamic hydroplaning is possible, mm (AC 25-32: "greater than ⅛ in").</summary>
    public const double HydroplaningDepth = 3.0;

    /// <summary>Dry tyre peak μ the contamination factors are referred to (the tyre data of the 737 package).</summary>
    public const double DryTyreFriction = 0.8;

    private const double MpsToKnots = 1.943844;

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
        if (depthMm >= HydroplaningDepth && code > 2)
            code = 2;
        double v = Math.Abs(speed);
        double vp = Math.Max(hydroplaningSpeed, 1);
        double factor = code switch
        {
            // Dry: the maximum braking friction of aircraft tyres falls with ground speed (less contact time to build
            // adhesion, tread heating; NASA TP-2917 737/727 tests, ESDU 71026 trends). −0.25 % per knot from the
            // static peak, floor 0.6 of it [est fit]; this gives the D6-38A004 certified landing distances within a
            // few per cent (tests/WingSim.Tests/FlightValidation/LandingDistanceTests.cs).
            6 => Math.Max(0.6, 1.0 - 0.0025 * v * MpsToKnots),
            5 => WetBraking(v, vp) / DryTyreFriction,
            4 => 0.203 / DryTyreFriction,
            3 => 0.163 / DryTyreFriction,
            2 => (v < 0.85 * vp ? Math.Min(0.5 * WetBraking(v, vp), 0.163) : 0.053) / DryTyreFriction,
            1 => 0.083 / DryTyreFriction,
            _ => 0.04 / DryTyreFriction,
        };
        // Locked-wheel (sliding) friction degrades in proportion; contaminants also add rolling drag (slush,
        // standing water), modelled here only as extra rolling resistance [est].
        double rolling = code <= 2 ? 1 + Math.Min(depthMm, 13) * 0.3 : 1;
        return new SurfaceGrip(factor, factor, rolling);
    }

    /// <summary>
    /// Wet-runway wheel braking coefficient of 14 CFR 25.109(c): the maximum tyre-to-ground μ as a cubic in ground speed
    /// for 50/100/200/300 psi (linear interpolation in tyre pressure), times the 0.8 efficiency of a fully modulating
    /// anti-skid. The tyre pressure is recovered from V_p = 9·√p.
    /// </summary>
    /// <param name="speed">Ground speed, m/s.</param>
    /// <param name="hydroplaningSpeed">Dynamic hydroplaning speed of the tyre, m/s.</param>
    public static double WetBraking(double speed, double hydroplaningSpeed)
    {
        double x = Math.Min(Math.Abs(speed) * MpsToKnots, 200) / 100;   // the rule's polynomials take V in kt / 100
        double root = hydroplaningSpeed * MpsToKnots / 9;
        double p = Math.Clamp(root * root, 50, 300);
        double mu = p <= 100 ? Lerp(Wet50(x), Wet100(x), (p - 50) / 50)
                  : p <= 200 ? Lerp(Wet100(x), Wet200(x), (p - 100) / 100)
                  : Lerp(Wet200(x), Wet300(x), (p - 200) / 100);
        return 0.8 * mu;
    }

    private static double Lerp(double a, double b, double f) => a + (b - a) * f;
    private static double Wet50(double x) => ((-0.0350 * x + 0.306) * x - 0.851) * x + 0.883;
    private static double Wet100(double x) => ((-0.0437 * x + 0.320) * x - 0.805) * x + 0.804;
    private static double Wet200(double x) => ((-0.0331 * x + 0.252) * x - 0.658) * x + 0.692;
    private static double Wet300(double x) => ((-0.0401 * x + 0.263) * x - 0.611) * x + 0.614;
}
