using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// The pitch response to a column pull and release, against JSBSim's 737 and the MIL-F-8785C short-period criteria.
/// <para>Protocol, both models: trimmed at 250 KIAS / 10 000 ft, 48.5 t (the JSBSim 737's 107 000 lb), the elevator
/// moved nose-up over 0.3 s for an angle-of-attack excursion of ≈ 3.3°, held 3 s, then let go (the column returns in
/// ≈ 0.5 s). JSBSim v1.3.3 (references/jsbsim, aircraft/737; run once headless, numbers below; the JSBSim elevator is
/// −0.25 of its ±0.3 rad travel, ramped with tc 0.3 s and back with tc 0.5 s):
/// <list type="bullet">
/// <item>at release: Δα 3.30°, Δθ 7.43°, Δn 0.498 g → n/α 8.55 g/rad;</item>
/// <item>after release: θ swings back 2.62° (0.79 of Δα: the aircraft returns to its trimmed AoA, the flight-path change
/// stays), α overshoots 18 % at 2.4 s → ζ_sp ≈ 0.48, ω_sp ≈ 1.49 rad/s, CAP = ω²/(n/α) ≈ 0.26.</item>
/// </list>
/// The JSBSim 737 is a 737-300 (105 m² wing); the 737-8's larger wing and tail are expected to give somewhat higher
/// n/α and ω_sp, so the cross-check bounds are the shape of the response (swing back / Δα, ζ) and a ±40 % band on ω and
/// n/α, while the MIL-F-8785C Level 1 limits are the hard criterion.</para>
/// </summary>
public sealed class PitchResponseTests(ITestOutputHelper output)
{
    private sealed record Response(double AlphaExcursion, double ThetaAtRelease, double SwingBack, double NPerAlpha, double Zeta, double Omega,
        double LiftSlope)
    {
        public double Cap => Omega * Omega / NPerAlpha;
    }

    private const double JsbSimMass = 107000 * 0.45359237;

    /// <summary>737-8 reference wing area, m² (docs/research/02).</summary>
    private const double WingArea = 127.0;

