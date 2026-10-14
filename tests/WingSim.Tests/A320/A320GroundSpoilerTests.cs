using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Weather;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320's ground spoilers (scripts/FlightControlActuators.cs, FCOM DSC-27-10 logic) and the parked aircraft in a
/// tailwind: no ground spoilers at line-up with the lever ARMED and the levers at idle (the landing logic needs a flight),
/// extension on a rejected take-off only above 72 kt of wheel speed, retraction on disarming and at a touch and go; and
/// no buffet, stall warning or valid AoA at a standstill however the wind blows (owner's report 2026-10-14: AOA −175°,
/// "SPDBRK ARM 50°" and a shaking cockpit view while parked on SBGR 10L with 5 kt of tailwind).
/// </summary>
public sealed class A320GroundSpoilerTests(ITestOutputHelper output)
{
    private static SimHarness Parked(double tailwindKt = 0)
    {
        var wind = new WindModel();
        if (tailwindKt > 0)
            wind.Surface = new SurfaceWind(270 * MathUtil.DegToRad, tailwindKt * Units.KnotsToMps); // runway heading 090
        var sim = A320Harness.Create(wind: wind);
        A320Harness.Load(sim, 69000, 30);
        A320Harness.SetConf(sim, "1+F");
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2, settleSeconds: 3);
        // The runway start state (package.json startStates.runway): ground spoilers ARMED, levers at idle, parking brake.
        sim["controls.speedbrake.lever"] = -1;
        sim["controls.parking_brake"] = 1;
        A320Harness.SetLevers(sim, 0);
        return sim;
    }

    private static double MaxSpoiler(SimHarness sim)
    {
        double max = 0;
        for (int i = 1; i <= 5; i++)
            max = Math.Max(max, Math.Max(sim[$"surfaces.spoiler.L{i}.deg"], sim[$"surfaces.spoiler.R{i}.deg"]));
        return max;
    }

    /// <summary>
    /// Parked, ARMED, idle, 10 kt of tailwind for 30 s: the ground spoilers stay retracted, the AoA is not computed (CAS
    /// below 60 kt), no stall warning, and the wing's buffet (∝ q·S/W) is exactly zero at every step.
    /// </summary>
    [Fact]
    public void ParkedInATailwindIsQuiet()
    {
        using var sim = Parked(10);
        double maxBuffet = 0, maxSpoiler = 0, maxStall = 0, maxValid = 0, alpha = 0;
        sim.Run(30, () =>
        {
            maxBuffet = Math.Max(maxBuffet, Math.Max(sim["aero.wing.buffet"], sim["aero.stabilizer.buffet"]));
            maxSpoiler = Math.Max(maxSpoiler, MaxSpoiler(sim));
            maxStall = Math.Max(maxStall, sim["warnings.stall"]);
            maxValid = Math.Max(maxValid, sim["airdata.alpha_valid"]);
            alpha = sim["airdata.alpha_deg"];
        });
        output.WriteLine($"parked, 10 kt tailwind: true α {alpha:0.0}°, CAS {sim["airdata.ias_kt"]:0.0} kt, wing separation {sim["aero.wing.separation"]:0.00}, " +
                         $"max buffet {maxBuffet:0.0000}, max spoiler {maxSpoiler:0.0}°, stall warning {maxStall}, AoA valid {maxValid}");
        Assert.True(Math.Abs(alpha) > 90, "the wind blows from behind (true α beyond 90°)");
        Assert.Equal(0, maxBuffet);
        Assert.Equal(0, maxSpoiler);
        Assert.Equal(0, maxStall);
        Assert.Equal(0, maxValid);
    }

    /// <summary>The take-off roll with the spoilers ARMED: the AoA becomes valid at 60 kt CAS; the spoilers stay retracted.</summary>
    [Fact]
    public void TakeoffRollKeepsThemRetractedAndValidatesTheAoA()
    {
        using var sim = Parked();
        sim["controls.parking_brake"] = 0;
        A320Harness.SetLevers(sim, A320Harness.LeverToga);
        double validAt = double.NaN, maxSpoiler = 0;
        sim.Run(25, () =>
        {
            if (double.IsNaN(validAt) && sim["airdata.alpha_valid"] > 0.5)
                validAt = sim["airdata.ias_kt"];
            maxSpoiler = Math.Max(maxSpoiler, MaxSpoiler(sim));
            sim.HoldWingsLevel();
        });
        output.WriteLine($"AoA valid from {validAt:0.0} KCAS; max spoiler {maxSpoiler:0.0}°; at 25 s {sim["airdata.ias_kt"]:0} KCAS");
        Assert.InRange(validAt, 59.5, 61);
        Assert.Equal(0, maxSpoiler);
    }

    /// <summary>
    /// Rejected take-off: levers to idle at 60 kt (wheel speed below 72 kt) leaves the spoilers retracted; at 100 kt they
    /// extend fully (50°) and stay out until the lever is disarmed.
    /// </summary>
    [Theory]
    [InlineData(60, false)]
    [InlineData(100, true)]
    public void RejectedTakeoffExtendsThemAbove72Kt(double rejectKcas, bool extends)
    {
        using var sim = Parked();
        sim["controls.parking_brake"] = 0;
        A320Harness.SetLevers(sim, A320Harness.LeverToga);
        sim.Run(40, () =>
        {
            if (sim["airdata.ias_kt"] >= rejectKcas)
                A320Harness.SetLevers(sim, 0);
            sim.HoldWingsLevel();
        });
        double atStop = MaxSpoiler(sim);
        output.WriteLine($"reject at {rejectKcas} KCAS: spoilers {atStop:0.0}°, ground spoilers {sim["fctl.ground_spoilers"]}, speed {sim["motion.groundspeed_kt"]:0} kt");
        Assert.Equal(extends ? 50 : 0, atStop, 0.1);
        if (extends)
        {
            sim["controls.speedbrake.lever"] = 0; // disarmed
            sim.Run(3);
            Assert.Equal(0, MaxSpoiler(sim), 0.1);
        }
    }

    /// <summary>
    /// Landing: from 10 m over the runway (wheels ≈ 5.6 m) at VREF on a 1° path (≈ 4 ft/s at touchdown), CONF FULL, idle:
    /// the armed spoilers extend fully at touchdown (50° in ≈ 2 s); the levers to CL (22.5° of TLA, beyond 20°: a touch
    /// and go) retract them.
    /// </summary>
    [Fact]
    public void LandingExtendsThemAndATouchAndGoRetractsThem()
    {
        using var sim = A320Harness.Create();
        A320Harness.Load(sim, 60000, 28, fuelKg: 4000);
        A320Harness.SetConf(sim, "FULL");
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 10 }, Math.PI / 2,
            WingSim.FlightDynamics.Initialization.TrimSpeed.Kcas(A320LandingTests.Vref(60000)), -1 * MathUtil.DegToRad, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        sim["controls.speedbrake.lever"] = -1;
        sim["controls.parking_brake"] = 0;
        A320Harness.SetLevers(sim, 0);
        double t = 0;
        while (t < 30 && sim["gear.main.L.wow"] + sim["gear.main.R.wow"] < 2)
        {
            sim.HoldWingsLevel();
            sim.Run(0.1);
            t += 0.1;
        }
        for (int i = 0; i < 6; i++)
        {
            sim.Run(0.5); // 50° at 30°/s
            output.WriteLine(FormattableString.Invariant($"+{0.5 * (i + 1):0.0} s: wow {sim["gear.main.L.wow"]}/{sim["gear.main.R.wow"]}, spoilers {MaxSpoiler(sim):0.0}°, VS {sim["airdata.vs_fpm"]:0} fpm"));
        }
        double out1 = MaxSpoiler(sim);
        A320Harness.SetLevers(sim, A320Harness.LeverClimb);
        sim.Run(2);
        double out2 = MaxSpoiler(sim);
        output.WriteLine($"touchdown after {t:0.0} s: spoilers {out1:0.0}°; levers at CL: {out2:0.0}°");
        Assert.Equal(50, out1, 0.1);
        Assert.Equal(0, out2, 0.1);
    }
}
