using System.Runtime.CompilerServices;
using WingSim.Core.Mathematics;

namespace WingSim.Aircraft.Aerodynamics;

/// <summary>Section characteristics of an airfoil family (normal-flow, i.e. after simple sweep theory).</summary>
public sealed class AirfoilDefinition
{
    /// <summary>2D lift curve slope, per radian.</summary>
    public double LiftSlope { get; set; } = 6.1;

    /// <summary>Zero-lift angle of attack, degrees.</summary>
    public double ZeroLiftAlpha { get; set; } = -2.0;

    public double ClMax { get; set; } = 1.4;
    public double ClMin { get; set; } = -1.0;

    /// <summary>Profile drag at minimum and its growth with lift: cd = cd0 + k·cl².</summary>
    public double Cd0 { get; set; } = 0.0065;
    public double CdLift { get; set; } = 0.006;

    /// <summary>Pitching moment about the quarter chord.</summary>
    public double Cm0 { get; set; } = -0.05;

    /// <summary>Thickness ratio and Korn technology factor (0.87 conventional, 0.95 supercritical).</summary>
    public double Thickness { get; set; } = 0.12;
    public double KornFactor { get; set; } = 0.95;

    /// <summary>Angle over which flow separation develops past the stall, degrees.</summary>
    public double StallWidth { get; set; } = 5.0;

    /// <summary>Flat-plate normal force coefficient at 90° (post-stall).</summary>
    public double Cd90 { get; set; } = 1.9;
}

/// <summary>Per-strip state of high-lift and control devices (all angles radians).</summary>
public struct DeviceState
{
    /// <summary>Trailing edge flap / control deflection, positive = trailing edge towards the lower surface.</summary>
    public double Flap { get; set; }

    /// <summary>Hinge position as a fraction of the (unextended) chord.</summary>
    public double FlapChordFraction { get; set; }

    /// <summary>Chord growth from Fowler motion, c'/c − 1.</summary>
    public double FowlerExtension { get; set; }

    /// <summary>Leading edge device deployment 0..1 (slats, Krueger flaps).</summary>
    public double LeadingEdge { get; set; }

    /// <summary>Extra CLmax at full leading-edge deployment.</summary>
    public double LeadingEdgeClMax { get; set; }

    /// <summary>Spoiler deflection (lift dump + drag).</summary>
    public double Spoiler { get; set; }

    /// <summary>Plain (unslotted) control surface: lower effectiveness at large deflections (DATCOM).</summary>
    public bool PlainFlap { get; set; }
}

/// <summary>Aerodynamic coefficients of one strip, referred to its own area and chord.</summary>
public readonly record struct SectionCoefficients(double Cl, double Cd, double Cm, bool Stalled);

/// <summary>
/// 360° section model for real-time strip theory. Attached flow: finite-span lift slope with
/// Prandtl–Glauert compressibility, thin-airfoil flap theory, Fowler chord growth, leading-edge devices
/// raising CLmax, spoiler lift dump; drag = profile + induced (with ground effect) + wave drag
/// (Korn equation + Lock's fourth-power law). Separated flow: flat-plate normal force with a moving
/// centre of pressure; the two regimes blend smoothly across the stall.
/// </summary>
public static class AirfoilModel
{
    private const double MaxCompressibleMach = 0.88;

    /// <summary>Thin airfoil flap effectiveness τ for a hinge at <paramref name="chordFraction"/>.</summary>
    public static double FlapEffectiveness(double chordFraction)
    {
        double cf = Math.Clamp(chordFraction, 0.01, 0.99);
        double theta = Math.Acos(2 * cf - 1);
        return 1 - (theta - Math.Sin(theta)) / Math.PI;
    }

