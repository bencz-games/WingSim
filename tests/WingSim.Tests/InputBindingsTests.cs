using Microsoft.Xna.Framework.Input;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Settings;

namespace WingSim.Tests;

/// <summary>
/// The binding system replaced the hard-coded keys of FlightInput: its defaults must be exactly the old layout,
/// chords must match their modifiers exactly, and the persisted form must round-trip and survive edits.
/// </summary>
public class InputBindingsTests
{
    private static KeyboardState Keys(params Keys[] keys) => new(keys);

    [Theory]
    [InlineData("Ctrl+OemPeriod", Microsoft.Xna.Framework.Input.Keys.OemPeriod, KeyModifiers.Ctrl, -1)]
    [InlineData("Shift+PageUp", Microsoft.Xna.Framework.Input.Keys.PageUp, KeyModifiers.Shift, -1)]
    [InlineData("ctrl+shift+l", Microsoft.Xna.Framework.Input.Keys.L, KeyModifiers.Ctrl | KeyModifiers.Shift, -1)]
    [InlineData("F12", Microsoft.Xna.Framework.Input.Keys.F12, KeyModifiers.None, -1)]
    [InlineData("Joy:7", Microsoft.Xna.Framework.Input.Keys.None, KeyModifiers.None, 7)]
    public void BindingsParseAndRoundTrip(string text, Keys key, KeyModifiers mods, int button)
    {
        var b = InputBinding.Parse(text);
        Assert.Equal(key, b.Key);
        Assert.Equal(mods, b.Modifiers);
        Assert.Equal(button, b.JoystickButton);
        Assert.Equal(b, InputBinding.Parse(b.ToString()));
    }

    [Theory]
    [InlineData("Hyper+L")]
    [InlineData("NoSuchKey")]
    [InlineData("Joy:-1")]
    public void BadBindingsAreRejected(string text) => Assert.Throws<FormatException>(() => InputBinding.Parse(text));

