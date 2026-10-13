using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Owner report: "banked and pulling back, it does not make a tighter turn". Turn physics: in a level
/// coordinated turn n = 1/cos φ and the turn rate is ω = g·tan φ / V = g·√(n² − 1) / V; pulling harder raises n
/// and ω until the wing reaches C_Lmax (buffet / stick shaker), n_max ≈ C_Lmax(M)·q̄S/W. The 737 has no
/// envelope protection: a two-hand pull reaches the buffet at any speed. The cause of the report was the
/// keyboard: its column force stopped at half (≈37 lbf), +0.9 g at 250 kt.
/// </summary>
public sealed class ManeuverTests(ITestOutputHelper output)
{
    private const double G = 9.80665;

    private static SimHarness Trimmed(double kcas, double altitudeM, bool feel)
    {
        var sim = new SimHarness();
        sim["controls.column_feel"] = feel ? 1 : 0;
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altitudeM }, Math.PI / 2, TrimSpeed.Kcas(kcas));
        Assert.True(trim.Converged, trim.ToString());
        return sim;
    }

    /// <summary>
    /// Level turn held by a load-factor autopilot (column), wings by the wheel, speed by the throttles, pedals free
    /// (yaw damper on): n and the turn rate within 3 % / 4 % of theory, sideslip under 1°. 60° (2 g) is flown at
    /// 280 KIAS / 1 500 m: at 250 KIAS / 3 000 m the buffet is at ≈ 2.1 g and the turn cannot be held level.
    /// </summary>
    [Theory]
    [InlineData(30, 250, 3000)]
    [InlineData(45, 250, 3000)]
    [InlineData(60, 280, 1500)]
    public void SteadyLevelTurnFollowsTheTurnEquations(double bank, double kcas, double altitude)
    {
        using var sim = Trimmed(kcas, altitude, feel: false);
        double integral = 0, previousHeading = sim["attitude.heading_deg"];
        double nSum = 0, rateSum = 0, betaSum = 0, tasSum = 0, bankSum = 0;
        int samples = 0;
        for (int i = 0; i < 600; i++)
        {
            sim.Run(0.1, () =>
            {
                double phi = sim["attitude.roll_deg"];
                sim["controls.roll"] = Math.Clamp(0.04 * (bank - phi) - 0.06 * sim["motion.p_dps"], -1, 1);
                double nCommand = 1 / Math.Cos(phi * MathUtil.DegToRad) + 0.02 * (altitude - sim["airdata.altitude_msl_m"])
                                  - 0.05 * sim["airdata.vs_fpm"] / 196.85;
                double error = nCommand - sim["motion.load_factor"];
                integral = Math.Clamp(integral + 0.3 * error * SimHarness.Dt, -1, 1);
                sim["controls.pitch"] = Math.Clamp(integral + 0.2 * error - 0.02 * sim["motion.q_dps"], -1, 1);
                double throttle = Math.Clamp(sim["controls.throttle.1"] + 0.02 * (kcas - sim["airdata.ias_kt"]) * SimHarness.Dt, 0, 1);
                sim["controls.throttle.1"] = sim["controls.throttle.2"] = throttle;
            });
            double heading = sim["attitude.heading_deg"];
            double rate = MathUtil.WrapPi((heading - previousHeading) * MathUtil.DegToRad) * MathUtil.RadToDeg / 0.1;
            previousHeading = heading;
            if (i < 300)
                continue;
            nSum += sim["motion.load_factor"];
            rateSum += rate;
            betaSum += Math.Abs(sim["airdata.beta_deg"]);
            tasSum += sim["airdata.tas_mps"];
            bankSum += sim["attitude.roll_deg"];
            samples++;
        }
        double n = nSum / samples, omega = rateSum / samples, v = tasSum / samples, phiMean = bankSum / samples;
        double nTheory = 1 / Math.Cos(phiMean * MathUtil.DegToRad);
        double omegaTheory = G * Math.Tan(phiMean * MathUtil.DegToRad) / v * MathUtil.RadToDeg;
        output.WriteLine($"bank {phiMean:0.0}°: n {n:0.000} (1/cos φ {nTheory:0.000}), turn rate {omega:0.00}°/s (g·tan φ/V {omegaTheory:0.00}), |β| {betaSum / samples:0.00}°");
        // motion.load_factor is the body-z specific force: at the turn's α of 4–8° it reads 1–3 % under the total.
        Assert.InRange(n / nTheory, 0.96, 1.02);
        Assert.InRange(omega / omegaTheory, 0.96, 1.04);
        Assert.True(betaSum / samples < 1.0, "the turn is coordinated");
    }

    /// <summary>
    /// A held two-hand pull (75 lbf, through the elevator feel) from trimmed level flight at 1 500 m: the 737 has
    /// no envelope protection, the pull reaches the buffet and the stick shaker at any speed. Expected maximum:
    /// n ≈ (V/V_S1g)² reduced by the C_Lmax loss with Mach (V_S1g clean ≈ 157 KIAS at 67 t): ≈ 2.3 g at 250 KIAS
    /// (M 0.40) and ≈ 3 g at 300 KIAS (M 0.48), above the 2.5 g limit load.
    /// </summary>
    [Theory]
    [InlineData(250, 2.15)]  // with the column dynamics the pull has no step overshoot
    [InlineData(300, 2.6)]
    public void TwoHandPullReachesTheBuffet(double kcas, double minimumPeakNz)
    {
        using var sim = Trimmed(kcas, 1500, feel: true);
        double peak = 0;
        bool shaker = false;
        sim.Run(6, () =>
        {
            sim["controls.pitch"] = 1;
            sim["controls.roll"] = Math.Clamp(-0.05 * sim["attitude.roll_deg"], -1, 1);
            peak = Math.Max(peak, sim["motion.load_factor"]);
            shaker |= sim["warnings.stall"] >= 0.5;
        });
        output.WriteLine($"{kcas} KIAS, full column force: peak n {peak:0.00} g, stick shaker {shaker}");
        Assert.True(peak >= minimumPeakNz, $"peak load factor {peak:0.00} g");
        Assert.True(shaker, "a full pull must reach the stall warning");
    }

    /// <summary>
    /// In a 45° banked level turn at 270 KIAS / 1 500 m, holding the keyboard pull key (column force ramping at
    /// 0.25/s, as FlightInput does) tightens the turn: within 6 s the load factor exceeds 2 g and the turn rate
    /// grows by more than half over the 45° level-turn rate (g·√(n²−1)/V).
    /// </summary>
    [Fact]
    public void HeldPullTightensABankedTurn()
    {
        using var sim = Trimmed(270, 1500, feel: true);
        // Roll into 45° and hold the bank with a level-turn pull, then hold the "pull" key.
        sim.Run(15, () =>
        {
            double phi = sim["attitude.roll_deg"];
            sim["controls.roll"] = Math.Clamp(0.04 * (45 - phi) - 0.06 * sim["motion.p_dps"], -1, 1);
            sim["controls.pitch"] = Math.Clamp(0.6 * (1.41 - sim["motion.load_factor"]) + sim["controls.pitch"] * 0.999, -1, 1);
        });
        double v = sim["airdata.tas_mps"];
        double levelRate = G / v * MathUtil.RadToDeg; // tan 45° = 1
        double force = sim["controls.pitch"], peakN = 0, peakRate = 0;
        sim.Run(6, () =>
        {
            force = Math.Min(1, force + 0.25 * SimHarness.Dt);
            sim["controls.pitch"] = force;
            double phi = sim["attitude.roll_deg"];
            sim["controls.roll"] = Math.Clamp(0.04 * (45 - phi) - 0.06 * sim["motion.p_dps"], -1, 1);
            double n = sim["motion.load_factor"];
            peakN = Math.Max(peakN, n);
            peakRate = Math.Max(peakRate, G * Math.Sqrt(Math.Max(0, n * n - 1)) / sim["airdata.tas_mps"] * MathUtil.RadToDeg);
        });
        output.WriteLine($"45° bank at 270 KIAS: level-turn rate {levelRate:0.0}°/s; held pull → peak n {peakN:0.00} g, peak turn rate {peakRate:0.0}°/s");
        Assert.True(peakN > 2.0, $"peak load factor {peakN:0.00} g");
        Assert.True(peakRate > 1.5 * levelRate, "the pull tightens the turn");
    }
}
