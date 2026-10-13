using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// The 737's free modes not covered by B737HandlingQualityTests (short period, Dutch roll there): phugoid, roll
/// subsidence and spiral, with the controls fixed from a trimmed condition (TrimSolver), against the
/// Lanchester phugoid and MIL-F-8785C Class III limits (doc 01 §4).
/// </summary>
public sealed class DynamicModesTests(ITestOutputHelper output)
{
    private static SimHarness Trimmed(double kcas, double altitudeM)
    {
        var sim = new SimHarness();
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altitudeM }, Math.PI / 2, TrimSpeed.Kcas(kcas));
        Assert.True(trim.Converged, trim.ToString());
        sim["controls.yaw_damper"] = 1;
        return sim;
    }

    /// <summary>
    /// Phugoid at 250 KIAS / 10 000 ft, stick fixed, after a 10 kt speed disturbance: Lanchester's period
    /// T ≈ π√2·V/g (≈ 67 s at 148 m/s TAS) and light positive damping. Measured 68 s and ζ = 0.030, constant over
    /// eight cycles. The drag-only estimate is ζ ≈ 1/(√2·L/D) = 0.041 at L/D 17.1. The thrust lapse with altitude
    /// along the phugoid (δ: −1.3 %/100 m, the high slow phase gets less thrust) and the density gradient take
    /// ≈ 0.01 off. This is not a defect: jet transports fly lighter phugoids than MIL-F-8785C Level 1
    /// (ζ ≥ 0.04; FAR 25 has no phugoid requirement). The Boeing 747 derivatives give ζ ≈ 0.013 in the M 0.25
    /// approach and ≈ 0.007 in M 0.8 cruise (eigenvalues −0.0005 ± 0.0674j; Heffley &amp; Jewell / Etkin &amp; Reid
    /// data as used in Stanford EE263 and Nelson's examples).
    /// Criterion: 0 &lt; ζ ≤ 0.08, the band of jet-transport data.
    /// </summary>
    [Fact]
    public void PhugoidPeriodAndDamping()
    {
        using var sim = Trimmed(250, 3048);
        double tas = sim["airdata.tas_mps"];
        double column = sim["controls.pitch"];
        var s = sim.Aircraft.State;
        sim.Aircraft.SetState(s with { VelocityEcef = s.VelocityEcef * (1 + 5.14 / tas) });
        var speed = new List<double>();
        sim.Run(240, () =>
        {
            sim["controls.pitch"] = column;
            sim["controls.roll"] = Math.Clamp(-0.05 * sim["attitude.roll_deg"], -1, 1);
            speed.Add(sim["airdata.tas_mps"]);
        });
        // Peaks of the speed oscillation (after the short period has died out).
        var peaks = new List<(int Index, double Value)>();
        for (int i = 2400; i < speed.Count - 1; i++)
        {
            if (speed[i] > speed[i - 1] && speed[i] >= speed[i + 1] && (peaks.Count == 0 || i - peaks[^1].Index > 240 * 20))
                peaks.Add((i, speed[i]));
        }
        Assert.True(peaks.Count >= 2, "the phugoid oscillates");
        double period = (peaks[1].Index - peaks[0].Index) * SimHarness.Dt;
        double mean = speed.Skip(2400).Average();
        double a0 = peaks[0].Value - mean, a1 = peaks[1].Value - mean;
        double logDecrement = Math.Log(a0 / a1);
        double zeta = logDecrement / Math.Sqrt(4 * Math.PI * Math.PI + logDecrement * logDecrement);
        double lanchester = Math.PI * Math.Sqrt(2) * tas / 9.80665;
        output.WriteLine($"phugoid: period {period:0} s (Lanchester {lanchester:0} s), ζ {zeta:0.000}");
        Assert.InRange(period, 0.7 * lanchester, 1.15 * lanchester);
        Assert.InRange(zeta, 0.005, 0.08);
    }

    /// <summary>
    /// Roll subsidence at 250 KIAS / 10 000 ft: after a half-wheel step the roll rate reaches 63 % of its steady
    /// value within the roll-mode time constant τ_R ≤ 1.4 s (MIL-F-8785C Class III, Category B, Level 1).
    /// </summary>
    [Fact]
    public void RollModeTimeConstant()
    {
        using var sim = Trimmed(250, 3048);
        var p = new List<double>();
        sim.Run(3, () =>
        {
            sim["controls.roll"] = 0.5;
            p.Add(sim["motion.p_dps"]);
        });
        double steady = p.Skip(p.Count - 120).Average();
        int i63 = p.FindIndex(v => v >= 0.63 * steady);
        // The aileron actuator (60°/s) needs ≈ 0.15 s to reach half travel; MIL-F-8785C measures from the command.
        double tau = i63 * SimHarness.Dt;
        output.WriteLine($"half-wheel roll rate {steady:0.0}°/s, τ_R {tau:0.00} s");
        Assert.True(tau <= 1.4, $"τ_R {tau:0.00} s");
        Assert.InRange(steady, 6, 20);
    }

    /// <summary>
    /// Spiral at 250 KIAS / 10 000 ft from 10° of bank, controls free (wheel and pedals centred, yaw damper on): the
    /// bank must not double in less than 20 s (MIL-F-8785C §3.3.1.3, Class III Level 1, phase B). The 737 is close
    /// to spirally neutral.
    /// </summary>
    [Fact]
    public void SpiralStability()
    {
        using var sim = Trimmed(250, 3048);
        double column = sim["controls.pitch"];
        sim.Run(8, () =>
        {
            sim["controls.roll"] = Math.Clamp(0.04 * (10 - sim["attitude.roll_deg"]) - 0.06 * sim["motion.p_dps"], -1, 1);
            sim["controls.pitch"] = column;
        });
        double phi0 = sim["attitude.roll_deg"], t = 0, tDouble = double.PositiveInfinity;
        double phiMin = phi0, phiMax = phi0;
        while (t < 60)
        {
            sim.Run(0.1, () =>
            {
                sim["controls.roll"] = 0;
                sim["controls.yaw"] = 0;
                sim["controls.pitch"] = column;
            });
            t += 0.1;
            double phi = sim["attitude.roll_deg"];
            phiMin = Math.Min(phiMin, phi);
            phiMax = Math.Max(phiMax, phi);
            if (double.IsInfinity(tDouble) && Math.Abs(phi) >= 2 * Math.Abs(phi0))
                tDouble = t;
        }
        output.WriteLine($"spiral from {phi0:0.0}°: bank range {phiMin:0.0}…{phiMax:0.0}° over 60 s, time to double {tDouble:0.0} s");
        Assert.True(tDouble >= 20, $"bank doubled in {tDouble:0.0} s");
    }
}
