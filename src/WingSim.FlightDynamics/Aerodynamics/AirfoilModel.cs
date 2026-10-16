using System.Runtime.CompilerServices;
using WingSim.Core.Mathematics;

namespace WingSim.FlightDynamics.Aerodynamics;

/// <summary>Section characteristics of an airfoil family (normal-flow, i.e. after simple sweep theory).</summary>
public sealed class AirfoilDefinition
{
    /// <summary>2D lift curve slope, per radian.</summary>
    public double LiftSlope { get; set; } = 6.1;

    /// <summary>Zero-lift angle of attack, degrees.</summary>
    public double ZeroLiftAlpha { get; set; } = -2.0;

    public double ClMax { get; set; } = 1.4;
    public double ClMin { get; set; } = -1.0;

    /// <summary>
    /// CLmax scale factor versus free-stream Mach: [[M, factor], …]. Above M ≈ 0.2–0.3 the maximum lift
    /// falls and the limit becomes shock-induced separation (buffet) — DATCOM 4.1.3.4, doc 01 §3.1/§3.9.
    /// </summary>
    public List<double[]>? ClMaxMach { get; set; }

    /// <summary>Profile drag at minimum and its growth with lift: cd = cd0 + k·cl² (free-stream based).</summary>
    public double Cd0 { get; set; } = 0.0065;
    public double CdLift { get; set; } = 0.006;

    /// <summary>Pitching moment about the quarter chord.</summary>
    public double Cm0 { get; set; } = -0.05;

    /// <summary>Thickness ratio and Korn technology factor (0.87 conventional, 0.95 supercritical).</summary>
    public double Thickness { get; set; } = 0.12;
    public double KornFactor { get; set; } = 0.95;

    /// <summary>
    /// Aft shift of the section aerodynamic centre (fraction of chord) once the flow is fully transonic
    /// (drag-divergence Mach + 0.04). Produces Mach tuck; ≈0.10–0.15 for transport sections
    /// (ac from ~25 % to ~35–40 % chord between M_dd and M 0.9, doc 01 §3.9).
    /// </summary>
    public double MachTuck { get; set; }

    /// <summary>
    /// Fraction of the lift slope lost once the section is well past drag divergence (M_dd + 0.08).
    /// Together with <see cref="MachTuck"/> this is what makes a transport tuck at constant lift.
    /// </summary>
    public double TransonicLiftLoss { get; set; }

    /// <summary>Angle over which flow separation develops past the stall, degrees.</summary>
    public double StallWidth { get; set; } = 5.0;

    /// <summary>
    /// Fraction of CLmax at which the lift curve leaves the straight line (trailing-edge separation
    /// creeping forward). Transport wings soften from ~70–80 % of CLmax (doc 01 §2.3.6).
    /// </summary>
    public double StallKnee { get; set; } = 0.8;

    /// <summary>
    /// Goman–Khrabrov separation dynamics: relaxation time τ₁ and separation delay τ₂ in chord transit
    /// times (c/V). 2D values are τ₁ ≈ 4, Leishman–Beddoes T_f ≈ 3 semichords; 3D transport wings
    /// use τ₁ ≈ 5–15, τ₂ ≈ 1–5 (doc 01 §3.1 [GK], [LB]).
    /// </summary>
    public double SeparationLag { get; set; } = 8;
    public double SeparationDelay { get; set; } = 2;

    /// <summary>
    /// Extra angle (degrees) the flow must fall below the stall angle before it reattaches. Separated
    /// flow on transport wings reattaches 2–5° below the stall (doc 01 §2.3.6).
    /// </summary>
    public double ReattachmentHysteresis { get; set; } = 3;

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

    /// <summary>Multiplier on the flap lift increment (partial-span losses, gaps, calibration).</summary>
    public double FlapEffectiveness { get; set; }

    /// <summary>Share of the flap lift increment that raises the maximum lift (ΔCLmax/ΔCL; 0.6 for a plain wing).</summary>
    public double FlapClMaxRatio { get; set; }

    /// <summary>Chord growth from Fowler motion, c'/c − 1.</summary>
    public double FowlerExtension { get; set; }

    /// <summary>Leading edge device deployment 0..1 (slats, Krueger flaps).</summary>
    public double LeadingEdge { get; set; }

    /// <summary>Extra CLmax at full leading-edge deployment.</summary>
    public double LeadingEdgeClMax { get; set; }

