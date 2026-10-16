using WingSim.Tests.Performance;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320's take-off THS setting (research 14 FECHA 1.4): Airbus sets the THS for take-off from the CG alone, the
/// same for every CONF (FCOM PER-TOF, the MCDU PERF TAKE OFF page), as a rotation setting: with it the pilot rotates
/// at about 3°/s towards the SRS attitude with a normal sidestick input (FCTM: about 2/3 back stick, then adjusted to
/// keep the rate), and the lift-off attitude stays clear of a tail strike (11.7° with the main gear compressed, FCOM;
/// 13.5° with the struts extended). The fly-by-wire trims itself after lift-off. The package's table (performance.json
/// trimByCg) is flown here by the harness's pilot, who tracks a 3°/s rotation, in CONF 1+F, 2 and 3, at a forward, mid
/// and aft CG and at a light and a heavy mass. The sidestick of a fly-by-wire Airbus has no feel beyond its spring (its
/// force follows its deflection), so a normal force is a normal deflection: the stick the rotation takes stays inside
/// the normal range, never at the stop.
/// </summary>
public sealed class A320TakeoffRotationTests(ITestOutputHelper output)
{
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
    public void CgOnlyThsGivesANormalRotation(int conf, double cgPercentMac, double massT)
    {
        var profile = A320Takeoff.Create(1.13, cgPercentMac);
        double vr = profile.Speeds(massT * 1000, conf).Vr;
        double trim = double.NaN, groundPitch = double.NaN, liftoffPitch = double.NaN;
        double tStart = double.NaN, tEnd = double.NaN, tVr = double.NaN, tLiftoff = double.NaN;
        double stickSum = 0, stickMax = 0;
        int stickCount = 0;
        bool airborne = false;
        var r = TakeoffHarness.Run(new TakeoffConditions(0, 15, massT * 1000, conf), TakeoffHarness.RunKind.AllEngines, profile: profile,
            traceSteps: 1, trace: (sim, t) =>
            {
                double pitch = sim["attitude.pitch_deg"];
                if (double.IsNaN(trim))
                {
                    trim = sim["controls.stab_trim"];
                    groundPitch = pitch;
                }
                if (double.IsNaN(tVr) && sim["airdata.ias_kt"] >= vr)
                    tVr = t;
                // Rotation rate: the mean over the rotation from 2° to 8° above the ground attitude.
                if (double.IsNaN(tStart) && pitch >= groundPitch + 2)
                    tStart = t;
                if (double.IsNaN(tEnd) && pitch >= groundPitch + 8)
                    tEnd = t;
                bool onGround = sim["gear.main.L.wow"] > 0.5 || sim["gear.main.R.wow"] > 0.5;
                // The stick the rotation takes, from VR to the lift-off.
                if (!double.IsNaN(tVr) && !airborne)
                {
                    double stick = sim["controls.pitch"];
                    stickSum += stick;
                    stickMax = Math.Max(stickMax, stick);
                    stickCount++;
                }
                if (!airborne && !onGround && !double.IsNaN(tVr))
                {
                    airborne = true;
                    liftoffPitch = pitch;
                    tLiftoff = t;
                }
            });
        double rate = 6 / (tEnd - tStart), stickMean = stickSum / stickCount;
        output.WriteLine($"CONF {A320Takeoff.Conf(conf)}, {cgPercentMac} % MAC, {massT} t: THS {trim:0.00}° UP, rotation {rate:0.00}°/s, " +
                         $"stick mean {stickMean:0.00} max {stickMax:0.00}, VR to lift-off {tLiftoff - tVr:0.0} s, lift-off {liftoffPitch:0.0}° " +
                         $"at {r.LiftoffKcas:0} KCAS, max pitch on the ground {r.MaxPitchOnGround:0.0}°, tail strike {r.TailStrike}");
        Assert.False(r.TailStrike, "tail strike");
        Assert.InRange(r.MaxPitchOnGround, 5, 11.7);
        Assert.InRange(rate, 2.5, 3.5);
        // Back stick is needed (the setting does not rotate the aircraft by itself) and never reaches the stop. The FCTM's
        // "about 2/3 back stick" for 3°/s is not matched: the model takes 0.11–0.24 on average (0.26–0.40 at most), its pitch
        // response to the sidestick on the ground being about twice the real one (FECHA 1.4, backlog 08).
        Assert.InRange(stickMean, 0.05, 0.8);
        Assert.InRange(stickMax, 0, 0.95);
    }
}