    private static SimHarness Trim(double massKg, double kcas, double altM, int flapLever, bool gearDown)
    {
        var sim = new SimHarness();
        sim["payload.cabin.kg"] = 0;
        sim["controls.flaps.lever"] = flapLever;
        sim.Aircraft.FlightModel.Mass.SyncFromBus();
        sim.Aircraft.FlightModel.Mass.SetGrossMass(massKg);
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altM }, Math.PI / 2, TrimSpeed.Kcas(kcas), gearDown: gearDown);
        Assert.True(trim.Converged, trim.ToString());
        return sim;
    }

    /// <summary>Pull (column offset <paramref name="pull"/>), hold 3 s, release; identification as for the JSBSim run.</summary>
    private static Response PullAndRelease(double massKg, double kcas, double altM, int flapLever, bool gearDown, double pull)
    {
        using var sim = Trim(massKg, kcas, altM, flapLever, gearDown);
        double col0 = sim["controls.pitch"];
        const double dt = 1.0 / 60;
        double alpha0 = sim["airdata.alpha_deg"], nz0 = sim["motion.load_factor"], theta0 = sim["attitude.pitch_deg"];
        sim.Run(1.0);
        double sumDa = 0, sumDn = 0;
        int n = 0;
        for (double t = 0; t < 3.0; t += dt)
        {
            sim["controls.pitch"] = col0 + pull * Math.Min(1, t / 0.3);
            sim.Run(dt);
            if (t >= 2.0)
            {
                sumDa += sim["airdata.alpha_deg"] - alpha0;
                sumDn += sim["motion.load_factor"] - nz0;
                n++;
            }
        }
        double alphaRelease = sim["airdata.alpha_deg"] - alpha0, thetaRelease = sim["attitude.pitch_deg"] - theta0;
        double weightOverQs = massKg * Core.Units.Units.StandardGravity / (sim["airdata.qbar_pa"] * WingArea);
        var alpha = new List<double>();
        double thetaMin = double.MaxValue;
        for (double t = 0; t < 7.0; t += dt)
        {
            sim["controls.pitch"] = col0;
            sim.Run(dt);
            alpha.Add(sim["airdata.alpha_deg"] - alpha0);
            if (t < 6.0)
                thetaMin = Math.Min(thetaMin, sim["attitude.pitch_deg"] - theta0);
        }
        // α after release: remove the slow (phugoid) drift with the value 5–7 s later, keep the first overshoot.
        double final = 0;
        for (int i = 300; i < alpha.Count; i++)
            final += alpha[i];
        final /= alpha.Count - 300;
        double x0 = alphaRelease - final;
        int iPeak = 0;
        for (int i = 0; i < 360; i++)
        {
            if ((alpha[i] - final) * Math.Sign(x0) < (alpha[iPeak] - final) * Math.Sign(x0))
                iPeak = i;
        }
        double overshoot = -(alpha[iPeak] - final) / x0;
        double zeta = overshoot > 0.005 ? -Math.Log(overshoot) / Math.Sqrt(Math.PI * Math.PI + Math.Log(overshoot) * Math.Log(overshoot)) : 1.0;
        double tPeak = (iPeak + 1) * dt;
        double omega = Math.PI / (tPeak * Math.Sqrt(Math.Max(1 - zeta * zeta, 0.05)));
        double nPerAlpha = sumDn / n / (sumDa / n * MathUtil.DegToRad);
        return new Response(alphaRelease, thetaRelease, thetaRelease - thetaMin, nPerAlpha, zeta, omega, nPerAlpha * weightOverQs);
    }

    private static Response Measure(double massKg, double kcas, double altM, int flapLever, bool gearDown, double targetDeltaAlpha)
    {
        // The column needed for the target AoA excursion: linear from a first small pull.
        var probe = PullAndRelease(massKg, kcas, altM, flapLever, gearDown, 0.05);
        return PullAndRelease(massKg, kcas, altM, flapLever, gearDown, 0.05 * targetDeltaAlpha / probe.AlphaExcursion);
    }

    /// <summary>
    /// The cross-check. The JSBSim 737's lift-curve slope is its 4.35/rad table (docs/research/01 §2: low; the 737
    /// family is 5.0–5.8/rad at low Mach), so n/α is compared through the trimmed lift slope n/α·W/(q̄S) against that
    /// band, and the pitch response through what does not depend on it: ζ_sp and CAP (pitch acceleration per g).
    /// </summary>
    [Fact]
    public void ColumnReleaseMatchesTheJsbSim737()
    {
        var r = Measure(JsbSimMass, 250, 3048, 0, false, 3.3);
        output.WriteLine($"WingSim 737-8 at 48.5 t: Δα {r.AlphaExcursion:0.00}°, Δθ {r.ThetaAtRelease:0.00}°, swing back {r.SwingBack:0.00}° " +
                         $"({r.SwingBack / r.AlphaExcursion:0.00} of Δα; JSBSim 0.79), ζ {r.Zeta:0.00} (0.48), ω {r.Omega:0.00} rad/s (1.49), " +
                         $"n/α {r.NPerAlpha:0.0} g/rad (8.55), lift slope {r.LiftSlope:0.00}/rad (JSBSim 3.75 trimmed), CAP {r.Cap:0.00} (0.26)");
        Assert.InRange(r.Zeta, 0.35, 0.65);
        Assert.InRange(r.Cap, 0.26 * 0.65, 0.26 * 1.35);
        Assert.InRange(r.LiftSlope, 4.6, 5.8);
        // Releasing the column returns the aircraft to its trimmed AoA: the nose comes back by about the AoA it gained
        // (less the flight-path change made meanwhile), never more: no whip.
        Assert.InRange(r.SwingBack / r.AlphaExcursion, 0.6, 1.05);
    }

    /// <summary>
    /// Control anticipation parameter CAP = ω_sp² / (n/α) and short-period damping, MIL-F-8785C §3.2.2.1, Level 1,
    /// Class III: Category B (cruise) CAP 0.085–3.6, ζ 0.30–2.0; Category C (approach) CAP 0.16–3.6, ζ 0.35–1.30,
    /// ω_sp ≥ 0.7 rad/s; Category A (manoeuvring) CAP 0.28–3.6.
    /// </summary>
    [Theory]
    [InlineData("B", 65000, 280, 6000, 0, false)]
    [InlineData("A", 65000, 250, 3048, 0, false)]
    [InlineData("C", 60000, 145, 600, 7, true)]
    public void ShortPeriodIsLevelOne(string category, double massKg, double kcas, double altM, int flapLever, bool gearDown)
    {
        var r = Measure(massKg, kcas, altM, flapLever, gearDown, 2.0);
        output.WriteLine($"Cat {category}, {massKg / 1000:0} t, {kcas} KCAS, {altM:0} m, flap lever {flapLever}: ω_sp {r.Omega:0.00} rad/s, ζ {r.Zeta:0.00}, " +
                         $"n/α {r.NPerAlpha:0.0} g/rad, CAP {r.Cap:0.00}");
        (double capMin, double zMin, double zMax) = category switch
        {
            "A" => (0.28, 0.35, 1.30),
            "B" => (0.085, 0.30, 2.0),
            _ => (0.16, 0.35, 1.30),
        };
        Assert.InRange(r.Cap, capMin, 3.6);
        Assert.InRange(r.Zeta, zMin, zMax);
        if (category == "C")
            Assert.True(r.Omega >= 0.7);
    }
}
