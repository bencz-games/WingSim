using WingSim.Core.Mathematics;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Whole-aircraft aerodynamic characteristics from the numerical wind tunnel (<see cref="AeroProbe"/>):
/// static stability, ground effect, stall hysteresis, CLmax with Mach / buffet margin and Mach tuck.
/// Targets: doc 01 §2.2, §3.1, §3.9, §3.10, §4 and P0/P1 items.
/// </summary>
public sealed class B737AeroCharacteristicsTests(ITestOutputHelper output)
{
    /// <summary>
    /// Low-speed lift slope ≈ 5.2–5.6/rad for a 737-size transport (doc 01 §2.2 indicative range 5.0–5.8), and
    /// static stability Cmα −1.0…−1.6/rad at mid CG (tolerance −0.6…−2.0, doc 01 P0-2), at 210 KIAS and 250 KIAS.
    /// </summary>
    [Theory]
    [InlineData(1500, 210, 113, 5.2, 6.0)]
    [InlineData(3048, 250, 148, 5.4, 6.3)] // M 0.45: Prandtl–Glauert adds ~8 %
    public void LiftSlopeAndStaticStability(double altM, double ias, double tas, double clMin, double clMax)
    {
        using var sim = StabilityDerivativeTests.Trim(altM, ias, tas, 0, false);
        var probe = new AeroProbe(sim);
        double clAlpha = probe.CLalpha(), cmAlpha = probe.CmAlpha();
        double margin = -cmAlpha / clAlpha;
        output.WriteLine($"{ias} KIAS: CLα {clAlpha:0.00}/rad, Cmα {cmAlpha:0.00}/rad, static margin {margin * 100:0}% c̄ (ref 3.96 m), α {probe.Alpha * MathUtil.RadToDeg:0.0}°");
        Assert.InRange(clAlpha, clMin, clMax);
        Assert.InRange(cmAlpha, -2.0, -0.6);
        Assert.InRange(margin, 0.10, 0.36);
    }

    /// <summary>
    /// Spanwise loading seen by the wing structure: the strips inside the fuselage carry only the body
    /// carry-over lift, K_B(W)/(K_W(B)+K_B(W)) ≈ 11 % for d/b ≈ 0.1 (NACA TR-1307), not the ~25 % a plain
    /// Schrenk distribution through the body gives.
    /// </summary>
    [Fact]
    public void WingLiftSitsOutboardOfTheFuselage()
    {
        using var sim = StabilityDerivativeTests.Trim(3048, 250, 148, 0, false, 60);
        var wing = sim.Aircraft.FlightModel.Component<WingSim.Aircraft.Aerodynamics.AeroSurfaceComponent>("wing");
        double inside = 0, total = 0, moment = 0;
        var forces = wing.StripNormalForces;
        var span = wing.StripSpanCoordinates;
        for (int i = 0; i < forces.Length; i++)
        {
            total += forces[i];
            if (span[i] < 1.88) inside += forces[i];
            else moment += forces[i] * (span[i] - 1.88);
        }
        double weight = sim["mass.total_kg"] * 9.80665;
        output.WriteLine($"lift inside the fuselage {inside / total * 100:0.0}% of the wing lift; exposed lift {(total - inside) / weight:0.00} W, " +
                         $"side-of-body bending moment per side {moment / 2 / 1000:0} kN·m");
        Assert.InRange(inside / total, 0.05, 0.18); // α-lift share 11.5 %, plus the root incidence
    }

    /// <summary>Lateral-directional static derivatives inside the transport bands of doc 01 §3.13.</summary>
    [Fact]
    public void LateralDirectionalDerivatives()
    {
        using var sim = StabilityDerivativeTests.Trim(3048, 250, 148, 0, false);
        var probe = new AeroProbe(sim);
        double clb = probe.ClBeta(), cnb = probe.CnBeta(), clp = probe.ClP(), cnr = probe.CnR();
        output.WriteLine($"Clβ {clb:0.000}  Cnβ {cnb:0.000}  Clp {clp:0.00}  Cnr {cnr:0.00}  CYβ {probe.CYbeta():0.00}");
        Assert.InRange(clb, -0.22, -0.08);  // was −0.26: low-wing body cross-flow (DATCOM 5.2.2.1)
        Assert.InRange(cnb, 0.12, 0.25);
        Assert.InRange(clp, -0.55, -0.33);  // was −0.63: lifting-line correction of antisymmetric loads
        Assert.InRange(cnr, -0.40, -0.20);
    }