    /// <summary>Finite-wing lift slope from the section slope (Helmbold/DATCOM form, sweep handled by the strips).</summary>
    public static double FiniteSpanSlope(double sectionSlope, double aspectRatio)
    {
        if (aspectRatio <= 0)
            return sectionSlope;
        double a = aspectRatio;
        return sectionSlope * a / (a + 2 * (a + 4) / (a + 2));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static SectionCoefficients Evaluate(
        AirfoilDefinition foil, double alpha, double mach, double finiteSlope, double liftDistribution,
        double sweepCos, double inducedFactor, in DeviceState dev)
    {
        // --- Compressibility (normal Mach for the lift slope) ---
        double mn = Math.Min(mach * sweepCos, MaxCompressibleMach);
        double beta = Math.Sqrt(1 - mn * mn);
        double slope = finiteSlope / beta * liftDistribution;

        // --- Devices ---
        double tau = FlapEffectiveness(dev.FlapChordFraction);
        double absFlap = Math.Abs(dev.Flap);
        // Viscous/gap losses: slotted (Fowler) flaps keep their effectiveness much longer than plain
        // control surfaces, whose flow separates on the suction side beyond ~10°.
        double viscousEff = dev.PlainFlap
            ? Math.Clamp(1 - 0.5 * (absFlap - 5 * MathUtil.DegToRad) / (20 * MathUtil.DegToRad), 0.45, 0.95)
            : Math.Clamp(1 - 0.5 * (absFlap - 10 * MathUtil.DegToRad) / (40 * MathUtil.DegToRad), 0.5, 1.0);
        double chordGrowth = 1 + dev.FowlerExtension;
        double flapCl = finiteSlope * liftDistribution * tau * viscousEff * dev.Flap;
        double alpha0 = foil.ZeroLiftAlpha * MathUtil.DegToRad - (slope > 1e-9 ? flapCl / slope : 0);

        double clMax = (foil.ClMax + 0.75 * Math.Max(flapCl, 0) + dev.LeadingEdge * dev.LeadingEdgeClMax) * chordGrowth;
        double clMin = (foil.ClMin + 0.75 * Math.Min(flapCl, 0)) * chordGrowth;
        // Spoilers spoil the flow over the aft upper surface: about a third of the strip's lift at
        // flight-spoiler deflections, most of it when fully raised on the ground.
        double spoilerLift = 1 - 0.55 * Math.Pow(Math.Sin(Math.Clamp(dev.Spoiler, 0, Math.PI / 2)), 1.3);

        // --- Attached flow ---
        double clLinear = slope * chordGrowth * (alpha - alpha0);
        double alphaStallPos = alpha0 + clMax / (slope * chordGrowth);
        double alphaStallNeg = alpha0 + clMin / (slope * chordGrowth);
        double width = foil.StallWidth * MathUtil.DegToRad;

        double clAttached = clLinear;
        if (alpha > alphaStallPos)
        {
            double d = (alpha - alphaStallPos) / width;
            clAttached = clMax - 0.3 * clMax * d * d; // rounded peak
        }
        else if (alpha < alphaStallNeg)
        {
            double d = (alpha - alphaStallNeg) / width;
            clAttached = clMin - 0.3 * clMin * d * d;
        }

        // --- Separated flow (flat plate) ---
        double sinA = Math.Sin(alpha), cosA = Math.Cos(alpha);
        double cn = foil.Cd90 * sinA * chordGrowth;
        double clPlate = cn * cosA;
        double cdPlate = cn * sinA + foil.Cd0;
        double cpFraction = 0.25 + 0.175 * Math.Min(1.0, 2 * Math.Abs(alpha) / Math.PI); // moves aft towards 0.42
        double cmPlate = -cn * (cpFraction - 0.25);

        // Separation weight: 0 attached .. 1 fully separated.
        double sep = alpha >= alpha0
            ? MathUtil.SmoothStep(alphaStallPos, alphaStallPos + 2 * width, alpha)
            : MathUtil.SmoothStep(-alphaStallNeg, -alphaStallNeg + 2 * width, -alpha);

        double cl = MathUtil.Lerp(clAttached, clPlate, sep) * spoilerLift;

        // --- Drag ---
        double clFoil = clLinear;
        double cdProfile = foil.Cd0 + foil.CdLift * clFoil * clFoil;
        double cdInduced = inducedFactor * cl * cl;
        double cdFlap = 0.9 * Math.Pow(dev.FlapChordFraction, 1.38) * Math.Sin(dev.Flap) * Math.Sin(dev.Flap);
        double cdSpoiler = 0.25 * Math.Pow(Math.Sin(Math.Clamp(dev.Spoiler, 0, Math.PI / 2)), 1.5);
        double cdWave = WaveDrag(foil, mach, sweepCos, cl);
        double cdAttached = cdProfile + cdFlap + cdSpoiler + cdWave + cdInduced;
        double cd = MathUtil.Lerp(cdAttached, Math.Max(cdPlate, cdAttached), sep);

        // --- Pitching moment (quarter chord) ---
        double theta = Math.Acos(2 * Math.Clamp(dev.FlapChordFraction, 0.01, 0.99) - 1);
        double cmFlap = -0.5 * Math.Sin(theta) * (1 - Math.Cos(theta)) * viscousEff * dev.Flap;
        double cmAttached = foil.Cm0 + cmFlap - 0.06 * dev.FowlerExtension * clFoil;
        double cm = MathUtil.Lerp(cmAttached, cmPlate, sep);

        return new SectionCoefficients(cl, cd, cm, sep > 0.5);
    }

    /// <summary>Wave drag: Korn drag-divergence Mach for a swept section, Lock's 4th-power drag rise.</summary>
    public static double WaveDrag(AirfoilDefinition foil, double mach, double sweepCos, double cl)
    {
        double c = Math.Max(sweepCos, 0.3);
        double mdd = foil.KornFactor / c - foil.Thickness / (c * c) - Math.Abs(cl) / (10 * c * c * c);
        double mcrit = mdd - 0.1077; // (0.1/80)^(1/3)
        if (mach <= mcrit)
            return 0;
        double d = mach - mcrit;
        return 20 * d * d * d * d;
    }
}
