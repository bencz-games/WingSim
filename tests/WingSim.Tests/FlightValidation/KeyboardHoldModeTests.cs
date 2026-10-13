using Microsoft.Xna.Framework.Input;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Input;
using WingSim.Engine.Settings;
using WingSim.FlightDynamics.Initialization;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// Keyboard pitch defaults to "hold": a hand on the yoke. The spring-centred mode let go of the yoke at every key
/// release, so the nose dropped back by the angle of attack gained (four owner reports of a "whip"; traced through
/// the real input path: a 4 s pull at 250 KCAS / 5 000 ft gave −6.5°/s and 0.6 g on release, all of it the AoA decay).
/// In hold mode a tap nudges the held force by 2 %, a key held past 0.3 s moves it at 20 %/s, released keys leave it,
/// and Delete relaxes it to neutral over ≈ 1–2 s.
/// </summary>
public sealed class KeyboardHoldModeTests
{
    private sealed class Keyboard
    {
        private readonly InputFrame _frame = new(InputBindings.Defaults());
        public FlightInput Input { get; }
        public SimHarness Sim { get; }

        public Keyboard(SimHarness sim)
        {
            Sim = sim;
            var bus = sim.Aircraft.Instance.Variables;
            Input = new FlightInput(bus, CockpitLayout.Create(sim.Aircraft.Package.Manifest, bus));
        }

        public double Column => Sim["controls.pitch"];

        public void Frames(int n, params Keys[] keys)
        {
            for (int i = 0; i < n; i++)
            {
                _frame.Update(new KeyboardState(keys), -1);
                Input.Update(_frame, 1.0 / 60);
            }
        }
    }

    [Fact]
    public void HoldIsTheDefaultAndTapsAreFine()
    {
        using var sim = new SimHarness();
        var k = new Keyboard(sim);
        Assert.Equal(KeyboardPitchMode.Hold, k.Input.PitchMode);
        Assert.Equal(KeyboardPitchMode.Hold, new UserSettings().Controls.KeyboardPitch);

        k.Frames(3, Keys.Down);   // a tap (50 ms)
        k.Frames(30);
        Assert.Equal(0.02, k.Column, 6);
        k.Frames(3, Keys.Down);
        k.Frames(3, Keys.Down);
        k.Frames(1);
        Assert.Equal(0.04, k.Column, 6);   // two more taps... the second without a release in between is one press
        k.Frames(60, Keys.Down);           // held 1 s: 2 % + 0.7 s × 20 %/s
        Assert.InRange(k.Column, 0.04 + 0.02 + 0.13, 0.04 + 0.02 + 0.15);
        double held = k.Column;
        k.Frames(120);
        Assert.Equal(held, k.Column, 6);   // released keys leave the column where it is
        k.Frames(1, Keys.Delete);
        k.Frames(11);
        Assert.InRange(k.Column, held - 0.11, held - 0.09);   // relaxing at 50 %/s
        k.Frames(60);
        Assert.Equal(0.0, k.Column, 6);
    }

    [Fact]
    public void ReleasingTheKeysInHoldModeDoesNotDropTheNose()
    {
        using var sim = new SimHarness();
        sim["controls.column_feel"] = 1;
        var trim = sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = 1524 }, Math.PI / 2, TrimSpeed.Kcas(250));
        Assert.True(trim.Converged);
        var k = new Keyboard(sim);
        double theta0 = sim["attitude.pitch_deg"];
        double qMin = double.MaxValue, thetaRelease = 0, thetaMin = double.MaxValue;
        for (int i = 0; i < 60 * 8; i++)
        {
            bool down = i < 120;   // 2 s pull, then keys released
            k.Frames(1, down ? [Keys.Down] : []);
            sim.Run(1.0 / 60);
            if (down)
            {
                thetaRelease = sim["attitude.pitch_deg"];
                continue;
            }
            qMin = Math.Min(qMin, sim["motion.q_dps"]);
            if (i < 120 + 300)
                thetaMin = Math.Min(thetaMin, sim["attitude.pitch_deg"]);
        }
        Assert.True(thetaRelease > theta0 + 0.5, "the pull raised the nose");
        Assert.True(qMin > -0.5, $"no nose-down rate after the release (min q {qMin:0.00}°/s)");
        Assert.True(thetaMin >= thetaRelease - 0.2, "the attitude holds");
    }

    [Theory]
    [InlineData("{ \"controls\": { \"keyboardPitch\": \"spring\" } }", KeyboardPitchMode.Hold)]
    [InlineData("{ \"version\": 1, \"controls\": { \"keyboardPitch\": \"spring\" } }", KeyboardPitchMode.Hold)]
    [InlineData("{ \"version\": 2, \"controls\": { \"keyboardPitch\": \"spring\" } }", KeyboardPitchMode.Spring)]
    [InlineData("{ }", KeyboardPitchMode.Hold)]
    public void OldSettingsMigrateOnceToHold(string json, KeyboardPitchMode expected)
    {
        var s = UserSettings.Parse(json);
        Assert.Equal(expected, s.Controls.KeyboardPitch);
        // Saved as the current version: a user who then chooses spring again keeps it.
        s.Controls.KeyboardPitch = KeyboardPitchMode.Spring;
        var back = UserSettings.Parse(s.ToJson());
        Assert.Equal(UserSettings.CurrentVersion, back.Version);
        Assert.Equal(KeyboardPitchMode.Spring, back.Controls.KeyboardPitch);
    }
}