    /// <summary>Spoiler deflection (lift dump + drag).</summary>
    public double Spoiler { get; set; }

    /// <summary>Multiplier on the spoiler lift loss.</summary>
    public double SpoilerEffectiveness { get; set; }

    /// <summary>Plain (unslotted) control surface: lower effectiveness at large deflections (DATCOM).</summary>
    public bool PlainFlap { get; set; }

    /// <summary>
    /// The trailing-edge device's own section profile-drag increment (free-stream based), used instead of the built-in
    /// estimate when <see cref="HasFlapProfileDrag"/> (a package table by flap position).
    /// </summary>
    public double FlapProfileDrag { get; set; }

    /// <summary>Whether <see cref="FlapProfileDrag"/> replaces the built-in trailing-edge drag estimate.</summary>
    public bool HasFlapProfileDrag { get; set; }

    /// <summary>Section profile-drag increment of the deployed leading-edge device (free-stream based); 0 without a table.</summary>
    public double LeadingEdgeProfileDrag { get; set; }
}

/// <summary>
/// Aerodynamic coefficients of one strip, referred to its own (normal-plane) dynamic pressure, area and
/// chord, plus the stall angles that drive the strip's separation state.
/// </summary>
public readonly record struct SectionCoefficients(double Cl, double Cd, double Cm, bool Stalled, double AlphaStall, double AlphaStallNegative);

