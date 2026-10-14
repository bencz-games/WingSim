using Microsoft.Xna.Framework.Input;
using WingSim.Engine.Graphics.Post;
using WingSim.Engine.Input;
using WingSim.Engine.Input.Bindings;
using WingSim.Engine.Settings;
using WingSim.Packages;
using WingSim.Sdk.Variables;
using WingSim.Simulation;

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
        // Shift+PageUp/PageDown step the thrust lever detents (TO/GA and idle on a lever without detents, as before).
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.PageUp, KeyModifiers.Shift), d.Of(InputAction.ThrottleDetentUp));
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.E), d.Of(InputAction.EngineSelect));
        Assert.Contains(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.D2), d.Of(InputAction.EngineSelect2));
        // Every action of the old fixed layout has a key (the per-lever ones are for quadrant buttons); no two actions
        // share a chord, except the engine-select chord's second keys, which only act after E.
        var seen = new Dictionary<(InputBinding, bool), InputAction>();
        foreach (var action in InputActions.Values)
        {
            if (!InputActions.UnboundByDefault(action))
                Assert.NotEmpty(d.Of(action));
            foreach (var b in d.Of(action))
            {
                var key = (b, InputActions.IsChordSecond(action));
                Assert.True(seen.TryAdd(key, action), $"{b} bound to {seen.GetValueOrDefault(key)} and {action}");
            }
        }
        Assert.Empty(d.Conflicts(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.D1), InputAction.EngineSelect1));
        Assert.Contains(InputAction.FlapsRetractStep, d.Conflicts(InputBinding.OfKey(Microsoft.Xna.Framework.Input.Keys.D1), InputAction.GearToggle));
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

    // ---- Per-lever thrust input (research 14 A1 §2, §7) -----------------------------------------------------------------

    /// <summary>A 60 Hz scripted cockpit: a bus with the standard levers of <paramref name="engines"/> engines and the input.</summary>
    private sealed class Quadrant
    {
        public const double Dt = 1.0 / 60;
        private readonly double[] _axes = new double[8];

        public Quadrant(int engines, ThrustLeverSection? levers = null)
        {
            Bus = new VariableBus();
            foreach (var name in new[] { "controls.pitch", "controls.roll", "controls.yaw" })
                Bus.Register(name, "ratio");
            Bus.Register("controls.flaps.lever", "detent");
            Bus.Register(AircraftInstance.EngineSelectVariable, "mask");
            for (int n = 1; n <= engines; n++)
            {
                Bus.Register($"controls.throttle.{n}", "ratio");
                Bus.Register($"controls.reverser.{n}", "ratio");
            }
            var manifest = new PackageManifest { Cockpit = new CockpitSection { Engines = engines, ThrustLevers = levers } };
            Cockpit = CockpitLayout.Create(manifest, Bus);
            Input = new FlightInput(Bus, Cockpit);
            Frame = new InputFrame(InputBindings.Defaults());
            Array.Fill(_axes, -1.0); // every lever axis at its rest (unipolar 0); the common throttle axis is inverted
            _axes[2] = 1.0;
            Frames(1); // the device connects: its first reading is where the axes rest
        }

        public VariableBus Bus { get; }
        public CockpitLayout Cockpit { get; }
        public FlightInput Input { get; }
        public InputFrame Frame { get; }
        public InputBindings Bindings => Frame.Bindings;

        public double Lever(int n) => Bus[$"controls.throttle.{n}"];
        public double Reverser(int n) => Bus[$"controls.reverser.{n}"];

        /// <summary>Raw device axis (−1…1) of the scripted joystick.</summary>
        public void SetAxis(int index, double raw) => _axes[index] = raw;

        /// <summary><paramref name="frames"/> frames with <paramref name="keys"/> held.</summary>
        public void Frames(int frames, params Keys[] keys)
        {
            for (int i = 0; i < frames; i++)
            {
                Frame.UpdateScripted(new KeyboardState(keys), _axes);
                Input.Update(Frame, Dt);
            }
        }

        /// <summary>Taps a key (one frame down, one up).</summary>
        public void Tap(params Keys[] keys)
        {
            Frames(1, keys);
            Frames(1);
        }
    }

    /// <summary>
    /// E, then 2 selects lever 2 only: Page Up held for 1 s moves lever 2 by the keyboard rate (0.35) and leaves lever 1;
    /// the digit is taken by the selection, not by the flaps. E, E selects all again. Allocation free.
    /// </summary>
    [Fact]
    public void EngineSelectMovesOnlySelectedLevers()
    {
        var q = new Quadrant(2);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.E);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.D2);
        Assert.Equal(2, q.Bus[AircraftInstance.EngineSelectVariable]);
        Assert.Equal(0, q.Bus["controls.flaps.lever"]);              // 2 is not "flaps extend" right after E
        q.Frames(60, Microsoft.Xna.Framework.Input.Keys.PageUp);
        Assert.Equal(0.35, q.Lever(2), 1e-9);
        Assert.Equal(0.0, q.Lever(1));

        // A second later the digits are flap keys again; E, E selects every lever.
        q.Frames(70);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.D2);
        Assert.Equal(1, q.Bus["controls.flaps.lever"]);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.E);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.E);
        Assert.Equal(0, q.Bus[AircraftInstance.EngineSelectVariable]);
        q.Frames(60, Microsoft.Xna.Framework.Input.Keys.PageUp);
        Assert.Equal(0.70, q.Lever(2), 1e-9);
        Assert.Equal(0.35, q.Lever(1), 1e-9);

        // Four engines: E, 1, 3 selects levers 1 and 3.
        var quad = new Quadrant(4);
        quad.Tap(Microsoft.Xna.Framework.Input.Keys.E);
        quad.Tap(Microsoft.Xna.Framework.Input.Keys.D1);
        quad.Tap(Microsoft.Xna.Framework.Input.Keys.D3);
        Assert.Equal(0b0101, quad.Bus[AircraftInstance.EngineSelectVariable]);
        quad.Frames(30, Microsoft.Xna.Framework.Input.Keys.PageUp);
        Assert.Equal(0.175, quad.Lever(1), 1e-9);
        Assert.Equal(0.0, quad.Lever(2));
        Assert.Equal(0.175, quad.Lever(3), 1e-9);
        Assert.Equal(0.0, quad.Lever(4));

        Keys[] held = [Microsoft.Xna.Framework.Input.Keys.PageDown];
        long bytes = AllocationAssert.SteadyState(() => q.Frames(120, held));
        Assert.Equal(0, bytes);
    }

    /// <summary>A per-lever axis moves only its lever; the common axis moves the selected levers; the last moved wins.</summary>
    [Fact]
    public void PerLeverAxesOverrideTheCommonAxis()
    {
        var q = new Quadrant(2);
        q.Bindings.Axis(FlightAxis.Throttle1).Axis = 4;
        q.Bindings.Axis(FlightAxis.Throttle2).Axis = 5;
        q.Frames(2);
        Assert.Equal(0.0, q.Lever(1));                                // resting axes do not take the levers
        q.SetAxis(5, 0.0);                                            // lever 2 axis to mid travel
        q.Frames(2);
        Assert.Equal(0.5, q.Lever(2), 1e-12);
        Assert.Equal(0.0, q.Lever(1));

        q.SetAxis(2, -0.6);                                           // common axis (inverted) to 80 %: every lever
        q.Frames(2);
        Assert.Equal(0.8, q.Lever(1), 1e-12);
        Assert.Equal(0.8, q.Lever(2), 1e-12);

        q.SetAxis(5, 0.2);                                            // lever 2's own axis takes it back
        q.Frames(2);
        Assert.Equal(0.6, q.Lever(2), 1e-12);
        Assert.Equal(0.8, q.Lever(1), 1e-12);

        q.Tap(Microsoft.Xna.Framework.Input.Keys.E);                 // only lever 1 selected: the common axis moves only it
        q.Tap(Microsoft.Xna.Framework.Input.Keys.D1);
        q.SetAxis(2, 0.0);
        q.Frames(2);
        Assert.Equal(0.5, q.Lever(1), 1e-12);
        Assert.Equal(0.6, q.Lever(2), 1e-12);
    }

    private static ThrustLeverSection A320Quadrant() => new()
    {
        TlaRange = [0, 45],
        ReverseTlaRange = [0, -20],
        Detents = [new() { Name = "IDLE", At = 0 }, new() { Name = "CL", At = 0.556 }, new() { Name = "FLX/MCT", At = 0.778 }, new() { Name = "TOGA", At = 1.0 }],
        DetentCapture = 0.02,
        Autothrottle = "fixed",
    };

    /// <summary>
    /// Detents from the package: an uncalibrated axis 1 % short of CL lands exactly on CL; a calibrated axis maps its
    /// recorded positions onto the detents with a monotonic piecewise-linear curve; the keys step detent to detent and a
    /// lever released inside a capture zone drops into it.
    /// </summary>
    [Fact]
    public void DetentCaptureAndCalibration()
    {
        var q = new Quadrant(2, A320Quadrant());
        Assert.True(q.Cockpit.ThrustLevers.AutothrottleFixed);
        q.Bindings.Axis(FlightAxis.Throttle1).Axis = 4;
        q.SetAxis(4, 2 * 0.546 - 1);                                  // processed 0.546: 1 % of the range below CL
        q.Frames(2);
        Assert.Equal(0.556, q.Lever(1));

        // Calibrated: the user put the physical lever in each detent and the raw (processed) values were recorded.
        var axis = q.Bindings.Axis(FlightAxis.Throttle1);
        axis.DetentNames = ["IDLE", "CL", "FLX/MCT", "TOGA"];
        axis.DetentPositions = [0.02, 0.45, 0.70, 0.98];
        Assert.True(q.Cockpit.ThrustLevers.CalibrationFits(axis.DetentNames, axis.DetentPositions));
        q.SetAxis(4, 2 * 0.45 - 1);
        q.Frames(2);
        Assert.Equal(0.556, q.Lever(1), 1e-12);
        q.SetAxis(4, 2 * 0.575 - 1);                                  // half-way between CL and FLX/MCT
        q.Frames(2);
        Assert.Equal(0.667, q.Lever(1), 1e-9);
        double previous = -1;
        for (double u = 0; u <= 1.0001; u += 0.01)
        {
            double mapped = q.Cockpit.ThrustLevers.MapCalibrated(u, axis.DetentPositions);
            Assert.True(mapped >= previous, $"calibration not monotonic at {u}");
            previous = mapped;
        }
        Assert.False(q.Cockpit.ThrustLevers.CalibrationFits(axis.DetentNames, [0.02, 0.5, 0.45, 0.98]));
        Assert.False(q.Cockpit.ThrustLevers.CalibrationFits(["IDLE", "CL", "MCT", "TOGA"], axis.DetentPositions));

        // Keyboard on lever 2 (E, 2): Shift+Page Up steps IDLE → CL → FLX/MCT → TOGA; Shift+Page Down back.
        q.Tap(Microsoft.Xna.Framework.Input.Keys.E);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.D2);
        double[] up = new double[4];
        for (int i = 0; i < 4; i++)
        {
            q.Tap(Microsoft.Xna.Framework.Input.Keys.LeftShift, Microsoft.Xna.Framework.Input.Keys.PageUp);
            up[i] = q.Lever(2);
        }
        Assert.Equal([0.556, 0.778, 1.0, 1.0], up);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.LeftShift, Microsoft.Xna.Framework.Input.Keys.PageDown);
        q.Tap(Microsoft.Xna.Framework.Input.Keys.LeftShift, Microsoft.Xna.Framework.Input.Keys.PageDown);
        Assert.Equal(0.556, q.Lever(2));
        // Page Down for 0.05 s leaves the lever 0.0175 below CL, inside the capture zone: released, it drops back into CL.
        // For 0.1 s (0.035 below) it stays where it was left.
        q.Frames(3, Microsoft.Xna.Framework.Input.Keys.PageDown);
        q.Frames(1);
        Assert.Equal(0.556, q.Lever(2));
        q.Frames(6, Microsoft.Xna.Framework.Input.Keys.PageDown);
        q.Frames(1);
        Assert.Equal(0.521, q.Lever(2), 1e-9);
    }

    /// <summary>The reverse interlock: no reverse off forward idle, and the forward lever stays at idle while reverse is out.</summary>
    [Fact]
    public void ReverseNeedsIdle()
    {
        var q = new Quadrant(2);
        q.Bus["controls.throttle.1"] = 0.2;
        q.Bus["controls.throttle.2"] = 0.2;
        q.Frames(60, Microsoft.Xna.Framework.Input.Keys.F2);
        Assert.Equal(0.0, q.Reverser(1));
        Assert.Equal(0.0, q.Reverser(2));

        q.Tap(Microsoft.Xna.Framework.Input.Keys.F1);                 // idle
        q.Frames(30, Microsoft.Xna.Framework.Input.Keys.F2);          // the reverse lever comes up at 1/s
        Assert.Equal(0.5, q.Reverser(1), 1e-9);
        q.Frames(30, Microsoft.Xna.Framework.Input.Keys.F2, Microsoft.Xna.Framework.Input.Keys.PageUp);
        Assert.Equal(1.0, q.Reverser(2), 1e-9);
        Assert.Equal(0.0, q.Lever(1));                                // forward thrust locked out while in reverse
        q.Frames(15);                                                 // released: stowed at 2/s
        Assert.Equal(0.5, q.Reverser(1), 1e-9);
        q.Frames(15);
        Assert.Equal(0.0, q.Reverser(1), 1e-12);

        // Per-engine reverse: Reverse2 (a quadrant button) on lever 2 only.
        q.Bindings.Set(InputAction.Reverse2, [InputBinding.OfButton(0)]);
        for (int i = 0; i < 60; i++)
        {
            q.Frame.UpdateScripted(new KeyboardState(), new double[] { 0, 0, 1, 0, -1, -1 }, [true]);
            q.Input.Update(q.Frame, Quadrant.Dt);
        }
        Assert.Equal(1.0, q.Reverser(2), 1e-9);
        Assert.Equal(0.0, q.Reverser(1));
    }

    /// <summary>
    /// The owner's experiment (doc 10 §2.1), headless through the real input path: the 737 parked with its engines at
    /// idle, the keys E, 2, then Page Up held for 2 s at 60 frames per second (four 240 Hz steps a frame). Only thrust
    /// lever 2 moves; engine 2 spools up while engine 1 stays at ground idle.
    /// </summary>
    [Fact]
    public void HeadlessKeyboardRunAdvancesLeverTwoOnly()
    {
        using var sim = new SimHarness();
        sim.Aircraft.PlaceOnGround(sim.Origin, Math.PI / 2);
        sim["controls.parking_brake"] = 1;
        var bus = sim.Aircraft.Instance.Variables;
        var input = new FlightInput(bus, CockpitLayout.Create(sim.Aircraft.Package.Manifest, bus));
        var frame = new InputFrame(InputBindings.Defaults());
        void Frames(double seconds, params Keys[] keys)
        {
            for (int i = 0; i < (int)Math.Round(seconds * 60); i++)
            {
                frame.Update(new KeyboardState(keys), -1);
                input.Update(frame, 1.0 / 60);
                sim.Run(1.0 / 60);
            }
        }
        double flaps = sim["controls.flaps.lever"];
        Frames(0.1);
        Frames(1.0 / 60, Microsoft.Xna.Framework.Input.Keys.E);
        Frames(0.1);
        Frames(1.0 / 60, Microsoft.Xna.Framework.Input.Keys.D2);
        Frames(2.0, Microsoft.Xna.Framework.Input.Keys.PageUp);
        Assert.Equal(0.0, sim["controls.throttle.1"]);
        Assert.Equal(0.7, sim["controls.throttle.2"], 1e-9);
        Assert.Equal(flaps, sim["controls.flaps.lever"]);                // the digit selected the engine, not a flap detent
        Frames(10);
        double n1Right = sim["engines.2.n1_pct"];
        Assert.InRange(sim["engines.1.n1_pct"], 20, 23);                 // ground idle
        Assert.True(n1Right > 70, $"engine 2 N1 {n1Right:0.0} %");
        Assert.True(sim["engines.2.thrust_n"] > 4 * sim["engines.1.thrust_n"]);
    }
}
