using System.Globalization;
using System.Text;
using Microsoft.Xna.Framework.Input;

namespace WingSim.Engine.Input.Bindings;

/// <summary>Modifier keys of a key chord (left and right keys are equivalent).</summary>
[Flags]
public enum KeyModifiers
{
    None = 0,
    Shift = 1,
    Ctrl = 2,
    Alt = 4,
}

/// <summary>
/// One trigger of an action: a key chord (key + exact modifiers) or a joystick button. Persisted as text:
/// <c>Ctrl+Shift+L</c>, <c>OemPeriod</c>, <c>Joy:3</c>.
/// </summary>
public readonly record struct InputBinding(Keys Key, KeyModifiers Modifiers, int JoystickButton = -1)
{
    /// <summary>True for a joystick-button binding.</summary>
    public bool IsJoystick => JoystickButton >= 0;

    public static InputBinding OfKey(Keys key, KeyModifiers modifiers = KeyModifiers.None) => new(key, modifiers);

    public static InputBinding OfButton(int button) => new(Keys.None, KeyModifiers.None, button);

    /// <summary>The modifier state of a keyboard.</summary>
    public static KeyModifiers ModifiersOf(in KeyboardState k)
    {
        var m = KeyModifiers.None;
        if (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift)) m |= KeyModifiers.Shift;
        if (k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl)) m |= KeyModifiers.Ctrl;
        if (k.IsKeyDown(Keys.LeftAlt) || k.IsKeyDown(Keys.RightAlt)) m |= KeyModifiers.Alt;
        return m;
    }

    /// <summary>Modifier keys never form a chord on their own.</summary>
    public static bool IsModifierKey(Keys key) => key is Keys.LeftShift or Keys.RightShift or Keys.LeftControl
        or Keys.RightControl or Keys.LeftAlt or Keys.RightAlt or Keys.LeftWindows or Keys.RightWindows;

    /// <summary>Parses the text form; throws <see cref="FormatException"/> on unknown keys.</summary>
    public static InputBinding Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string s = text.Trim();
        if (s.StartsWith("Joy:", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(s.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out int button) || button < 0)
                throw new FormatException($"Bad joystick button binding '{text}'.");
            return OfButton(button);
        }
        var mods = KeyModifiers.None;
        var parts = s.Split('+', StringSplitOptions.TrimEntries);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            mods |= parts[i].ToUpperInvariant() switch
            {
                "SHIFT" => KeyModifiers.Shift,
                "CTRL" or "CONTROL" => KeyModifiers.Ctrl,
                "ALT" => KeyModifiers.Alt,
                _ => throw new FormatException($"Unknown modifier '{parts[i]}' in '{text}'."),
            };
        }
        string keyName = parts[^1];
        if (keyName.Length == 0 && s.EndsWith('+'))
            keyName = "OemPlus";
        if (!Enum.TryParse(keyName, ignoreCase: true, out Keys key) || key == Keys.None || !Enum.IsDefined(key))
            throw new FormatException($"Unknown key '{keyName}' in '{text}'.");
        return OfKey(key, mods);
    }

    /// <summary>Persisted text form (round-trips through <see cref="Parse"/>).</summary>
    public override string ToString()
    {
        if (IsJoystick)
            return string.Create(CultureInfo.InvariantCulture, $"Joy:{JoystickButton}");
        var sb = new StringBuilder();
        if ((Modifiers & KeyModifiers.Ctrl) != 0) sb.Append("Ctrl+");
        if ((Modifiers & KeyModifiers.Alt) != 0) sb.Append("Alt+");
        if ((Modifiers & KeyModifiers.Shift) != 0) sb.Append("Shift+");
        return sb.Append(Key.ToString()).ToString();
    }

    /// <summary>Label for the binding editor and help texts (<c>Ctrl+.</c>, <c>Page Up</c>, <c>Button 4</c>).</summary>
    public string DisplayName
    {
        get
        {
            if (IsJoystick)
                return string.Create(CultureInfo.InvariantCulture, $"Button {JoystickButton + 1}");
            var sb = new StringBuilder();
            if ((Modifiers & KeyModifiers.Ctrl) != 0) sb.Append("Ctrl+");
            if ((Modifiers & KeyModifiers.Alt) != 0) sb.Append("Alt+");
            if ((Modifiers & KeyModifiers.Shift) != 0) sb.Append("Shift+");
            return sb.Append(KeyName(Key)).ToString();
        }
    }

    /// <summary>Short, keycap-style name of a key.</summary>
    public static string KeyName(Keys key) => key switch
    {
        >= Keys.D0 and <= Keys.D9 => ((char)('0' + (key - Keys.D0))).ToString(),
        >= Keys.NumPad0 and <= Keys.NumPad9 => "Num " + (char)('0' + (key - Keys.NumPad0)),
        Keys.OemPeriod => ".",
        Keys.OemComma => ",",
        Keys.OemPlus => "+",
        Keys.OemMinus => "−",
        Keys.Add => "Num +",
        Keys.Subtract => "Num −",
        Keys.Multiply => "Num *",
        Keys.Divide => "Num /",
        Keys.OemOpenBrackets => "[",
        Keys.OemCloseBrackets => "]",
        Keys.OemQuestion => "/",
        Keys.OemSemicolon => ";",
        Keys.OemQuotes => "'",
        Keys.OemTilde => "`",
        Keys.OemPipe => "\\",
        Keys.Back => "Backspace",
        Keys.PageUp => "Page Up",
        Keys.PageDown => "Page Down",
        Keys.Escape => "Esc",
        Keys.Up => "↑",
        Keys.Down => "↓",
        Keys.Left => "←",
        Keys.Right => "→",
        Keys.Space => "Space",
        Keys.Enter => "Enter",
        _ => key.ToString(),
    };
}