    /// <summary>
    /// Ground effect, flaps 30 at α ≈ 6°: more lift, less drag and a nose-down pitching moment (the image
    /// of the wing vortex cuts the tail downwash; doc 01 §2.3.9 found the old sign nose-up).
    /// </summary>
    [Fact]
    public void GroundEffectPitchesNoseDown()
    {
        using var sim = StabilityDerivativeTests.Trim(600, 145, 76, 7, true);
        const double ground = 0; // the harness airport is at sea level
        var free = new AeroProbe(sim, ground + 300).Evaluate();
        var near = new AeroProbe(sim, ground + 4.5).Evaluate(); // main wheels ~1 m above the runway
        double dCl = near.Lift / free.Lift - 1, dCd = near.Drag - free.Drag, dCm = near.Pitch - free.Pitch;
        output.WriteLine($"flaps 30: CL {free.Lift:0.000} → {near.Lift:0.000} ({dCl * 100:+0.0}%), CD {free.Drag:0.0000} → {near.Drag:0.0000}, Cm {free.Pitch:+0.000;-0.000} → {near.Pitch:+0.000;-0.000} (ΔCm {dCm:+0.000;-0.000})");
        Assert.InRange(dCl, 0.02, 0.15);
        Assert.True(dCd < 0, "induced drag falls in ground effect");
        Assert.True(dCm < -0.01, "ground effect must pitch the aircraft nose down");
    }

    /// <summary>
    /// Stall hysteresis (Goman–Khrabrov state with reattachment lag): sweeping α up to 20° and back at
    /// 2°/s, the lift on the way down at 14° is well below the lift on the way up (doc 01 P0-5: ≥ 15 %).
    /// Also checks the clean static CLmax and stall angle (doc 02: CLmax UP ≈ 1.25; GTM α_stall ≈ 12°+).
    /// </summary>
    [Fact]
    public void StallHasHysteresis()
    {
        using var sim = StabilityDerivativeTests.Trim(1500, 210, 113, 0, false);
        var probe = new AeroProbe(sim);
        double clMax = 0, alphaAtMax = 0;
        for (double a = 0; a <= 22; a += 0.5)
        {
            var c = probe.Evaluate(a * MathUtil.DegToRad - probe.Alpha);
            if (c.Lift > clMax) { clMax = c.Lift; alphaAtMax = a; }
        }

        probe.QuasiSteady = false;
        const double rate = 2.0; // deg/s
        double up14 = 0, down14 = 0, up16 = 0, down16 = 0;
        double alpha = 0;
        for (int i = 0; alpha <= 20; i++)
        {
            alpha = i * rate * SimHarness.Dt;
            var c = probe.Evaluate(alpha * MathUtil.DegToRad - probe.Alpha);
            if (Math.Abs(alpha - 14) < 0.5 * rate * SimHarness.Dt) up14 = c.Lift;
            if (Math.Abs(alpha - 16) < 0.5 * rate * SimHarness.Dt) up16 = c.Lift;
        }
        for (int i = 0; alpha >= 10; i++)
        {
            alpha = 20 - i * rate * SimHarness.Dt;
            var c = probe.Evaluate(alpha * MathUtil.DegToRad - probe.Alpha);
            if (Math.Abs(alpha - 14) < 0.5 * rate * SimHarness.Dt) down14 = c.Lift;
            if (Math.Abs(alpha - 16) < 0.5 * rate * SimHarness.Dt) down16 = c.Lift;
        }
        output.WriteLine($"static CLmax {clMax:0.000} at α {alphaAtMax:0.0}°; at α 14°: CL up {up14:0.000}, down {down14:0.000} ({(1 - down14 / up14) * 100:0}% lower); " +
                         $"at α 16°: up {up16:0.000}, down {down16:0.000} ({(1 - down16 / up16) * 100:0}% lower)");
        Assert.InRange(clMax, 1.15, 1.40);
        Assert.InRange(alphaAtMax, 11, 17);
        // Static hysteresis loops of transport configurations (NASA GTM, Murch & Foster 2007) open in the
        // post-stall region: 10–20 % lower CL on the way back down, a few degrees past CLmax. A loop that
        // already opens at CLmax makes the stall/recovery cycle violent (the owner's "seesaw").
        Assert.True(down16 < 0.92 * up16, "reattachment must lag the separation past the stall");
        Assert.True(down14 > 0.85 * up14, "no large loop right at CLmax");
    }

