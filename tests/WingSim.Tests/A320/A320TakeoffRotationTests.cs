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
/// Measured 2026-10-16 after FECHA 1.8 (DATCOM elevator 0.80, the high-lift lift curves, the class II CG height, the full
/// ground image of the tail, the CG-only THS anchored on NTSB CHI01FA104, the linear temporary law with the ground mode's
/// 20° limit): 3.50–5.16°/s, 4.27°/s on average; 1.8–2.8 s from VR to the lift-off, 6.8–8.4° at the lift-off; no tail
/// strike. Before 1.8: 5.2–6.8°/s and 1.6–2.1 s. The FCTM's 3.0 ± 0.5°/s, 3–5 s and 7–10° are not met (research 14
/// FECHA 1.8 🟡): the elevator is DATCOM's and passes CS 25.107(e) with one engine out (<see cref="EngineOutFullStickStillRotates"/>),
/// so the rest points at the sidestick-to-elevator law, linear here as in FlightGear's a320-fcs.xml (±0.02 dead band);
/// no published Airbus sidestick order curve was found to shape it (backlog 08 §12; the FCOM's ground mode is described
/// as a direct relationship between stick and elevator deflection).
/// </para>
/// <para>
/// Two kinds of test, kept apart. Hard criteria: no tail strike and the ground attitude below the 11.7° limit with the
/// FCTM's stick (<see cref="FctmStickRotationClearsTheTail"/>), and CS 25.107(e)'s engine-out rotation of at least 3°/s
/// (<see cref="EngineOutFullStickStillRotates"/>). Characterisation (drift) guards, named so: they pin the measured,
/// off-target values of the open FECHA 1.8 🟡 criteria and print the FCTM's targets beside them, so a change in the
/// aircraft shows up; they are not acceptance (<see cref="FctmStickRotationCharacterisation"/>,
/// <see cref="FctmStickMeanRotationRateCharacterisation"/>, <see cref="Northwest985NoseLiftCharacterisation"/>).
/// </para>
/// </summary>
public sealed class A320TakeoffRotationTests(ITestOutputHelper output)
{
    /// <summary>The FCTM's rotation input: about 2/3 back sidestick.</summary>
    public const double FctmStick = 2.0 / 3.0;

    public readonly record struct Rotation(double Ths, double Rate, double VrToLiftoff, double LiftoffPitch, double MaxGroundPitch, bool TailStrike);

    /// <summary>
    /// TOGA on the brakes, released, the sidestick at <paramref name="stick"/> from VR, the THS from the package's CG-only
    /// table: the rotation that follows. With <paramref name="oneEngineOut"/> engine 1 is shut down 4 kt before VR (V_EF).
    /// </summary>
    public static Rotation HeldStick(int conf, double cgPercentMac, double massKg, double stick = FctmStick, bool oneEngineOut = false)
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
            if (oneEngineOut && sim["airdata.ias_kt"] >= vr - 4)
                sim["controls.engine.1.master"] = 0;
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

    /// <summary>
    /// Hard criterion: the FCTM's 2/3 stick held from VR never strikes the tail, and the ground attitude stays below the
    /// 11.7° limit with the main gear compressed (FCOM), in every CONF, CG and mass.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void FctmStickRotationClearsTheTail(int conf, double cgPercentMac, double massT)
    {
        var r = HeldStick(conf, cgPercentMac, massT * 1000);
        output.WriteLine($"CONF {A320Takeoff.Conf(conf)}, {cgPercentMac} % MAC, {massT} t, 2/3 stick held: max pitch on the ground " +
                         $"{r.MaxGroundPitch:0.0}° (limit 11.7°), tail strike {r.TailStrike}");
        Assert.False(r.TailStrike, "tail strike");
        Assert.InRange(r.MaxGroundPitch, 5, 11.7);
    }

