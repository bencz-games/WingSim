using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320's bare-airframe dynamic modes and handling qualities with the temporary direct law (stick → surface, so the
/// airframe's own modes are measured, as the 737's are; the A3 laws will shape them) against MIL-F-8785C, Class III
/// (large transport), Level 1: short period (§3.2.2.1), phugoid (§3.2.1.2), Dutch roll with and without the FAC yaw
/// damper (§3.3.1.1), roll mode (§3.3.1.2), spiral (§3.3.1.3), roll performance (§3.3.4). Condition: 250 KCAS,
/// 10 000 ft, 60 t, CG 28 % MAC, clean, trimmed.
/// </summary>
public sealed class A320HandlingQualityTests(ITestOutputHelper output)
{
    private static SimHarness Trimmed(double kcas = 250, double heightM = 3048, string conf = "0", bool gear = false)
    {
        var sim = A320Harness.Create();
        A320Harness.Load(sim, 60000, 28);
        A320Harness.SetConf(sim, conf);
        var trim = A320Harness.Trim(sim, heightM, TrimSpeed.Kcas(kcas), gearDown: gear);
        Assert.True(trim.Converged, trim.ToString());
        return sim;
    }

    /// <summary>Short period, controls fixed after a held pull is released: ζ 0.35–1.3, ωn 1.0–3.0 rad/s.</summary>
    [Fact]
    public void ShortPeriod()
    {
        using var sim = Trimmed();
        double stick = sim["controls.pitch"], alphaTrim = sim["airdata.alpha_deg"];
        sim.Run(3, () => sim["controls.pitch"] = stick + 0.05);
        var alpha = new List<double>();
        sim.Run(6, () => { sim["controls.pitch"] = stick; alpha.Add(sim["airdata.alpha_deg"] - alphaTrim); });
        double drift = alpha[^1];
        var x = alpha.Select(a => a - drift).ToList();
        x.Insert(0, x[0]);
        var (zeta, omega) = B737HandlingQualityTests.IdentifyStepRelease(x);
        output.WriteLine($"short period: ζ {zeta:0.00}, ωn {omega:0.00} rad/s");
        Assert.InRange(zeta, 0.35, 1.3);
        Assert.InRange(omega, 1.0, 3.0);
    }

    /// <summary>Phugoid after a +10 kt speed disturbance, stick fixed: period within 0.7–1.15 of Lanchester's √2·π·V/g, ζ 0.005–0.08.</summary>
    [Fact]
    public void Phugoid()
    {
        using var sim = Trimmed();
        double tas = sim["airdata.tas_mps"], stick = sim["controls.pitch"];
        var s = sim.Aircraft.State;
        sim.Aircraft.SetState(s with { VelocityEcef = s.VelocityEcef * (1 + 5.14 / tas) });
        var speed = new List<double>();
        sim.Run(240, () => { sim["controls.pitch"] = stick; sim.HoldWingsLevel(); speed.Add(sim["airdata.tas_mps"]); });
        var peaks = new List<(int Index, double Value)>();
        for (int i = 2400; i < speed.Count - 1; i++)
        {
            if (speed[i] > speed[i - 1] && speed[i] >= speed[i + 1] && (peaks.Count == 0 || i - peaks[^1].Index > 240 * 20))
                peaks.Add((i, speed[i]));
        }
        Assert.True(peaks.Count >= 2, "the phugoid oscillates");
        double period = (peaks[1].Index - peaks[0].Index) * SimHarness.Dt;
        double mean = speed.Skip(2400).Average();
        double d = Math.Log((peaks[0].Value - mean) / (peaks[1].Value - mean));
        double zeta = d / Math.Sqrt(4 * Math.PI * Math.PI + d * d);
        double lanchester = Math.PI * Math.Sqrt(2) * tas / 9.80665;
        output.WriteLine($"phugoid: period {period:0} s (Lanchester {lanchester:0} s), ζ {zeta:0.000}");
        Assert.InRange(period, 0.7 * lanchester, 1.15 * lanchester);
        Assert.InRange(zeta, 0.005, 0.08);
    }