    [Fact]
    public void DefaultsAreTheHistoricKeyboardLayout()
    {
        var d = InputBindings.Defaults();
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.OemPeriod, KeyModifiers.Ctrl), d.Of(InputAction.ParkingBrake));
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.D2), d.Of(InputAction.FlapsExtendStep));
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.F7), d.Of(InputAction.FlapsExtendStep));
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.L, KeyModifiers.Shift), d.Of(InputAction.AllExteriorLights));
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.Escape), d.Of(InputAction.Menu));
        Assert.Equal(1, d.Axis(FlightAxis.Pitch).Axis);
        Assert.True(d.Axis(FlightAxis.Pitch).Invert);
        // Every action of the old fixed layout has a key; no two actions share a chord.
        var seen = new Dictionary<InputBinding, InputAction>();
        foreach (var action in InputActions.Values)
        {
            Assert.NotEmpty(d.Of(action));
            foreach (var b in d.Of(action))
                Assert.True(seen.TryAdd(b, action), $"{b} bound to {seen.GetValueOrDefault(b)} and {action}");
        }
    }

    [Fact]
    public void ChordsMatchModifiersExactly()
    {
        var frame = new InputFrame(InputBindings.Defaults());
        frame.Update(Keys(), -1);
        frame.Update(Keys(Microsoft.Xna.Framework.Input.Keys.L), -1);
        Assert.True(frame.Pressed(InputAction.LandingLights));
        Assert.False(frame.Pressed(InputAction.AllExteriorLights));

        frame.Update(Keys(), -1);
        frame.Update(Keys(Microsoft.Xna.Framework.Input.Keys.LeftShift, Microsoft.Xna.Framework.Input.Keys.L), -1);
        Assert.True(frame.Pressed(InputAction.AllExteriorLights));
        Assert.False(frame.Pressed(InputAction.LandingLights));

        // Held, not re-pressed.
        frame.Update(Keys(Microsoft.Xna.Framework.Input.Keys.LeftShift, Microsoft.Xna.Framework.Input.Keys.L), -1);
        Assert.False(frame.Pressed(InputAction.AllExteriorLights));
        Assert.True(frame.Down(InputAction.AllExteriorLights));

        // Ctrl+. is the parking brake, not the brakes.
        frame.Update(Keys(Microsoft.Xna.Framework.Input.Keys.RightControl, Microsoft.Xna.Framework.Input.Keys.OemPeriod), -1);
        Assert.True(frame.Pressed(InputAction.ParkingBrake));
        Assert.False(frame.Down(InputAction.Brakes));

        frame.Suppress();
        Assert.False(frame.Down(InputAction.ParkingBrake));
    }

    [Fact]
    public void AxisResponseHasDeadzoneExpoInversionAndUnipolarMapping()
    {
        var a = new AxisBinding { Axis = 0, Deadzone = 0.04, Expo = 0.5 };
        Assert.Equal(0, a.Apply(0.03, false));
        Assert.Equal(1, a.Apply(1, false), 1e-12);
        Assert.Equal(-1, a.Apply(-1, false), 1e-12);
        double half = (0.5 - 0.04) / 0.96;
        Assert.Equal(half * 0.5 + half * half * half * 0.5, a.Apply(0.5, false), 1e-12);

        var throttle = new AxisBinding { Axis = 2, Invert = true };
        Assert.Equal(1, throttle.Apply(-1, true), 1e-12);   // stick forward = full thrust
        Assert.Equal(0, throttle.Apply(1, true), 1e-12);
        Assert.Equal(0.5, throttle.Apply(0, true), 1e-12);
    }

    [Fact]
    public void PersistedBindingsOverlayTheDefaults()
    {
        var b = InputBindings.Defaults();
        b.Set(InputAction.GearToggle, [InputBinding.OfButton(3), InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.G, KeyModifiers.Ctrl)]);
        b.Axis(FlightAxis.Yaw).Expo = 0.3;
        var doc = b.ToDocument();
        doc.Keys.Remove(nameof(InputAction.Pause));          // e.g. an action added after the file was written
        doc.Keys["NoLongerExists"] = ["Q"];
        var logs = new List<string>();
        var back = InputBindings.Compile(doc, logs.Add);
        Assert.Equal(b.Of(InputAction.GearToggle), back.Of(InputAction.GearToggle));
        Assert.Equal(0.3, back.Axis(FlightAxis.Yaw).Expo);
        Assert.Equal(InputBindings.Defaults().Of(InputAction.Pause), back.Of(InputAction.Pause));
        Assert.Single(logs);
        Assert.Contains(InputAction.GearToggle, b.Conflicts(InputBinding.OfButton(3), InputAction.Pause));
    }

    [Fact]
    public void SettingsRoundTripThroughJson()
    {
        var s = new UserSettings();
        s.Graphics.CloudQuality = CloudQuality.Ultra;
        s.Graphics.RenderScale = 1.5f;
        s.Graphics.Upscaler = Upscaler.Fsr1;
        s.Units.Pressure = PressureUnit.InchesOfMercury;
        s.Controls.Bindings = InputBindings.Defaults().ToDocument();
        s.LastFlight.Airport = "XWSF";
        s.LastFlight.Payload["cabin"] = 9000;
        string json = s.ToJson();
        Assert.Contains("\"Ultra\"", json, StringComparison.Ordinal);
        var back = UserSettings.Parse(json);
        Assert.Equal(CloudQuality.Ultra, back.Graphics.CloudQuality);
        Assert.Equal(1.5f, back.Graphics.RenderScale);
        Assert.Equal(Upscaler.Fsr1, back.Graphics.Upscaler);
        Assert.Equal(PressureUnit.InchesOfMercury, back.Units.Pressure);
        Assert.Equal("XWSF", back.LastFlight.Airport);
        Assert.Equal(9000, back.LastFlight.Payload["cabin"]);
        Assert.Equal(InputBindings.Defaults().Of(InputAction.Brakes), InputBindings.Compile(back.Controls.Bindings).Of(InputAction.Brakes));
        // Unknown fields (a newer build) and out-of-range values are tolerated.
        var tolerant = UserSettings.Parse("{ \"graphics\": { \"renderScale\": 9, \"future\": 1 }, \"other\": {} }");
        Assert.Equal(2f, tolerant.Graphics.RenderScale);
    }

    [Fact]
    public void UnitsConvertBothWays()
    {
        var u = new UnitSystem(new UnitSettings { Speed = SpeedUnit.KilometresPerHour, Pressure = PressureUnit.InchesOfMercury, Temperature = TemperatureUnit.Fahrenheit });
        Assert.Equal(36, u.ToDisplay(Quantity.Speed, 10), 1e-9);
        Assert.Equal(29.92, u.ToDisplay(Quantity.Pressure, 1013.25), 0.005);
        Assert.Equal(212, u.ToDisplay(Quantity.Temperature, 100), 1e-9);
        foreach (var q in Enum.GetValues<Quantity>())
            Assert.Equal(123.4, u.FromDisplay(q, u.ToDisplay(q, 123.4)), 1e-9);
    }
}