    /// <summary>
    /// Characterisation (drift) guard of the open research 14 FECHA 1.8 🟡 criterion, not acceptance: the FCTM wants ≈ 3°/s
    /// (3.0 ± 0.5), 3–5 s from VR to the lift-off and 7–10° at the lift-off; the model, measured 2026-10-16, rotates at
    /// 3.50–5.16°/s, lifts off 1.8–2.8 s after VR at 6.8–8.4°. The bands pin those values.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void FctmStickRotationCharacterisation(int conf, double cgPercentMac, double massT)
    {
        var r = HeldStick(conf, cgPercentMac, massT * 1000);
        output.WriteLine($"CONF {A320Takeoff.Conf(conf)}, {cgPercentMac} % MAC, {massT} t: THS {r.Ths:0.00}° UP, 2/3 stick held: rotation " +
                         $"{r.Rate:0.00}°/s (FCTM 3.0 ± 0.5), VR to lift-off {r.VrToLiftoff:0.00} s (FCTM 3–5), lift-off {r.LiftoffPitch:0.0}° " +
                         $"(FCTM 7–10) [FECHA 1.8 🟡, drift guard]");
        Assert.InRange(r.Rate, 3.2, 5.5);
        Assert.InRange(r.VrToLiftoff, 1.6, 3.1);
        Assert.InRange(r.LiftoffPitch, 6.5, 9.0);
    }

    /// <summary>
    /// Characterisation (drift) guard of the open research 14 FECHA 1.8 🟡 criterion, not acceptance: averaged over the
    /// 18 cases the FCTM's stick should give 3.0 ± 0.5°/s; measured 2026-10-16, 4.27°/s; ± 0.3 pins it.
    /// </summary>
    [Fact]
    public void FctmStickMeanRotationRateCharacterisation()
    {
        var cases = Cases().Select(c => ((int)c[0], (double)c[1], (double)c[2])).ToArray();
        var rates = new double[cases.Length];
        Parallel.For(0, cases.Length, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
            rates[i] = HeldStick(cases[i].Item1, cases[i].Item2, cases[i].Item3 * 1000).Rate);
        output.WriteLine($"rotation with 2/3 stick held: {rates.Average():0.00}°/s on average (FCTM 3.0 ± 0.5), {rates.Min():0.00}–{rates.Max():0.00}°/s " +
                         "[FECHA 1.8 🟡, drift guard]");
        Assert.Equal(4.27, rates.Average(), 0.3);
    }

    /// <summary>
    /// CS 25.107(e)(1)(iv) and AC 25-7D: with one engine failed at V_EF the airplane must still rotate briskly with the full
    /// back stick the regulation allows: CONF 1+F at MTOW and a forward CG, the heaviest pitch-up demand, at least 3°/s.
    /// </summary>
    [Theory]
    [InlineData(25.0)]
    [InlineData(28.0)]
    public void EngineOutFullStickStillRotates(double cgPercentMac)
    {
        var r = HeldStick(1, cgPercentMac, 78000, 1.0, oneEngineOut: true);
        output.WriteLine($"CONF 1+F, {cgPercentMac} % MAC, 78 t, engine 1 out at VR − 4 kt, full stick: rotation {r.Rate:0.00}°/s, " +
                         $"VR to lift-off {r.VrToLiftoff:0.00} s, lift-off {r.LiftoffPitch:0.0}°, tail strike {r.TailStrike}");
        Assert.False(r.TailStrike, "tail strike");
        Assert.True(r.Rate >= 3, $"{r.Rate:0.00}°/s");
    }

