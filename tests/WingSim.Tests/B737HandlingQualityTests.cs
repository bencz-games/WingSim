using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Handling-quality and attitude tests flown with the harness, with limits from MIL-F-8785C (Class III)
/// and the 737 FCTM/QRH attitudes collected in doc 01 §4 and doc 02 §3.8.
/// </summary>
public sealed class B737HandlingQualityTests(ITestOutputHelper output)
{
    private const double CabinFor60T = 60000 - (45070 + 7200 + 2500); // empty + wing fuel + cargo

    private static SimHarness Trimmed(double altM, double ias, double tas, int flaps, bool gear, double cabin = 12000, double seconds = 90)
    {
        var sim = new SimHarness();
        sim["payload.cabin.kg"] = cabin;
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altM }, Math.PI / 2, tas, 3 * Math.PI / 180, 70);
        sim["controls.stab_trim"] = 5;
        sim["controls.flaps.lever"] = flaps;
        sim["controls.gear.lever"] = gear ? 1 : 0;
        sim.Run(seconds, () => sim.HoldAltitudeAndSpeed(altM, ias));
        return sim;
    }

    /// <summary>
    /// 3° approach at Vref+5, 60 t (FCTM): pitch 2.4° with flaps 30, 1.4° with flaps 40 (doc 02 §3.8, ±1°).
    /// Vref30 = 136 kt and Vref40 = 131 kt at 60 t (doc 02 §3.7 table).
    /// </summary>
    [Theory]
    [InlineData(7, 141, 2.4)]
    [InlineData(8, 136, 1.4)]
    public void ApproachAttitudeMatchesFctm(int flaps, double ias, double fctmPitch)
    {
        const double start = 1000;
        using var sim = Trimmed(start, ias, ias * 0.5144 * 1.05, flaps, true, CabinFor60T, 100);
        double tas = sim["airdata.tas_mps"];
        double sink = tas * Math.Sin(3 * Math.PI / 180);
        double target = sim["airdata.altitude_msl_m"], pitch = 0, vs = 0;
        int n = 0;
        sim.Run(60, () =>
        {
            target -= sink * SimHarness.Dt;
            sim.HoldAltitudeAndSpeed(target, ias);
        });
        sim.Run(20, () =>
        {
            target -= sink * SimHarness.Dt;
            sim.HoldAltitudeAndSpeed(target, ias);
            pitch += sim["attitude.pitch_deg"];
            vs += sim["airdata.vs_fpm"];
            n++;
        });
        pitch /= n;
        vs /= n;
        output.WriteLine($"flaps lever {flaps}, {sim["airdata.ias_kt"]:0} KIAS, mass {sim["mass.total_kg"]:0}: pitch {pitch:0.0}° (FCTM {fctmPitch}°), α {sim["airdata.alpha_deg"]:0.0}°, " +
                         $"VS {vs:0} fpm, N1 {sim["engines.1.n1_pct"]:0}%");
        Assert.InRange(vs, -900, -600);
        Assert.InRange(pitch, fctmPitch - 1.0, fctmPitch + 1.0);
    }

    /// <summary>
    /// Full wheel at 250 KIAS: 30° of bank within 2.0 s (MIL-F-8785C Class III, Cat B, Level 1) and a
    /// maximum roll rate in the 15–30°/s band estimated for the 737 (doc 01 §4.3); flaps 30 at 140 KIAS:
    /// 30° within 2.5 s (Cat C).
    /// </summary>
    [Theory]
    [InlineData(3048, 250, 148, 0, 2.0)]
    [InlineData(600, 140, 74, 7, 2.5)]
    public void RollPerformance(double altM, double ias, double tas, int flaps, double limit)
    {
        using var sim = Trimmed(altM, ias, tas, flaps, flaps > 0);
        double t30 = double.NaN, pMax = 0, t = 0;
        while (t < 6)
        {
            sim.Run(SimHarness.Dt, () => { sim["controls.roll"] = 1; });
            t += SimHarness.Dt;
            pMax = Math.Max(pMax, sim["motion.p_dps"]);
            if (double.IsNaN(t30) && sim["attitude.roll_deg"] >= 30)
                t30 = t;
        }
        output.WriteLine($"{ias} KIAS flaps {flaps}: 30° bank in {t30:0.00} s, max roll rate {pMax:0.0}°/s");
        Assert.True(t30 <= limit, $"30° bank took {t30:0.00} s");
        if (flaps == 0)
            Assert.InRange(pMax, 15, 30);
    }

    /// <summary>
    /// Short period at 250 KIAS / 10 000 ft with controls fixed after a column pulse: damping 0.35–1.3
    /// (MIL-F-8785C Cat A/C Level 1) and ωn ≈ 1.2–2.0 rad/s (doc 01 §4.2; the old model had 2.6).
    /// </summary>
    [Fact]
    public void ShortPeriod()
    {
        using var sim = Trimmed(3048, 250, 148, 0, false);
        double col = sim["controls.pitch"], alphaTrim = sim["airdata.alpha_deg"];
        // Hold a small pull until α settles, then release: the α transient back to trim is the short period.
        sim.Run(3, () => sim["controls.pitch"] = col + 0.1);
        var alpha = new List<double>();
        sim.Run(6, () => { sim["controls.pitch"] = col; alpha.Add(sim["airdata.alpha_deg"] - alphaTrim); });
        // Remove the slow phugoid drift with the final value, keep the first overshoot.
        double drift = alpha[^1];
        var x = alpha.Select(a => a - drift).ToList();
        x.Insert(0, x[0]);
        var (zeta, omega) = IdentifyStepRelease(x);
        output.WriteLine($"short period: ζ {zeta:0.00}, ωn {omega:0.00} rad/s");
        Assert.InRange(zeta, 0.35, 1.3);
        Assert.InRange(omega, 1.0, 2.5);
    }

    /// <summary>
    /// Dutch roll at 250 KIAS / 10 000 ft after a rudder doublet. Yaw damper off: ζ ≥ 0.08, ζωn ≥ 0.15,
    /// ωn ≥ 0.4 (MIL-F-8785C Cat B Level 1); 737 period estimate ~4–8 s. Yaw damper on: ζ ≥ 0.19 (Cat A).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DutchRoll(bool yawDamper)
    {
        using var sim = Trimmed(3048, 250, 148, 0, false);
        sim["controls.yaw_damper"] = yawDamper ? 1 : 0;
        double col = sim["controls.pitch"];
        sim.Run(1, () => { sim["controls.yaw"] = 0.5; sim["controls.pitch"] = col; sim["controls.roll"] = 0; });
        sim.Run(1, () => { sim["controls.yaw"] = -0.5; });
        var r = new List<double>();
        sim.Run(30, () => { sim["controls.yaw"] = 0; r.Add(sim["motion.r_dps"]); });
        var (zeta, omega) = Identify(r, halfCycle: false);
        double period = 2 * Math.PI / (omega * Math.Sqrt(Math.Max(1 - zeta * zeta, 1e-6)));
        output.WriteLine($"Dutch roll, yaw damper {(yawDamper ? "on" : "off")}: ζ {zeta:0.000}, ωn {omega:0.00} rad/s, period {period:0.0} s, ζωn {zeta * omega:0.00}");
        if (yawDamper)
        {
            Assert.True(zeta >= 0.19, $"ζ {zeta:0.000}");
        }
        else
        {
            Assert.True(zeta >= 0.08 && zeta * omega >= 0.15, $"ζ {zeta:0.000}, ζωn {zeta * omega:0.00}");
            Assert.InRange(omega, 0.4, 2.0);
            Assert.InRange(period, 3.5, 9.0);
        }
    }

    /// <summary>
    /// Second-order identification from the release of a held input: x starts at x₀ with zero slope and
    /// overshoots to −Mp·x₀ at t_p = π/ω_d, Mp = exp(−πζ/√(1−ζ²)).
    /// </summary>
    internal static (double Zeta, double Omega) IdentifyStepRelease(List<double> x)
    {
        double x0 = x[0];
        int iMin = 0;
        for (int i = 1; i < x.Count; i++)
            if (x[i] * Math.Sign(x0) < x[iMin] * Math.Sign(x0)) iMin = i;
        double mp = -x[iMin] / x0;
        if (mp < 0.005)
            return (1.0, double.NaN); // no overshoot: (over)critically damped
        double l = Math.Log(mp);
        double zeta = -l / Math.Sqrt(Math.PI * Math.PI + l * l);
        double omegaD = Math.PI / (iMin * SimHarness.Dt);
        return (zeta, omegaD / Math.Sqrt(1 - zeta * zeta));
    }

    /// <summary>
    /// Damping and natural frequency from successive extrema of a free response (logarithmic decrement).
    /// With <paramref name="halfCycle"/> the first two opposite extrema are used (heavily damped modes).
    /// </summary>
    internal static (double Zeta, double Omega) Identify(List<double> x, bool halfCycle)
    {
        var peaks = new List<(int Index, double Value)>();
        for (int i = 2; i < x.Count - 2; i++)
        {
            bool max = x[i] > x[i - 1] && x[i] >= x[i + 1] && x[i] > x[i - 2] && x[i] >= x[i + 2];
            bool min = x[i] < x[i - 1] && x[i] <= x[i + 1] && x[i] < x[i - 2] && x[i] <= x[i + 2];
            if ((max || min) && (peaks.Count == 0 || Math.Sign(peaks[^1].Value) != Math.Sign(x[i])))
                peaks.Add((i, x[i]));
        }
        if (peaks.Count < (halfCycle ? 2 : 3))
            return (1.0, double.NaN);
        double delta, td;
        if (halfCycle)
        {
            delta = 2 * Math.Log(Math.Abs(peaks[0].Value / peaks[1].Value));
            td = 2 * (peaks[1].Index - peaks[0].Index) * SimHarness.Dt;
        }
        else
        {
            delta = Math.Log(Math.Abs(peaks[0].Value / peaks[2].Value));
            td = (peaks[2].Index - peaks[0].Index) * SimHarness.Dt;
        }
        double zeta = delta / Math.Sqrt(4 * Math.PI * Math.PI + delta * delta);
        double omega = 2 * Math.PI / td / Math.Sqrt(1 - zeta * zeta);
        return (zeta, omega);
    }
}
