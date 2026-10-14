using Microsoft.Xna.Framework.Input;

namespace WingSim.Engine.Input.Bindings;

/// <summary>
/// This frame's keyboard and joystick, read once and evaluated against the <see cref="InputBindings"/>: the
/// single place where flight input, simulator hot keys and menus ask "is this action held / just pressed".
/// Chords match their modifiers exactly (Shift+L is not L). Allocation free after the first joystick read.
/// </summary>
public sealed class InputFrame
{
    private const int MaxButtons = 64;
    private const int MaxAxes = 16;

    private KeyboardState _keys, _previousKeys;
    private KeyModifiers _mods;
    private JoystickState _joystick;
    private readonly bool[] _buttons = new bool[MaxButtons];
    private readonly bool[] _previousButtons = new bool[MaxButtons];
    private readonly double[] _axes = new double[MaxAxes];
    private readonly double[] _previousAxes = new double[MaxAxes];
    private int _buttonCount, _axisCount;
    private bool _suppressed;

    public InputFrame(InputBindings bindings) => Bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));

    /// <summary>Bindings in force (replaced when the user edits them).</summary>
    public InputBindings Bindings { get; set; }

    public KeyboardState Keyboard => _keys;

    public KeyboardState PreviousKeyboard => _previousKeys;

    /// <summary>A joystick is connected and was read this frame.</summary>
    public bool JoystickConnected { get; private set; }

    public int JoystickAxisCount => _axisCount;

    public int JoystickButtonCount => _buttonCount;

    /// <summary>Reads the devices. <paramref name="joystickIndex"/> &lt; 0 skips the joystick.</summary>
    public void Update(KeyboardState keyboard, int joystickIndex = 0)
    {
        _previousKeys = _keys;
        _keys = keyboard;
        _mods = InputBinding.ModifiersOf(keyboard);
        _suppressed = false;
        Array.Copy(_buttons, _previousButtons, MaxButtons);
        Array.Copy(_axes, _previousAxes, MaxAxes);
        bool wasConnected = JoystickConnected;
        JoystickConnected = false;
        _buttonCount = _axisCount = 0;
        if (joystickIndex < 0)
            return;
        Joystick.GetState(ref _joystick, joystickIndex);
        if (!_joystick.IsConnected)
        {
            Array.Clear(_buttons);
            return;
        }
        JoystickConnected = true;
        _buttonCount = Math.Min(_joystick.Buttons?.Length ?? 0, MaxButtons);
        _axisCount = Math.Min(_joystick.Axes?.Length ?? 0, MaxAxes);
        for (int i = 0; i < _buttonCount; i++)
            _buttons[i] = _joystick.Buttons![i] == ButtonState.Pressed;
        for (int i = 0; i < _axisCount; i++)
            _axes[i] = Math.Clamp(_joystick.Axes![i] / 32768.0, -1, 1);
        if (!wasConnected)
            Array.Copy(_axes, _previousAxes, MaxAxes); // the first reading is where the axes rest, not a movement
    }

    /// <summary>
    /// Reads a scripted device instead of the real joystick: <paramref name="axes"/> are raw axis values −1…1 (as a
    /// joystick reports them) and <paramref name="buttons"/> the pressed buttons. Headless runs and tests drive the
    /// whole input path (bindings, takeover, calibration) with it.
    /// </summary>
    public void UpdateScripted(KeyboardState keyboard, ReadOnlySpan<double> axes, ReadOnlySpan<bool> buttons = default)
    {
        _previousKeys = _keys;
        _keys = keyboard;
        _mods = InputBinding.ModifiersOf(keyboard);
        _suppressed = false;
        Array.Copy(_buttons, _previousButtons, MaxButtons);
        Array.Copy(_axes, _previousAxes, MaxAxes);
        bool wasConnected = JoystickConnected;
        JoystickConnected = true;
        _axisCount = Math.Min(axes.Length, MaxAxes);
        _buttonCount = Math.Min(buttons.Length, MaxButtons);
        for (int i = 0; i < _axisCount; i++)
            _axes[i] = Math.Clamp(axes[i], -1, 1);
        if (!wasConnected)
            Array.Copy(_axes, _previousAxes, MaxAxes);
        for (int i = 0; i < _buttonCount; i++)
            _buttons[i] = buttons[i];
    }

    /// <summary>
    /// Makes every action read as released for the rest of the frame (a menu consumed the input, or the input
    /// just changed hands), while keeping the edge state so held keys do not re-trigger next frame.
    /// </summary>
    public void Suppress() => _suppressed = true;

    /// <summary>The action is held.</summary>
    public bool Down(InputAction action)
    {
        if (_suppressed)
            return false;
        foreach (var b in Bindings.Raw(action))
        {
            if (b.IsJoystick ? Button(_buttons, b.JoystickButton) : _keys.IsKeyDown(b.Key) && _mods == b.Modifiers)
                return true;
        }
        return false;
    }

    /// <summary>The action was triggered this frame (key or button went down with the chord's modifiers).</summary>
    public bool Pressed(InputAction action)
    {
        if (_suppressed)
            return false;
        foreach (var b in Bindings.Raw(action))
        {
            if (b.IsJoystick)
            {
                if (Button(_buttons, b.JoystickButton) && !Button(_previousButtons, b.JoystickButton))
                    return true;
            }
            else if (_mods == b.Modifiers && _keys.IsKeyDown(b.Key) && _previousKeys.IsKeyUp(b.Key))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>A raw key went down this frame (menus, binding capture).</summary>
    public bool KeyPressed(Keys key) => _keys.IsKeyDown(key) && _previousKeys.IsKeyUp(key);

    /// <summary>Current modifier state.</summary>
    public KeyModifiers Modifiers => _mods;

    /// <summary>Raw device axis −1…1 (0 if absent).</summary>
    public double RawAxis(int index) => index >= 0 && index < _axisCount ? _axes[index] : 0;

    /// <summary>Change of a raw axis since the previous frame.</summary>
    public double AxisDelta(int index) => index >= 0 && index < _axisCount ? _axes[index] - _previousAxes[index] : 0;

    /// <summary>A joystick button went down this frame (binding capture).</summary>
    public int ButtonPressedThisFrame()
    {
        for (int i = 0; i < _buttonCount; i++)
        {
            if (_buttons[i] && !_previousButtons[i])
                return i;
        }
        return -1;
    }

    /// <summary>Bound and connected: the processed value of a flight axis; otherwise null.</summary>
    public double? Axis(FlightAxis axis)
    {
        var b = Bindings.Axis(axis);
        if (_suppressed || b.Axis < 0 || b.Axis >= _axisCount)
            return null;
        return b.Apply(_axes[b.Axis], AxisBinding.IsUnipolar(axis));
    }

    /// <summary>The device axis bound to <paramref name="axis"/> moved by more than <paramref name="threshold"/> this frame.</summary>
    public bool AxisMoved(FlightAxis axis, double threshold)
    {
        int i = Bindings.Axis(axis).Axis;
        return i >= 0 && i < _axisCount && Math.Abs(_axes[i] - _previousAxes[i]) > threshold;
    }

    private static bool Button(bool[] buttons, int index) => index < MaxButtons && buttons[index];
}