    /// <summary>
    /// Dutch roll after a rudder doublet. FAC yaw damper off: ζ ≥ 0.08, ζωn ≥ 0.15, ωn ≥ 0.4 rad/s (Class III, Cat B,
    /// Level 1). Yaw damper on: ζ ≥ 0.19 (Cat A).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DutchRoll(bool yawDamper)
    {
        using var sim = Trimmed();
        sim["controls.yaw_damper"] = yawDamper ? 1 : 0;
        double stick = sim["controls.pitch"];
        sim.Run(1, () => { sim["controls.yaw"] = 0.4; sim["controls.pitch"] = stick; sim["controls.roll"] = 0; });
        sim.Run(1, () => { sim["controls.yaw"] = -0.4; });
        var r = new List<double>();
        sim.Run(30, () => { sim["controls.yaw"] = 0; r.Add(sim["motion.r_dps"]); });
        var (zeta, omega) = B737HandlingQualityTests.Identify(r, halfCycle: yawDamper);
        double period = 2 * Math.PI / (omega * Math.Sqrt(Math.Max(1 - zeta * zeta, 1e-6)));
        output.WriteLine($"Dutch roll, yaw damper {(yawDamper ? "on" : "off")}: ζ {zeta:0.000}, ωn {omega:0.00} rad/s, period {period:0.0} s, ζωn {zeta * omega:0.00}");
        if (yawDamper)
        {
            Assert.True(zeta >= 0.19, $"ζ {zeta:0.000}");
        }
        else
        {
            Assert.True(zeta >= 0.08 && zeta * omega >= 0.15, $"ζ {zeta:0.000}, ζωn {zeta * omega:0.00}");
            Assert.InRange(omega, 0.4, 2.5);
        }
    }

    /// <summary>Roll mode: half stick step, time to 63 % of the steady roll rate τ_R ≤ 1.4 s (Class III, Level 1).</summary>
    [Fact]
    public void RollModeTimeConstant()
    {
        using var sim = Trimmed();
        var p = new List<double>();
        sim.Run(3, () => { sim["controls.roll"] = 0.5; p.Add(sim["motion.p_dps"]); });
        double steady = p.Skip(p.Count - 120).Average();
        int i63 = p.FindIndex(v => v >= 0.63 * steady);
        double tau = i63 * SimHarness.Dt;
        output.WriteLine($"half-stick roll rate {steady:0.0}°/s, τ_R {tau:0.00} s");
        Assert.True(tau <= 1.4, $"τ_R {tau:0.00} s");
        Assert.InRange(steady, 6, 25);
    }

    /// <summary>
    /// Roll performance, full stick: 30° of bank within 2.0 s clean at 250 KCAS (Class III, Cat B) and within 2.5 s in
    /// CONF FULL at 140 KCAS (Cat C); maximum roll rate 15–35°/s clean (the direct law's full deflection; the normal law
    /// limits the demand to 15°/s, A3).
    /// </summary>
    [Theory]
    [InlineData(250, 3048, "0", 2.0)]
    [InlineData(140, 600, "FULL", 2.5)]
    public void RollPerformance(double kcas, double heightM, string conf, double limit)
    {
        using var sim = Trimmed(kcas, heightM, conf, conf != "0");
        double t30 = double.NaN, pMax = 0, t = 0;
        while (t < 5)
        {
            sim.Run(SimHarness.Dt, () => sim["controls.roll"] = 1);
            t += SimHarness.Dt;
            pMax = Math.Max(pMax, sim["motion.p_dps"]);
            if (double.IsNaN(t30) && sim["attitude.roll_deg"] >= 30)
                t30 = t;
        }
        output.WriteLine($"{kcas} KCAS CONF {conf}: 30° bank in {t30:0.00} s, max roll rate {pMax:0.0}°/s");
        Assert.True(t30 <= limit, $"30° bank took {t30:0.00} s");
        if (conf == "0")
            Assert.InRange(pMax, 15, 35);
    }

    /// <summary>Spiral: released at 10° of bank, controls fixed; the bank must not double within 20 s (Level 1).</summary>
    [Fact]
    public void SpiralStability()
    {
        using var sim = Trimmed();
        double stick = sim["controls.pitch"];
        sim.Run(8, () =>
        {
            sim["controls.roll"] = Math.Clamp(0.04 * (10 - sim["attitude.roll_deg"]) - 0.06 * sim["motion.p_dps"], -1, 1);
            sim["controls.pitch"] = stick;
        });
        double phi0 = sim["attitude.roll_deg"], t = 0, tDouble = double.PositiveInfinity;
        while (t < 60)
        {
            sim.Run(0.1, () => { sim["controls.roll"] = 0; sim["controls.yaw"] = 0; sim["controls.pitch"] = stick; });
            t += 0.1;
            if (double.IsInfinity(tDouble) && Math.Abs(sim["attitude.roll_deg"]) >= 2 * Math.Abs(phi0))
                tDouble = t;
        }
        output.WriteLine($"spiral from {phi0:0.0}°: {sim["attitude.roll_deg"]:0.0}° after 60 s, time to double {tDouble:0.0} s");
        Assert.True(tDouble >= 20, $"bank doubled in {tDouble:0.0} s");
    }
}