/// <summary>
/// Analogue flight-control axes a joystick axis can drive (persisted by name). <see cref="Throttle"/> moves the selected
/// thrust levers; <see cref="Throttle1"/>..<see cref="Throttle4"/> and <see cref="Reverser1"/>..<see cref="Reverser4"/>
/// are the separate levers of a quadrant (Airbus TCA, Boeing TQ).
/// </summary>
public enum FlightAxis
{
    Roll,
    Pitch,
    Yaw,
    Throttle,
    Tiller,
    BrakeLeft,
    BrakeRight,
    Throttle1,
    Throttle2,
    Throttle3,
    Throttle4,
    Reverser1,
    Reverser2,
    Reverser3,
    Reverser4,
}

/// <summary>Names and kinds of <see cref="FlightAxis"/>.</summary>
public static class FlightAxes
{
    /// <summary>Label for the settings page.</summary>
    public static string Label(FlightAxis axis) => axis switch
    {
        FlightAxis.Roll => "Roll (ailerons)",
        FlightAxis.Pitch => "Pitch (elevator)",
        FlightAxis.Yaw => "Yaw (rudder)",
        FlightAxis.Throttle => "Throttle (selected levers)",
        FlightAxis.Tiller => "Nose-wheel tiller",
        FlightAxis.BrakeLeft => "Left toe brake",
        FlightAxis.BrakeRight => "Right toe brake",
        FlightAxis.Throttle1 => "Thrust lever 1",
        FlightAxis.Throttle2 => "Thrust lever 2",
        FlightAxis.Throttle3 => "Thrust lever 3",
        FlightAxis.Throttle4 => "Thrust lever 4",
        FlightAxis.Reverser1 => "Reverse lever 1",
        FlightAxis.Reverser2 => "Reverse lever 2",
        FlightAxis.Reverser3 => "Reverse lever 3",
        FlightAxis.Reverser4 => "Reverse lever 4",
        _ => axis.ToString(),
    };

    /// <summary>A thrust lever axis (the common one or a per-lever one): it can carry a detent calibration.</summary>
    public static bool IsThrustLever(FlightAxis axis) => axis is FlightAxis.Throttle or (>= FlightAxis.Throttle1 and <= FlightAxis.Throttle4);

    /// <summary>The per-lever thrust axis of lever <paramref name="lever"/> (0-based).</summary>
    public static FlightAxis ThrottleOf(int lever) => FlightAxis.Throttle1 + lever;

    /// <summary>The per-lever reverse axis of lever <paramref name="lever"/> (0-based).</summary>
    public static FlightAxis ReverserOf(int lever) => FlightAxis.Reverser1 + lever;
}

/// <summary>
/// One analogue axis: which device axis drives it and its response. Bipolar axes (roll, pitch, yaw, tiller)
/// give −1…1 with a centre deadzone and an expo curve <c>x·(1−e) + x³·e</c> (fine control near centre, full
/// travel at the stops); unipolar axes (throttle, brakes) map the full travel to 0…1.
/// </summary>
public sealed class AxisBinding
{
    /// <summary>Device axis index, −1 = unbound.</summary>
    public int Axis { get; set; } = -1;

    public bool Invert { get; set; }

    /// <summary>Deadzone around the centre (bipolar) or the rest end (unipolar), fraction of travel 0–0.5.</summary>
    public double Deadzone { get; set; }

    /// <summary>Expo 0 (linear) … 1 (cubic).</summary>
    public double Expo { get; set; }

    /// <summary>Output scale 0.1–1 (limits authority, e.g. for a twitchy gamepad stick).</summary>
    public double Sensitivity { get; set; } = 1;

    /// <summary>
    /// Detent calibration of a thrust lever axis: the processed axis value (0..1, after inversion, deadzone and expo) the
    /// user recorded with the physical lever in each detent of <see cref="DetentNames"/>, in order. Null: uncalibrated
    /// (the axis maps linearly and the package's detent capture applies).
    /// </summary>
    public double[]? DetentPositions { get; set; }

    /// <summary>The detent names the calibration was recorded for (it applies only to packages with the same detents).</summary>
    public string[]? DetentNames { get; set; }

    public AxisBinding Clone()
    {
        var c = (AxisBinding)MemberwiseClone();
        c.DetentPositions = (double[]?)DetentPositions?.Clone();
        c.DetentNames = (string[]?)DetentNames?.Clone();
        return c;
    }

    /// <summary>Unipolar axes: throttles, reversers and brakes.</summary>
    public static bool IsUnipolar(FlightAxis axis) => axis is FlightAxis.Throttle or FlightAxis.BrakeLeft or FlightAxis.BrakeRight
        or (>= FlightAxis.Throttle1 and <= FlightAxis.Reverser4);

    /// <summary>The response to a raw device value −1…1 (allocation free).</summary>
    public double Apply(double raw, bool unipolar)
    {
        double v = Math.Clamp(Invert ? -raw : raw, -1, 1);
        double dz = Math.Clamp(Deadzone, 0, 0.5);
        double e = Math.Clamp(Expo, 0, 1);
        double k = Math.Clamp(Sensitivity, 0.1, 1);
        if (unipolar)
        {
            double u = (v + 1) * 0.5;
            u = u <= dz ? 0 : (u - dz) / (1 - dz);
            return Math.Clamp((u * (1 - e) + u * u * u * e) * k, 0, 1);
        }
        double a = Math.Abs(v);
        a = a <= dz ? 0 : (a - dz) / (1 - dz);
        a = a * (1 - e) + a * a * a * e;
        return Math.Sign(v) * a * k;
    }
}
