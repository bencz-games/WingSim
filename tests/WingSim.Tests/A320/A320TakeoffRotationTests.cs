using WingSim.Core.Mathematics;
using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320's rotation with the FCTM's input (research 14 FECHA 1.4 and 1.8): at VR the pilot applies about 2/3 back
/// sidestick (FCTM NO-020, "aft CG: slightly less") and the aircraft rotates at about 3°/s, the THS being set for take-off
/// by the CG alone (performance.json trimByCg, the Airbus rotation setting). On the ground at take-off speed the ground
/// mode's reduced gain makes that stick ≈ 13° of elevator (scripts/FlightControlLaw.cs). Here the stick is held at 2/3 from
/// VR to the lift-off with TOGA, in CONF 1+F, 2 and 3, at 20, 28 and 35 % MAC and at 55 and 77 t, and the rotation is
/// measured: its rate from 2° to 8° above the ground attitude, the time from VR to the lift-off, the lift-off attitude
/// against the tail-strike limit (11.7° with the main gear compressed, FCOM).
/// <para>
/// Measured 2026-10-16 (before FECHA 1.8: 5.2–6.8°/s and 1.6–2.1 s with the stick held at 2/3): 1.9–4.1°/s, 3.0°/s on
/// average; 2.4–4.8 s from VR to the lift-off, 8.0–9.6° at the lift-off. What is left of the spread follows the take-off
/// thrust's nose-up moment, which weighs more at light mass and at the lower VR of CONF 3 (backlog 08 §12).
/// </para>
/// </summary>
public sealed class A320TakeoffRotationTests(ITestOutputHelper output)
{
    /// <summary>The FCTM's rotation input: about 2/3 back sidestick.</summary>
    public const double FctmStick = 2.0 / 3.0;

    public readonly record struct Rotation(double Ths, double Rate, double VrToLiftoff, double LiftoffPitch, double MaxGroundPitch, bool TailStrike);

    /// <summary>
    /// TOGA on the brakes, released, the sidestick at <paramref name="stick"/> from VR, the THS from the package's CG-only
    /// table: the rotation that follows.
    /// </summary>
    public static Rotation HeldStick(int conf, double cgPercentMac, double massKg, double stick = FctmStick)
    {
        var profile = A320Takeoff.Create(1.13, cgPercentMac);
        using var sim = TakeoffHarness.Prepare(new TakeoffConditions(0, 15, massKg, conf), null, profile);
        double vr = profile.Speeds(massKg, conf).Vr, ths = sim["controls.stab_trim"];
        A320Harness.SetLevers(sim, A320Harness.LeverToga);
        sim.Run(9);
        sim["controls.parking_brake"] = 0;
        double heading0 = sim["attitude.heading_deg"], pitch0 = sim["attitude.pitch_deg"];
        double t = 0, tVr = double.NaN, tLiftoff = double.NaN, t2 = double.NaN, t8 = double.NaN, liftoffPitch = double.NaN, maxGround = 0;
        bool strike = false;
        while (t < 90 && (double.IsNaN(tLiftoff) || t < tLiftoff + 0.5))
        {
            double headingError = MathUtil.WrapPi((heading0 - sim["attitude.heading_deg"]) * MathUtil.DegToRad) * MathUtil.RadToDeg;
            sim["controls.yaw"] = Math.Clamp(0.5 * headingError - 0.6 * sim["motion.r_dps"], -1, 1);
            if (double.IsNaN(tVr) && sim["airdata.ias_kt"] >= vr)
                tVr = t;
            sim["controls.pitch"] = double.IsNaN(tVr) ? 0 : stick;
            sim.Aircraft.Step(SimHarness.Dt);
            t += SimHarness.Dt;
            if (double.IsNaN(tVr))
                continue;
            double rise = sim["attitude.pitch_deg"] - pitch0;
            if (double.IsNaN(t2) && rise >= 2)
                t2 = t;
            if (double.IsNaN(t8) && rise >= 8)
                t8 = t;
            if (sim["gear.main.L.wow"] > 0.5 || sim["gear.main.R.wow"] > 0.5)
            {
                maxGround = Math.Max(maxGround, sim["attitude.pitch_deg"]);
                strike |= sim["damage.tail"] > 0;
            }
            else if (double.IsNaN(tLiftoff))
            {
                tLiftoff = t;
                liftoffPitch = sim["attitude.pitch_deg"];
            }
        }
        return new Rotation(ths, 6 / (t8 - t2), tLiftoff - tVr, liftoffPitch, maxGround, strike);
    }

    public static TheoryData<int, double, double> Cases()
    {
        var data = new TheoryData<int, double, double>();
        foreach (int conf in new[] { 1, 2, 3 })
            foreach (double cg in new[] { 20.0, 28.0, 35.0 })
                foreach (double mass in new[] { 55.0, 77.0 })
                    data.Add(conf, cg, mass);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void FctmStickRotatesAtAboutThreeDegreesPerSecond(int conf, double cgPercentMac, double massT)
    {
        var r = HeldStick(conf, cgPercentMac, massT * 1000);
        output.WriteLine($"CONF {A320Takeoff.Conf(conf)}, {cgPercentMac} % MAC, {massT} t: THS {r.Ths:0.00}° UP, 2/3 stick held: rotation " +
                         $"{r.Rate:0.00}°/s, VR to lift-off {r.VrToLiftoff:0.00} s, lift-off {r.LiftoffPitch:0.0}°, max pitch on the ground " +
                         $"{r.MaxGroundPitch:0.0}°, tail strike {r.TailStrike}");
        Assert.False(r.TailStrike, "tail strike");
        Assert.InRange(r.MaxGroundPitch, 5, 11.7);
        Assert.InRange(r.Rate, 1.8, 4.2);
        Assert.InRange(r.VrToLiftoff, massT > 70 ? 2.9 : 2.3, 5.0);
    }

    /// <summary>
    /// Averaged over the 18 cases the FCTM's stick gives the FCTM's rate: 3°/s ± 0.25 (the CG-only THS table is calibrated
    /// on this average, so the test guards it against drift in the aircraft).
    /// </summary>
    [Fact]
    public void FctmStickRotatesAtThreeDegreesPerSecondOnAverage()
    {
        var cases = Cases().Select(c => ((int)c[0], (double)c[1], (double)c[2])).ToArray();
        var rates = new double[cases.Length];
        Parallel.For(0, cases.Length, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
            rates[i] = HeldStick(cases[i].Item1, cases[i].Item2, cases[i].Item3 * 1000).Rate);
        output.WriteLine($"rotation with 2/3 stick held: {rates.Average():0.00}°/s on average, {rates.Min():0.00}–{rates.Max():0.00}°/s");
        Assert.Equal(3.0, rates.Average(), 0.25);
    }
}