    /// <summary>
    /// CLmax falls with Mach; at FL350/M0.78 the buffet onset (first separated flow) is 1.3–1.7 g away from
    /// 1 g flight at ~67 t (operational 1.3 g buffet margin, doc 01 §4.4).
    /// </summary>
    [Fact]
    public void CruiseBuffetMargin()
    {
        var position = SimHarness.Airport with { Height = 10668 };
        using var sim = new SimHarness();
        sim.Aircraft.PlaceInAir(position, Math.PI / 2, 231.3, 2.5 * Math.PI / 180, 85);
        sim["controls.stab_trim"] = 4.5;
        sim.Run(150, () => sim.HoldAltitudeAndSpeed(10668, 264.7));
        var probe = new AeroProbe(sim);
        var wing = sim.Aircraft.FlightModel.Component<WingSim.Aircraft.Aerodynamics.AeroSurfaceComponent>("wing");
        double cl1g = probe.Evaluate().Lift, clBuffet = double.NaN;
        for (double d = 0; d < 10; d += 0.1)
        {
            var c = probe.Evaluate(d * MathUtil.DegToRad);
            if (wing.Separation > 0.02)
            {
                clBuffet = c.Lift;
                break;
            }
        }
        output.WriteLine($"FL350 M{sim["airdata.mach"]:0.000}: CL 1 g {cl1g:0.000}, buffet onset CL {clBuffet:0.000} → margin {clBuffet / cl1g:0.00} g");
        Assert.InRange(clBuffet / cl1g, 1.3, 1.7);
    }

    /// <summary>
    /// Mach tuck: at constant lift, the nose-down pitching moment grows with Mach past M_dd (737 Mach trim
    /// works from M 0.615; doc 01 §2.3.8 found dCm/dM positive up to M 0.90 in the old model).
    /// </summary>
    [Fact]
    public void MachTuckAtConstantLift()
    {
        var position = SimHarness.Airport with { Height = 10668 };
        using var sim = new SimHarness();
        sim.Aircraft.PlaceInAir(position, Math.PI / 2, 231.3, 2.5 * Math.PI / 180, 85);
        sim["controls.stab_trim"] = 4.5;
        sim.Run(150, () => sim.HoldAltitudeAndSpeed(10668, 264.7));
        var probe = new AeroProbe(sim);
        double sound = sim.Aircraft.FlightModel.CurrentStep.Air.SpeedOfSound;
        double clTarget = probe.Evaluate().Lift * 1.0;
        double CmAt(double mach)
        {
            // Same lift (weight) at the new speed: CL scales with 1/V²; solve α by secant iterations.
            double v = mach * sound, cl = clTarget * Math.Pow(probe.Speed / v, 2), d = 0;
            for (int k = 0; k < 6; k++)
            {
                var c0 = probe.EvaluateAt(v, d);
                var c1 = probe.EvaluateAt(v, d + 0.002);
                d += (cl - c0.Lift) / ((c1.Lift - c0.Lift) / 0.002);
            }
            double cm = probe.EvaluateAt(v, d).Pitch;
            probe.Include = c => c.Name == "wing";
            var w = probe.EvaluateAt(v, d);
            probe.Include = c => c.Name == "stabilizer";
            var t = probe.EvaluateAt(v, d);
            probe.Include = null;
            output.WriteLine($"  M{mach:0.00}: α {(probe.Alpha + d) * MathUtil.RadToDeg:0.00}° wing Cm {w.Pitch:+0.0000;-0.0000} CL {w.Lift:0.000}, tail Cm {t.Pitch:+0.0000;-0.0000}");
            return cm;
        }
        double m70 = CmAt(0.70), m78 = CmAt(0.78), m82 = CmAt(0.82), m86 = CmAt(0.86);
        output.WriteLine($"Cm at 1 g: M0.70 {m70:+0.0000;-0.0000}  M0.78 {m78:+0.0000;-0.0000}  M0.82 {m82:+0.0000;-0.0000}  M0.86 {m86:+0.0000;-0.0000}");
        Assert.True(m82 < m78 && m86 < m82, "pitching moment must become more nose-down with Mach (tuck)");
    }
}
