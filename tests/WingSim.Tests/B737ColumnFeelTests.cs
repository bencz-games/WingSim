using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The pilot flies the column by force through the elevator feel system (FlightControls.cs). A held pull
/// must give a smooth, speed-independent manoeuvre, and the Elevator Feel Shift must hold the airplane at
/// the stick shaker instead of letting it cycle through the stall (owner report: a held pull made the
/// nose rise, drop and rise again, "efeito gangorra").
/// </summary>
public class B737ColumnFeelTests(ITestOutputHelper output)
{
    private static SimHarness Trimmed(double kcas, int flapLever, double flapDeg)
    {
        var sim = new SimHarness();
        sim["controls.column_feel"] = 1;
        sim["controls.flaps.lever"] = flapLever;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = flapDeg;
        sim["surfaces.slat.L.pct"] = sim["surfaces.slat.R.pct"] = flapLever > 0 ? 50 : 0;
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 1500 }, Math.PI / 2, TrimSpeed.Kcas(kcas));
        Assert.True(trim.Converged);
        return sim;
    }

    /// <summary>Keyboard-style pull: ramps to the force like FlightInput (0.25/s) and holds it.</summary>
    private static (double PeakNz, double PeakAlpha, int AlphaReversals) HoldPull(SimHarness sim, double force, double seconds)
    {
        double f = 0, peakNz = 0, peakAlpha = double.MinValue, prevAlpha = sim["airdata.alpha_deg"], trend = 0;
        int reversals = 0;
        sim.Run(seconds, () =>
        {
            f = Math.Min(force, f + 0.25 * SimHarness.Dt);
            sim["controls.pitch"] = f;
            peakNz = Math.Max(peakNz, sim["motion.load_factor"]);
            double a = sim["airdata.alpha_deg"];
            peakAlpha = Math.Max(peakAlpha, a);
            double d = a - prevAlpha;
            if (Math.Abs(d) > 0.002) // ignore noise below 0.5°/s
            {
                if (trend != 0 && Math.Sign(d) != Math.Sign(trend) && a > 12)
                    reversals++;
                trend = d;
            }
            prevAlpha = a;
        });
        return (peakNz, peakAlpha, reversals);
    }

    [Fact]
    public void SameForceGivesSimilarLoadFactorAtDifferentSpeeds()
    {
        using var slow = Trimmed(210, 0, 0);
        using var fast = Trimmed(300, 0, 0);
        var a = HoldPull(slow, 0.3, 3.5);
        var b = HoldPull(fast, 0.3, 3.5);
        output.WriteLine($"0.3 force: 210 kt peak nz {a.PeakNz:0.00}, 300 kt peak nz {b.PeakNz:0.00}");
        Assert.InRange(a.PeakNz, 1.2, 2.2);
        Assert.InRange(b.PeakNz / a.PeakNz, 0.8, 1.35); // without feel the 300 kt pull is ~2× harder
    }

    /// <summary>
    /// The keyboard's held pull (half force) stays below the stall with the shaker as the warning; a full
    /// two-hand yank can overshoot to the stall angle (as on the real airplane), but must not seesaw.
    /// </summary>
    [Theory]
    [InlineData(180, 3, 5.0, 0.5, 15.5)]
    [InlineData(250, 0, 0.0, 0.5, 14.0)]
    [InlineData(180, 3, 5.0, 1.0, 17.5)]
    [InlineData(250, 0, 0.0, 1.0, 15.0)]
    public void HeldPullRidesTheShakerWithoutCyclingThroughTheStall(double kcas, int flapLever, double flapDeg, double force, double maxAlpha)
    {
        using var sim = Trimmed(kcas, flapLever, flapDeg);
        var r = HoldPull(sim, force, 8);
        output.WriteLine($"{kcas} kt flaps {flapDeg}, force {force}: peak α {r.PeakAlpha:0.0}°, peak nz {r.PeakNz:0.00}, " +
                         $"α reversals above 12° {r.AlphaReversals}, shaker {sim["warnings.stall"]:0}, IAS {sim["airdata.ias_kt"]:0}");
        Assert.True(r.PeakAlpha < maxAlpha, $"peak α {r.PeakAlpha:0.0}° ≥ {maxAlpha}°");
        Assert.True(r.AlphaReversals <= 4, "no stall/reattach seesaw");
        Assert.True(r.PeakNz < 2.6, "inside the 2.5 g limit (+ dynamic overshoot)");
    }
}
