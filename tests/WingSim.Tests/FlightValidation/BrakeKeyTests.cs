using Microsoft.Xna.Framework.Input;
using WingSim.Aircraft.FlightModel;
using WingSim.Engine.Input;
using WingSim.Engine.Input.Bindings;

namespace WingSim.Tests.FlightValidation;

/// <summary>
/// The keyboard brake (".") is a pedal pushed by a foot, not a switch: full pressure takes ≈ 1 s and letting go
/// ≈ 0.5 s. Stamping full brakes on right after touchdown with the nose still high slams the nose wheel down
/// (LandingDistanceTests.BrakingWithTheNoseStillHighDoesNotBreakTheNoseGear covers that worst case).
/// </summary>
public sealed class BrakeKeyTests
{
    [Fact]
    public void BrakeKeyPushesThePedalOverASecond()
    {
        using var sim = new SimHarness();
        var bus = sim.Aircraft.Instance.Variables;
        var input = new FlightInput(bus, CockpitLayout.Create(sim.Aircraft.Package.Manifest, bus));
        var frame = new InputFrame(InputBindings.Defaults());
        bus["controls.parking_brake"] = 1;
        const double dt = 1.0 / 60;

        void Frames(int n, params Keys[] keys)
        {
            for (int i = 0; i < n; i++)
            {
                frame.Update(new KeyboardState(keys), -1);
                input.Update(frame, dt);
            }
        }

        Frames(1, Keys.OemPeriod);
        Assert.Equal(0.0, bus["controls.parking_brake"]);   // pressing the pedals releases the parking brake at once
        Assert.InRange(bus["controls.brakes.left"], 0.0, 0.05);
        Frames(29, Keys.OemPeriod);
        Assert.InRange(bus["controls.brakes.left"], 0.45, 0.55);   // half a second: half the pedal
        Frames(30, Keys.OemPeriod);
        Assert.Equal(1.0, bus["controls.brakes.left"], 3);
        Assert.Equal(bus["controls.brakes.left"], bus["controls.brakes.right"]);
        Frames(15);
        Assert.InRange(bus["controls.brakes.left"], 0.45, 0.55);   // let up twice as fast
        Frames(15);
        Assert.Equal(0.0, bus["controls.brakes.left"], 3);
    }
}