/// <summary>
/// 360° section model for real-time strip theory. Attached flow: finite-span lift slope with
/// Prandtl–Glauert compressibility, thin-airfoil flap theory, Fowler chord growth, leading-edge devices
/// raising CLmax, spoilers as a lift decrement (α₀ shift) plus their own drag; drag = profile + induced
/// (with ground effect) + wave drag (Korn equation + Lock's fourth-power law). Separated flow: flat-plate
/// normal force with a moving centre of pressure. The blend between the two is the strip's separation
/// state, integrated by <see cref="AeroSurfaceComponent"/> (Goman–Khrabrov), so the stall has hysteresis.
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

    /// <summary>
    /// Lift slope of a swept wing, DATCOM 4.1.3.2 (Helmbold–Diederich form, incompressible):
    /// CLα = 2πA / (2 + √(A²/κ²·(1 + tan²Λc/2) + 4)), κ = a₀/2π.
    /// </summary>
    public static double SweptWingSlope(double sectionSlope, double aspectRatio, double tanSqHalfChordSweep)
    {
        if (aspectRatio <= 0)
            return sectionSlope;
        double kappa = sectionSlope / (2 * Math.PI);
        double a = aspectRatio;
        return 2 * Math.PI * a / (2 + Math.Sqrt(a * a / (kappa * kappa) * (1 + tanSqHalfChordSweep) + 4));
    }

    /// <summary>Finite-wing lift slope of an unswept wing (Helmbold form).</summary>
    public static double FiniteSpanSlope(double sectionSlope, double aspectRatio) => SweptWingSlope(sectionSlope, aspectRatio, 0);

    /// <summary>
    /// Viscous effectiveness K′ of a plain (sealed, unslotted) control surface versus deflection, for a
    /// ~30 % chord surface: DATCOM Fig. 6.1.1.1-40 / Roskam Part VI Fig. 8.13 — ~1.0 up to 10°, 0.8 at 15°,
    /// 0.68 at 20°, 0.58 at 25°, 0.5 at 30° (doc 01 P0-3).
    /// </summary>
    public static double PlainFlapViscousFactor(double absDeflectionRad)
    {
        double d = absDeflectionRad * MathUtil.RadToDeg;
        if (d <= 10) return 1.0;
        if (d <= 15) return MathUtil.Lerp(1.0, 0.80, (d - 10) / 5);
        if (d <= 20) return MathUtil.Lerp(0.80, 0.68, (d - 15) / 5);
        if (d <= 25) return MathUtil.Lerp(0.68, 0.58, (d - 20) / 5);
        if (d <= 30) return MathUtil.Lerp(0.58, 0.50, (d - 25) / 5);
        return Math.Max(0.35, 0.50 - 0.01 * (d - 30));
    }

    /// <summary>
    /// Section lift lost to a spoiler (Δcl at attached flow) versus deflection, for a ~12 % chord panel:
    /// dead zone below ~4° (unvented spoilers barely act, small reversal ignored), ~0.25 at 10°, ~0.55 at
    /// 30°, ~0.7 at 45–60° (NACA TR-1180 / DATCOM 6.1.1.1 order of magnitude, doc 01 P0-4).
    /// </summary>
    public static double SpoilerLiftLoss(double deflectionRad)
    {
        double d = deflectionRad * MathUtil.RadToDeg;
        if (d <= 4) return 0;
        if (d <= 10) return 0.25 * (d - 4) / 6;
        if (d <= 30) return MathUtil.Lerp(0.25, 0.55, (d - 10) / 20);
        if (d <= 45) return MathUtil.Lerp(0.55, 0.70, (d - 30) / 15);
        return 0.70;
    }

    /// <summary>Static separation (0 attached … 1 separated) at an effective angle of attack.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double StaticSeparation(double alphaEffective, double alphaStall, double alphaStallNegative, double width)
    {
        double pos = MathUtil.SmoothStep(alphaStall, alphaStall + 2 * width, alphaEffective);
        double neg = MathUtil.SmoothStep(-alphaStallNegative, -alphaStallNegative + 2 * width, -alphaEffective);
        return Math.Max(pos, neg);
    }

    /// <param name="foil">Section data.</param>
    /// <param name="alpha">Angle of attack in the plane normal to the span axis, rad.</param>
    /// <param name="mach">Free-stream Mach number.</param>
    /// <param name="finiteSlope">Incompressible finite-wing lift slope applied in the normal plane, per rad.</param>
    /// <param name="liftDistribution">Spanwise loading factor of this strip (Schrenk), mean 1.</param>
    /// <param name="sweepCos">Cosine of the strip's sweep angle.</param>
    /// <param name="inducedFactor">1/(π·e·AR) including ground effect.</param>
    /// <param name="clMaxFactor">CLmax reduction with Mach.</param>
    /// <param name="separation">Separation state of the strip, 0 attached … 1 fully separated.</param>
    /// <param name="dev">Device state of this strip.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static SectionCoefficients Evaluate(
        AirfoilDefinition foil, double alpha, double mach, double finiteSlope, double liftDistribution,
        double sweepCos, double inducedFactor, double clMaxFactor, double separation, in DeviceState dev)
    {
        // --- Compressibility (normal Mach for the lift slope) ---
        double mn = Math.Min(mach * sweepCos, MaxCompressibleMach);
        double beta = Math.Sqrt(1 - mn * mn);
        double slope = finiteSlope / beta * liftDistribution;
        double cos2 = Math.Max(sweepCos * sweepCos, 0.05);
        if (foil.TransonicLiftLoss > 0)
        {
            // Past drag divergence the shock-induced separation erodes the lift slope (doc 01 §3.9).
            double clEstimate = slope * (alpha - foil.ZeroLiftAlpha * MathUtil.DegToRad) * cos2;
            double mddEstimate = DragDivergenceMach(foil, sweepCos, clEstimate);
            slope *= 1 - foil.TransonicLiftLoss * MathUtil.SmoothStep(mddEstimate - 0.03, mddEstimate + 0.08, mach);
        }

        // --- Devices ---
        // Fowler flaps: the hinge fraction of the extended chord, c_f′/c′ = (c_f + Δc)/(c + Δc) (DATCOM 6.1.1.1).
        double tau = FlapEffectiveness((dev.FlapChordFraction + dev.FowlerExtension) / (1 + dev.FowlerExtension));
        double absFlap = Math.Abs(dev.Flap);
        // Viscous/gap losses: slotted (Fowler) flaps keep their effectiveness much longer than plain
        // control surfaces, whose suction-side flow separates beyond ~10° (DATCOM K′).
        double viscousEff = dev.PlainFlap
            ? PlainFlapViscousFactor(absFlap)
            : Math.Clamp(1 - 0.5 * (absFlap - 10 * MathUtil.DegToRad) / (40 * MathUtil.DegToRad), 0.5, 1.0);
        double flapAlpha = tau * viscousEff * dev.FlapEffectiveness * dev.Flap; // Δα₀ (thin-airfoil), rad
        double chordGrowth = 1 + dev.FowlerExtension;
        double alpha0 = foil.ZeroLiftAlpha * MathUtil.DegToRad - flapAlpha;
        double flapClIncompressible = finiteSlope * liftDistribution * flapAlpha;

        // Section CLmax data are free-stream values; simple sweep theory would cap the 3D lift at
        // clmax·cos²Λ, while swept wings reach ≈0.9·clmax·cosΛ (Raymer §12.4): the normal-plane limit is
        // therefore clmax/cosΛ.
        // Trailing-edge flaps raise CLmax by only part of their lift increment at constant α (the stall moves to a
        // lower α; DATCOM 6.1.4.3 slotted-flap ΔCLmax/ΔCL ratios ≈ 0.5–0.7, the device's ClMaxRatio; behind slats the
        // stall angle hardly moves, ≈ 0.9–1.0).
        double invCos = 1 / Math.Max(sweepCos, 0.3);
        double clMaxRatio = dev.FlapClMaxRatio;
        double clMax = (foil.ClMax * clMaxFactor + clMaxRatio * Math.Max(flapClIncompressible, 0) + dev.LeadingEdge * dev.LeadingEdgeClMax) * chordGrowth * invCos;
        double clMin = (foil.ClMin * clMaxFactor + clMaxRatio * Math.Min(flapClIncompressible, 0)) * chordGrowth * invCos;
        double slopeC = slope * chordGrowth;

        // --- Attached flow with a soft knee: linear to StallKnee·CLmax, then a parabola reaching CLmax
        //     with zero slope at the stall angle (keeps dcl/dα continuous). ---
        double knee = Math.Clamp(foil.StallKnee, 0.3, 1.0);
        double alphaKneePos = alpha0 + knee * clMax / slopeC;
        double alphaStallPos = alphaKneePos + 2 * (1 - knee) * clMax / slopeC;
        double alphaKneeNeg = alpha0 + knee * clMin / slopeC;
        double alphaStallNeg = alphaKneeNeg + 2 * (1 - knee) * clMin / slopeC;
        double width = foil.StallWidth * MathUtil.DegToRad;

        double clLinear = slopeC * (alpha - alpha0);
        double clAttached = clLinear;
        if (alpha > alphaKneePos)
        {
            if (alpha < alphaStallPos)
            {
                double u = 1 - (alpha - alphaKneePos) / (alphaStallPos - alphaKneePos);
                clAttached = clMax - (1 - knee) * clMax * u * u;
            }
            else
            {
                double d = (alpha - alphaStallPos) / width;
                clAttached = clMax * (1 - 0.3 * d * d / (1 + 0.5 * d * d)); // bounded: the state may lag far behind α
            }
        }
        else if (alpha < alphaKneeNeg)
        {
            if (alpha > alphaStallNeg)
            {
                double u = 1 - (alpha - alphaKneeNeg) / (alphaStallNeg - alphaKneeNeg);
                clAttached = clMin - (1 - knee) * clMin * u * u;
            }
            else
            {
                double d = (alpha - alphaStallNeg) / width;
                clAttached = clMin * (1 - 0.3 * d * d / (1 + 0.5 * d * d));
            }
        }

        // --- Separated flow (flat plate) ---
        double sinA = Math.Sin(alpha), cosA = Math.Cos(alpha);
        double cn = foil.Cd90 * sinA * chordGrowth;
        double clPlate = cn * cosA;
        double cdPlate = cn * sinA + foil.Cd0;
        double cpFraction = 0.25 + 0.175 * Math.Min(1.0, 2 * Math.Abs(alpha) / Math.PI); // moves aft towards 0.42
        double cmPlate = -cn * (cpFraction - 0.25);

        double sep = Math.Clamp(separation, 0, 1);

        // Spoilers act as an α₀ shift (Δcl almost independent of cl in the linear range) that fades as the
        // flow separates; they also remove aft upper-surface loading, so the section pitches up a little.
        // Ahead of a slotted flap the spoiler also kills the slot flow, so it removes a growing share of
        // the flap's own lift (≈60 % when fully raised): the reason ground spoilers dump ΔCL ≈ 0.8–1.0
        // with landing flaps (doc 01 §3.8; JSBSim's 737 scales the whole lift by 0.6).
        double spoilerLoss = SpoilerLiftLoss(Math.Clamp(dev.Spoiler, 0, Math.PI / 2));
        double flapLift = Math.Max(slopeC * flapAlpha, 0);
        double clSpoiled = (spoilerLoss * chordGrowth + spoilerLoss / 0.7 * 0.6 * flapLift) * dev.SpoilerEffectiveness;
        double cl = MathUtil.Lerp(clAttached - clSpoiled, clPlate, sep);

        // --- Drag. Profile, induced and wave drag are free-stream quantities (simple sweep theory applies
        //     to the lift only): convert them to this strip's normal-plane dynamic pressure with 1/cos²Λ. ---
        double clFree = cl * cos2;
        double clFoil = Math.Clamp(clLinear, clMin, clMax) * cos2;
        double cdProfile = (foil.Cd0 + foil.CdLift * clFoil * clFoil) / cos2;
        double cdInduced = inducedFactor * clFree * clFree / cos2;
        // Device profile drag: the package's table (free-stream based, like cd0) or the trailing-edge estimate of
        // Young/Torenbeek on the strip's deflection.
        double cdFlap = dev.HasFlapProfileDrag
            ? dev.FlapProfileDrag / cos2
            : 0.9 * Math.Pow(dev.FlapChordFraction, 1.38) * Math.Sin(dev.Flap) * Math.Sin(dev.Flap);
        cdFlap += dev.LeadingEdgeProfileDrag / cos2;
        double spoilerSin = Math.Sin(Math.Clamp(dev.Spoiler, 0, Math.PI / 2));
        // Spoiler drag: 2D panel drag (Δcd ≈ 0.05–0.1 at 30–45° for a ~12 % chord panel) plus the induced
        // drag of the notch the open panels cut into the span loading, which a strip model cannot see;
        // together the 737 flight detent adds ΔCD ≈ +0.02 at constant CL (doc 01 P0-4).
        double cdSpoiler = 0.55 * Math.Pow(spoilerSin, 1.5) * chordGrowth;
        double mdd = DragDivergenceMach(foil, sweepCos, clFree);
        double cdWave = WaveDragFromMdd(mdd, mach) / cos2;
        double cdAttached = cdProfile + cdFlap + cdSpoiler + cdWave + cdInduced;
        double cd = MathUtil.Lerp(cdAttached, Math.Max(cdPlate, cdAttached), sep);

        // --- Pitching moment (quarter chord) ---
        double theta = Math.Acos(2 * Math.Clamp(dev.FlapChordFraction, 0.01, 0.99) - 1);
        double cmFlap = -0.5 * Math.Sin(theta) * (1 - Math.Cos(theta)) * viscousEff * dev.FlapEffectiveness * dev.Flap;
        // Transonic aft shift of the aerodynamic centre from ~M_crit to M_dd: the nose-down "tuck".
        double tuck = foil.MachTuck * MathUtil.SmoothStep(mdd - 0.2, mdd + 0.02, mach);
        // Fowler motion: the extended section's lift acts at the quarter of the extended chord, (c' − c)/4 behind the
        // original quarter chord the moment is taken about, so Δcm = −cl·(c'/c − 1)/4 (cl on the original chord). The
        // former 0.06 had no derivation and left the flapped wing a quarter of its nose-down moment (research 14 FECHA 1.8).
        double cmAttached = foil.Cm0 + cmFlap - 0.25 * dev.FowlerExtension * clFoil / cos2 + 0.2 * clSpoiled - tuck * (clAttached - clSpoiled);
        double cm = MathUtil.Lerp(cmAttached, cmPlate, sep);

        return new SectionCoefficients(cl, cd, cm, sep > 0.5, alphaStallPos, alphaStallNeg);
    }

    /// <summary>Korn drag-divergence Mach of a swept section at a free-stream lift coefficient.</summary>
    public static double DragDivergenceMach(AirfoilDefinition foil, double sweepCos, double clFree)
    {
        double c = Math.Max(sweepCos, 0.3);
        return foil.KornFactor / c - foil.Thickness / (c * c) - Math.Abs(clFree) / (10 * c * c * c);
    }

    /// <summary>Wave drag: Korn drag-divergence Mach for a swept section, Lock's 4th-power drag rise.</summary>
    public static double WaveDrag(AirfoilDefinition foil, double mach, double sweepCos, double clFree) =>
        WaveDragFromMdd(DragDivergenceMach(foil, sweepCos, clFree), mach);

    private static double WaveDragFromMdd(double mdd, double mach)
    {
        double mcrit = mdd - 0.1077; // (0.1/80)^(1/3)
        if (mach <= mcrit)
            return 0;
        double d = mach - mcrit;
        return 20 * d * d * d * d;
    }
}
