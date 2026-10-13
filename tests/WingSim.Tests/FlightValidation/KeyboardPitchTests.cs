using Microsoft.Xna.Framework.Input;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Input;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Owner report ("gangorra/chicote"): hold the pitch key, the nose rises; release it and the nose whips back "as if
/// the key had never been pressed". Flown through the real input path (keyboard → InputFrame → FlightInput → bus →
/// FlightControls.cs feel and column → elevator) at 250 KIAS / 3 000 m, 3 s pull, frames at 60 Hz.
/// <para>Physics: releasing the yoke lets the column return to neutral, the elevator to its trimmed position and the
/// aircraft to its trimmed angle of attack. The attitude therefore falls back by the angle-of-attack excursion
/// through the short period (~1–2 s), while the flight-path change persists. It does not go back to the old
/// attitude.</para>
/// <para>Measured (3 s pull, spring mode).
/// Before: column and elevator back in 0.28 s (one key-release step), nose back 6.5° from 16.2°.
/// After: the column has mass, spring and damper (ωn 8 rad/s, ζ 0.8) and the elevator is 90 % back in
/// 0.57 s; the nose comes back 4.8° from 14.8°, which is the AoA excursion, and settles ≈ 6° above the start.
/// With the hold mode or the auto-trim aid it comes back 0.1°.</para>
/// </summary>
public sealed class KeyboardPitchTests(ITestOutputHelper output)
{
    private sealed record Release(double SwingBack, double AlphaExcursion, double ElevatorReturn, double TrimMoved, double ThetaGain);

    private static Release PullAndRelease(Keys key, KeyboardPitchMode mode, bool autoTrim, double hold = 3)
    {
        using var sim = new SimHarness();
        sim["controls.column_feel"] = 1;
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3000 }, Math.PI / 2, TrimSpeed.Kcas(250));
        Assert.True(trim.Converged);
        var frame = new InputFrame(InputBindings.Defaults());
        var cockpit = CockpitLayout.Create(sim.Aircraft.Package.Manifest, sim.Aircraft.Instance.Variables);
        var input = new FlightInput(sim.Aircraft.Instance.Variables, cockpit) { PitchMode = mode, AutoTrim = autoTrim };
        double alphaTrim = sim["airdata.alpha_deg"], elevTrim = sim["surfaces.elevator.L.deg"], trim0 = sim["controls.stab_trim"];
        double theta0 = sim["attitude.pitch_deg"];
        double t = 0, thetaRelease = 0, qRelease = 0, alphaRelease = 0, elevRelease = 0, extreme = double.NaN, tElev = double.NaN, thetaEnd = 0;
        const double dt = 1.0 / 60;
        while (t < hold + 8)
        {
            bool down = t < hold;
            frame.Update(down ? new KeyboardState(key) : new KeyboardState(), -1);
            input.Update(frame, dt);
            sim.Run(dt);
            t += dt;
            double theta = sim["attitude.pitch_deg"];
            if (down)
            {
                (thetaRelease, qRelease, alphaRelease, elevRelease) = (theta, sim["motion.q_dps"], sim["airdata.alpha_deg"], sim["surfaces.elevator.L.deg"]);
                continue;
            }
            extreme = double.IsNaN(extreme) ? theta : qRelease > 0 ? Math.Min(extreme, theta) : Math.Max(extreme, theta);
            if (double.IsNaN(tElev) && Math.Abs(sim["surfaces.elevator.L.deg"] - elevTrim) < 0.1 * Math.Abs(elevRelease - elevTrim))
                tElev = t - hold;
            thetaEnd = theta;
        }
        return new Release(Math.Abs(thetaRelease - extreme), Math.Abs(alphaRelease - alphaTrim), tElev, Math.Abs(sim["controls.stab_trim"] - trim0),
            Math.Abs(thetaEnd - theta0));
    }

    /// <summary>
    /// Spring-centred yoke: no whip beyond the physics. The nose comes back by at most the angle-of-attack excursion
    /// (+0.5°), the elevator takes ≥ 0.4 s to return (column dynamics, not a step), and the aircraft keeps most of
    /// the attitude it gained (the flight path changed).
    /// </summary>
    [Theory]
    [InlineData(Keys.Down)]
    [InlineData(Keys.Up)]
    public void SpringYokeReleaseIsTheShortPeriodNotAWhip(Keys key)
    {
        var r = PullAndRelease(key, KeyboardPitchMode.Spring, false);
        output.WriteLine($"{key}: attitude swing back {r.SwingBack:0.00}°, AoA excursion at release {r.AlphaExcursion:0.00}°, elevator 90 % back in {r.ElevatorReturn:0.00} s, attitude kept {r.ThetaGain:0.0}°");
        Assert.True(r.SwingBack <= r.AlphaExcursion + 0.5, "the nose must not come back more than the AoA it gained");
        Assert.True(r.ElevatorReturn >= 0.4, "a released column returns over ~0.5 s, not in one step");
        Assert.True(r.ThetaGain > 1.5, "the attitude change persists (new flight path)");
    }

    /// <summary>Hold mode: the column stays where the keys leave it — the attitude keeps changing smoothly, no swing back.</summary>
    [Fact]
    public void HoldModeKeepsTheColumn()
    {
        var r = PullAndRelease(Keys.Down, KeyboardPitchMode.Hold, false);
        output.WriteLine($"hold: attitude swing back {r.SwingBack:0.00}°");
        Assert.True(r.SwingBack < 0.5);
    }

    /// <summary>Auto-trim aid: on release the column force is handed over to the stabilizer trim; the attitude stays.</summary>
    [Fact]
    public void AutoTrimAidHoldsTheAttitude()
    {
        var r = PullAndRelease(Keys.Down, KeyboardPitchMode.Spring, true);
        output.WriteLine($"auto-trim: attitude swing back {r.SwingBack:0.00}°, trim moved {r.TrimMoved:0.00} u");
        Assert.True(r.SwingBack < 0.5);
        Assert.True(r.TrimMoved > 0.3, "the stabilizer took over the force");
    }
}
