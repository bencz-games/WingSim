using Microsoft.Xna.Framework.Input;

namespace WingSim.Engine.Input.Bindings;

/// <summary>
/// The user's key, button and axis assignments. <see cref="Defaults"/> reproduces the keyboard layout the
/// simulator always had (MSFS/X-Plane conventions, every F-key action with a plain-key twin for laptops).
/// Lookups during flight go through the arrays built by <see cref="Compile"/>, never through the dictionaries.
/// </summary>
public sealed class InputBindings
{
    private readonly InputBinding[][] _actions;
    private readonly AxisBinding[] _axes;

    private InputBindings(InputBinding[][] actions, AxisBinding[] axes)
    {
        _actions = actions;
        _axes = axes;
    }

    /// <summary>Bindings of an action (empty = unbound).</summary>
    public IReadOnlyList<InputBinding> Of(InputAction action) => _actions[(int)action];

    /// <summary>Hot-path view of an action's bindings.</summary>
    internal InputBinding[] Raw(InputAction action) => _actions[(int)action];

    /// <summary>Response of an analogue axis.</summary>
    public AxisBinding Axis(FlightAxis axis) => _axes[(int)axis];

    /// <summary>Replaces the bindings of an action.</summary>
    public void Set(InputAction action, IEnumerable<InputBinding> bindings) => _actions[(int)action] = [.. bindings.Distinct()];

    /// <summary>Replaces an axis response.</summary>
    public void SetAxis(FlightAxis axis, AxisBinding binding) => _axes[(int)axis] = binding ?? throw new ArgumentNullException(nameof(binding));

    /// <summary>Actions other than <paramref name="except"/> that already use <paramref name="binding"/> (conflict warning).</summary>
    public List<InputAction> Conflicts(InputBinding binding, InputAction except)
    {
        var list = new List<InputAction>();
        bool second = InputActions.IsChordSecond(except);
        foreach (var action in InputActions.Values)
        {
            // The engine-select chord's second keys only act after its first key: they conflict among themselves only.
            if (action != except && InputActions.IsChordSecond(action) == second && Array.IndexOf(_actions[(int)action], binding) >= 0)
                list.Add(action);
        }
        return list;
    }

    public InputBindings Clone() => new(_actions.Select(a => (InputBinding[])a.Clone()).ToArray(), _axes.Select(a => a.Clone()).ToArray());

