using Microsoft.Xna.Framework.Input;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Input;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Owner report: "the speedbrake still doesn't work". Flown through the player's path: default key bindings →
/// InputFrame → FlightInput → speedbrake lever → FlightControls.cs → spoiler panels → aerodynamics. Cause found: with
/// the thrust left where it was (there is no autothrottle) the flight detent only slows the 737 by ≈ 0.5 kt/s at
/// 250 KIAS (≈ 25 kt per minute), which reads as "nothing happens"; the speedbrake is meant to be used with idle
/// thrust (FCTM), where it doubles the deceleration. The lever now steps one detent per key press (B out, Shift+B in,
/// through ARMED), the HUD shows the detent and the panel angle and an amber SPEEDBRAKES EXTENDED, and the spoiler
/// wake buffets the cockpit.
/// </summary>
public sealed class SpeedbrakePlayerTests(ITestOutputHelper output)
{
    private sealed class Player
    {
        private readonly InputFrame _frame = new(InputBindings.Defaults());
        private readonly FlightInput _input;
        private readonly SimHarness _sim;

        public Player(SimHarness sim)
        {
            _sim = sim;
            _input = new FlightInput(sim.Aircraft.Instance.Variables, CockpitLayout.Create(sim.Aircraft.Package.Manifest, sim.Aircraft.Instance.Variables));
        }

        /// <summary>One 60 Hz frame with these keys down (an edge is a press).</summary>
        public void Frame(params Keys[] keys)
        {
            _frame.Update(new KeyboardState(keys), -1);
            _input.Update(_frame, 1.0 / 60);
            _sim.Run(1.0 / 60, () => _sim.HoldAltitudeAndSpeed(3048, 0, autoThrottle: false));
        }

        public void Press(params Keys[] keys)
        {
            Frame(keys);
            Frame();
        }
    }

    [Fact]
    public void KeysStepTheLeverOneDetentAtATime()
    {
        using var sim = new SimHarness();
        Assert.True(sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3048 }, Math.PI / 2, TrimSpeed.Kcas(250)).Converged);
        var player = new Player(sim);
        var seen = new List<double>();
        for (int i = 0; i < 4; i++)
        {
            player.Press(Keys.B);
            seen.Add(sim["controls.speedbrake.lever"]);
        }
        for (int i = 0; i < 4; i++)
        {
            player.Press(Keys.LeftShift, Keys.B);
            seen.Add(sim["controls.speedbrake.lever"]);
        }
        output.WriteLine("lever after B ×4 then Shift+B ×4: " + string.Join(", ", seen));
        Assert.Equal(new[] { -1.0, 1.0, 1.2, 1.2, 1.0, -1.0, 0.0, 0.0 }, seen);
    }

    /// <summary>
    /// 250 KIAS / 10 000 ft, pilot holding altitude. Idle thrust (F1) then the speedbrake to FLIGHT DETENT (B, B): the
    /// speed bleeds about twice as fast as idle alone (FCTM); with the thrust left alone it still falls, slowly.
    /// </summary>
    [Theory]
    [InlineData(true, true, 1.15)]    // idle + speedbrake: ≈ 1.3 kt/s while the engines spool down (1.6 once at idle)
    [InlineData(true, false, 0.6)]    // idle, clean: ≈ 0.75 kt/s
    [InlineData(false, true, 0.35)]   // thrust left where it was + speedbrake: ≈ 0.5 kt/s
    public void SpeedbrakeSlowsTheAircraftThroughThePlayerControls(bool idle, bool speedbrake, double minDecel)
    {
        using var sim = new SimHarness();
        Assert.True(sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 3048 }, Math.PI / 2, TrimSpeed.Kcas(250)).Converged);
        var player = new Player(sim);
        if (idle)
            player.Press(Keys.F1);
        if (speedbrake)
        {
            player.Press(Keys.B);
            player.Press(Keys.B);
        }
        double ias0 = sim["airdata.ias_kt"];
        double buffet = 0;
        for (int i = 0; i < 60 * 20; i++)
        {
            player.Frame();
            buffet = Math.Max(buffet, sim["aero.speedbrake.buffet"]);
        }
        double decel = (ias0 - sim["airdata.ias_kt"]) / 20;
        output.WriteLine($"idle {idle}, speedbrake {speedbrake}: lever {sim["controls.speedbrake.lever"]:0.0}, panels {sim["surfaces.speedbrake.deg"]:0.0}°, " +
                         $"{decel:0.00} kt/s over 20 s, buffet {buffet:0.00}, pitch {sim["attitude.pitch_deg"]:0.0}°");
        Assert.True(decel >= minDecel, $"{decel:0.00} kt/s");
        if (speedbrake)
        {
            Assert.Equal(24.5, sim["surfaces.speedbrake.deg"], 1);
            Assert.True(buffet > 0.05, "the spoiler wake is felt");
        }
    }
}