    /// <summary>
    /// Northwest 985 (NTSB CHI01FA104, A320, 69.6 t, CG 37.6 % MAC, CONF 1+F, TOGA): the THS set 1.7° nose UP instead of
    /// 1.7° DN, the flight data recorder and the crew put the nose rising by itself at or below ≈ 100 kt, well before the
    /// VR of 144 kt. Here the FCTM's stick for the roll (NO-020: half forward to 80 kt, released to neutral by 100 kt), then
    /// neutral: the speed from which the nose gear stays unloaded, and the speed at which the nose has risen 1°.
    /// <para>
    /// Research 14 FECHA 1.8's acceptance is 100–115 kt; measured 2026-10-16 after 1.8 (the full ground image of the tail,
    /// the class II CG height, the DATCOM elevator, the high-lift lift curves): the nose gear carries 15 kN at 97 kt, 3–6 kN
    /// (0.4–0.9 % of the weight) from 102 to 122 kt once the stick is neutral, is unloaded for good from 129 kt and the
    /// nose rises 1° at 141 kt, just past the VR of 139 (with the stick neutral all the way it first unloads at 124 kt;
    /// 150 kt before 1.8). The missing nose-up moment is ≈ 60 kN·m at 110 kt (ΔCm ≈ 0.06–0.09). Measured and excluded:
    /// thrust line 0° (fan axis), nacelles +5 kN·m, fuselage Munk +16 kN·m, tail in ground effect, gear drag. The leading
    /// candidate is the jet-induced downwash at the THS at TOGA, bounded at 5.4° at 110 kt in still air (Ricou–Spalding)
    /// and plausibly 1–2° in the moving stream; it needs a validation source before it enters the model (backlog 08 §12).
    /// Characterisation (drift) guard of that open FECHA 1.8 🟡 criterion, not acceptance: the nose gear unloads for good
    /// between 100 kt and VR (the FDR and the crew's ≤ 100 kt is printed beside it).
    /// </para>
    /// </summary>
    [Fact]
    public void Northwest985NoseLiftCharacterisation()
    {
        const double massKg = 69600, cg = 37.6, misSetThs = 1.7;
        var profile = A320Takeoff.Create(1.13, cg);
        using var sim = TakeoffHarness.Prepare(new TakeoffConditions(0, 15, massKg, 1), null, profile);
        double vr = profile.Speeds(massKg, 1).Vr;
        sim["controls.stab_trim"] = misSetThs;
        A320Harness.SetLevers(sim, A320Harness.LeverToga);
        sim.Run(9);
        sim["controls.parking_brake"] = 0;
        double heading0 = sim["attitude.heading_deg"], pitch0 = double.NaN, unloaded = double.NaN, noseLift = double.NaN, t = 0;
        var trace = new List<string>();
        while (t < 80 && double.IsNaN(noseLift) && sim["airdata.ias_kt"] < vr + 15)
        {
            double headingError = MathUtil.WrapPi((heading0 - sim["attitude.heading_deg"]) * MathUtil.DegToRad) * MathUtil.RadToDeg;
            sim["controls.yaw"] = Math.Clamp(0.5 * headingError - 0.6 * sim["motion.r_dps"], -1, 1);
            double ias = sim["airdata.ias_kt"];
            sim["controls.pitch"] = -0.5 * Math.Clamp((100 - ias) / 20, 0, 1);
            sim.Aircraft.Step(SimHarness.Dt);
            t += SimHarness.Dt;
            if ((int)Math.Round(t / SimHarness.Dt) % (int)Math.Round(1 / SimHarness.Dt) == 0)
                trace.Add($"{ias:0}:{sim["gear.nose.load_n"] / 1000:0}/{sim["attitude.pitch_deg"] - pitch0:0.0}");
            // The nose gear unloaded for good: from the last time it carried load (a released stick rocks it briefly).
            if (sim["gear.nose.load_n"] >= 100)
                unloaded = double.NaN;
            else if (double.IsNaN(unloaded) && ias > 40)
                unloaded = ias;
            // The rolling attitude at 60 kt is the reference (the brake release itself rocks the airplane on its gear).
            if (double.IsNaN(pitch0) && ias >= 60)
                pitch0 = sim["attitude.pitch_deg"];
            if (sim["attitude.pitch_deg"] - pitch0 >= 1)
                noseLift = ias;
        }
        output.WriteLine($"NW985: THS {misSetThs:0.0}° UP at {cg} % MAC (the correct setting 1.7° DN), VR {vr:0} KCAS: " +
                         $"the nose gear unloads for good at {unloaded:0} kt and the nose rises 1° at {noseLift:0} kt " +
                         $"(NTSB: ≈ 100 kt or below; FECHA 1.8 acceptance 100–115 kt) [FECHA 1.8 🟡, drift guard]");
        output.WriteLine($"  each second, KCAS:nose gear kN/pitch rise °: {string.Join(" ", trace)}");
        Assert.InRange(unloaded, 100, vr);
    }
}