    /// <summary>The factory layout (the keys documented in docs/AIRCRAFT_PACKAGES.md and the in-game help).</summary>
    public static InputBindings Defaults()
    {
        var a = new InputBinding[InputActions.Count][];
        for (int i = 0; i < a.Length; i++)
            a[i] = [];
        void K(InputAction action, params InputBinding[] b) => a[(int)action] = b;
        static InputBinding Key(Keys k, KeyModifiers m = KeyModifiers.None) => InputBinding.OfKey(k, m);
        const KeyModifiers shift = KeyModifiers.Shift, ctrl = KeyModifiers.Ctrl;

        K(InputAction.PitchDown, Key(Keys.Up));
        K(InputAction.PitchUp, Key(Keys.Down));
        K(InputAction.PitchCentre, Key(Keys.Delete), Key(Keys.NumPad5));
        K(InputAction.RollLeft, Key(Keys.Left));
        K(InputAction.RollRight, Key(Keys.Right));
        K(InputAction.YawLeft, Key(Keys.Z));
        K(InputAction.YawRight, Key(Keys.X));
        K(InputAction.TillerLeft, Key(Keys.OemOpenBrackets));
        K(InputAction.TillerRight, Key(Keys.OemCloseBrackets));
        K(InputAction.ThrottleIncrease, Key(Keys.PageUp), Key(Keys.OemPlus), Key(Keys.Add));
        K(InputAction.ThrottleDecrease, Key(Keys.PageDown), Key(Keys.OemMinus), Key(Keys.Subtract));
        K(InputAction.ThrottleIdle, Key(Keys.F1), Key(Keys.Back));
        K(InputAction.ThrottleToga, Key(Keys.F4));
        // Shift+PageUp/PageDown step through the package's thrust lever detents; without detents they are TO/GA and idle.
        K(InputAction.ThrottleDetentUp, Key(Keys.PageUp, shift));
        K(InputAction.ThrottleDetentDown, Key(Keys.PageDown, shift));
        K(InputAction.Reverse, Key(Keys.F2));
        // Engine selection like MSFS/X-Plane: E, then 1..4 within a second (more digits add engines), E again for all.
        K(InputAction.EngineSelect, Key(Keys.E));
        K(InputAction.EngineSelect1, Key(Keys.D1));
        K(InputAction.EngineSelect2, Key(Keys.D2));
        K(InputAction.EngineSelect3, Key(Keys.D3));
        K(InputAction.EngineSelect4, Key(Keys.D4));
        K(InputAction.EngineSelectAll, Key(Keys.E));
        K(InputAction.FlapsUp, Key(Keys.F5));
        K(InputAction.FlapsRetractStep, Key(Keys.F6), Key(Keys.D1));
        K(InputAction.FlapsExtendStep, Key(Keys.F7), Key(Keys.D2));
        K(InputAction.FlapsFull, Key(Keys.F8));
        K(InputAction.GearToggle, Key(Keys.G));
        // B on every layout (MonoGame does not expose the ABNT2 "/" key), "/" on US layouts.
        K(InputAction.Speedbrake, Key(Keys.B), Key(Keys.OemQuestion));
        K(InputAction.SpeedbrakeArm, Key(Keys.B, shift), Key(Keys.OemQuestion, shift));
        K(InputAction.Brakes, Key(Keys.OemPeriod));
        K(InputAction.ParkingBrake, Key(Keys.OemPeriod, ctrl));
        K(InputAction.TrimNoseDown, Key(Keys.Home));
        K(InputAction.TrimNoseUp, Key(Keys.End));
        K(InputAction.RudderTrimLeft, Key(Keys.Z, ctrl));
        K(InputAction.RudderTrimRight, Key(Keys.X, ctrl));
        K(InputAction.RudderTrimCentre, Key(Keys.C, ctrl));

        K(InputAction.LandingLights, Key(Keys.L));
        K(InputAction.AllExteriorLights, Key(Keys.L, shift));
        K(InputAction.NavLights, Key(Keys.N));
        K(InputAction.StrobeLights, Key(Keys.N, shift));
        K(InputAction.BeaconLight, Key(Keys.K));
        K(InputAction.TaxiLight, Key(Keys.J));
        K(InputAction.TurnoffLights, Key(Keys.U));
        K(InputAction.LogoLights, Key(Keys.O));
        K(InputAction.WingLights, Key(Keys.I));

        K(InputAction.Menu, Key(Keys.Escape));
        K(InputAction.Pause, Key(Keys.P));
        K(InputAction.DebugOverlay, Key(Keys.H));
        K(InputAction.NextCamera, Key(Keys.C));
        K(InputAction.ResetRunway, Key(Keys.R));
        K(InputAction.ResetApproach, Key(Keys.R, shift));
        K(InputAction.TimeForward, Key(Keys.T));
        K(InputAction.TimeBack, Key(Keys.T, shift));
        K(InputAction.Screenshot, Key(Keys.F12));
        K(InputAction.AirportLights, Key(Keys.L, ctrl));
        K(InputAction.CycleAntiAliasing, Key(Keys.F3));
        K(InputAction.ToggleVSync, Key(Keys.F11));
        K(InputAction.ExposureDebug, Key(Keys.F9));
        K(InputAction.CycleTonemapper, Key(Keys.F10));

        var axes = new AxisBinding[Enum.GetValues<FlightAxis>().Length];
        for (int i = 0; i < axes.Length; i++)
            axes[i] = new AxisBinding();
        // A desktop stick has ~5 cm of throw against ~30 cm of a real column: expo 0.5 on pitch and roll.
        axes[(int)FlightAxis.Roll] = new AxisBinding { Axis = 0, Deadzone = 0.04, Expo = 0.5 };
        axes[(int)FlightAxis.Pitch] = new AxisBinding { Axis = 1, Invert = true, Deadzone = 0.04, Expo = 0.5 };
        axes[(int)FlightAxis.Throttle] = new AxisBinding { Axis = 2, Invert = true };
        axes[(int)FlightAxis.Yaw] = new AxisBinding { Axis = 3, Deadzone = 0.04 };
        // Per-lever quadrant axes (Throttle1..4, Reverser1..4) are unbound until the user maps a quadrant.
        return new InputBindings(a, axes);
    }

    /// <summary>Persisted form: action name → binding texts, axis name → response.</summary>
    public InputBindingsDocument ToDocument()
    {
        var doc = new InputBindingsDocument();
        foreach (var action in InputActions.Values)
            doc.Keys[action.ToString()] = [.. _actions[(int)action].Select(b => b.ToString())];
        foreach (var axis in Enum.GetValues<FlightAxis>())
            doc.Axes[axis.ToString()] = _axes[(int)axis].Clone();
        return doc;
    }

    /// <summary>
    /// Bindings from a persisted document over the defaults: actions or axes the document lacks (new in this
    /// version) keep their default; unknown names and unparsable bindings are reported and ignored.
    /// </summary>
    public static InputBindings Compile(InputBindingsDocument? doc, Action<string>? log = null)
    {
        var result = Defaults();
        if (doc is null)
            return result;
        foreach (var (name, texts) in doc.Keys)
        {
            if (!Enum.TryParse(name, out InputAction action) || !Enum.IsDefined(action))
            {
                log?.Invoke($"Unknown input action '{name}' ignored.");
                continue;
            }
            var list = new List<InputBinding>();
            foreach (string text in texts ?? [])
            {
                try
                {
                    list.Add(InputBinding.Parse(text));
                }
                catch (FormatException ex)
                {
                    log?.Invoke(ex.Message);
                }
            }
            result.Set(action, list);
        }
        foreach (var (name, binding) in doc.Axes)
        {
            if (binding is not null && Enum.TryParse(name, out FlightAxis axis) && Enum.IsDefined(axis))
                result.SetAxis(axis, binding.Clone());
            else
                log?.Invoke($"Unknown axis '{name}' ignored.");
        }
        return result;
    }
}

/// <summary>JSON shape of <see cref="InputBindings"/> inside settings.json.</summary>
public sealed class InputBindingsDocument
{
    public Dictionary<string, string[]> Keys { get; set; } = [];
    public Dictionary<string, AxisBinding> Axes { get; set; } = [];
}
