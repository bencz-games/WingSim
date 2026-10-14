using WingSim.Packages;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.Input;

/// <summary>
/// The package's thrust lever quadrant (<c>cockpit.thrustLevers</c>) as the generic input uses it: detents on the
/// 0..1 forward range with their capture zone, the reverse interlock and how the autothrottle uses the levers.
/// A package without the section gets free levers (737) with the reverse interlock. Allocation free after creation.
/// </summary>
public sealed class ThrustLeverLayout
{
    /// <summary>Free levers: no detents, reverse only from idle, autothrottle moving the levers.</summary>
    public static ThrustLeverLayout Free { get; } = new([], [], 0.02, true, false, [0, 1], [0, 1]);

    private readonly double[] _at;
    private readonly string[] _names;

    private ThrustLeverLayout(double[] at, string[] names, double capture, bool reverseRequiresIdle, bool autothrottleFixed,
        double[] tla, double[] reverseTla)
    {
        _at = at;
        _names = names;
        DetentCapture = capture;
        ReverseRequiresIdle = reverseRequiresIdle;
        AutothrottleFixed = autothrottleFixed;
        TlaRange = tla;
        ReverseTlaRange = reverseTla;
    }

    /// <summary>Builds the layout from the package section (null: <see cref="Free"/>).</summary>
    public static ThrustLeverLayout From(ThrustLeverSection? section)
    {
        if (section is null)
            return Free;
        var detents = section.Detents ?? [];
        return new ThrustLeverLayout(detents.Select(d => d.At).ToArray(), detents.Select(d => d.Name).ToArray(), section.DetentCapture,
            section.ReverseRequiresIdle, section.Autothrottle == "fixed", section.TlaRange ?? [0, 1], section.ReverseTlaRange ?? [0, 1]);
    }

    /// <summary>Number of detents (0: a free lever).</summary>
    public int DetentCount => _at.Length;

    /// <summary>Detent positions, 0..1 of the forward range, increasing.</summary>
    public ReadOnlySpan<double> DetentPositions => _at;

    /// <summary>Detent names, in the order of <see cref="DetentPositions"/>.</summary>
    public IReadOnlyList<string> DetentNames => _names;

    /// <summary>Capture zone either side of a detent, fraction of the range.</summary>
    public double DetentCapture { get; }

    /// <summary>The reverse range needs the forward lever at idle (and the forward lever is locked while in reverse).</summary>
    public bool ReverseRequiresIdle { get; }

    /// <summary>Airbus-style autothrust: the levers never move by themselves (the A/THR commands thrust elsewhere).</summary>
    public bool AutothrottleFixed { get; }

    /// <summary>Thrust lever angle at 0 and 1 of the forward range, degrees.</summary>
    public IReadOnlyList<double> TlaRange { get; }

    /// <summary>Thrust lever angle at 0 and 1 of the reverse range, degrees.</summary>
    public IReadOnlyList<double> ReverseTlaRange { get; }

    /// <summary>The lever dropped into the detent whose capture zone holds it (unchanged elsewhere).</summary>
    public double Capture(double position)
    {
        foreach (double at in _at)
        {
            if (Math.Abs(position - at) < DetentCapture)
                return at;
        }
        return position;
    }

    /// <summary>
    /// The next detent strictly beyond <paramref name="position"/> in <paramref name="direction"/> (+1 up, −1 down); the
    /// end of the range when there is none (without detents: TO/GA 0.97 up — as the historic key — and idle down).
    /// </summary>
    public double StepDetent(double position, int direction)
    {
        if (_at.Length == 0)
            return direction > 0 ? 0.97 : 0;
        const double eps = 1e-6;
        if (direction > 0)
        {
            foreach (double at in _at)
            {
                if (at > position + eps)
                    return at;
            }
            return 1;
        }
        for (int i = _at.Length - 1; i >= 0; i--)
        {
            if (_at[i] < position - eps)
                return _at[i];
        }
        return 0;
    }

    /// <summary>Index of the detent the lever sits in (within the capture zone), or −1.</summary>
    public int DetentAt(double position)
    {
        for (int i = 0; i < _at.Length; i++)
        {
            if (Math.Abs(position - _at[i]) < Math.Max(DetentCapture, 1e-6))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// Whether a recorded calibration (<paramref name="names"/>, <paramref name="raw"/>) fits these detents: same names
    /// in the same order and strictly increasing raw positions (the piecewise map must be monotonic).
    /// </summary>
    public bool CalibrationFits(string[]? names, double[]? raw)
    {
        if (names is null || raw is null || _names.Length < 2 || names.Length != _names.Length || raw.Length != _names.Length)
            return false;
        for (int i = 0; i < names.Length; i++)
        {
            if (!string.Equals(names[i], _names[i], StringComparison.Ordinal))
                return false;
            if (i > 0 && !(raw[i] > raw[i - 1]))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Calibrated axis: the piecewise-linear map through (raw detent position → package detent position), held at the
    /// first and last detent beyond them. <paramref name="raw"/> must <see cref="CalibrationFits">fit</see>.
    /// </summary>
    public double MapCalibrated(double axis, ReadOnlySpan<double> raw)
    {
        if (axis <= raw[0])
            return _at[0];
        for (int i = 1; i < raw.Length; i++)
        {
            if (axis <= raw[i])
                return _at[i - 1] + (_at[i] - _at[i - 1]) * (axis - raw[i - 1]) / (raw[i] - raw[i - 1]);
        }
        return _at[^1];
    }
}

/// <summary>One engine start or fuel control of the package (<c>cockpit.engineControls</c>) resolved on the bus.</summary>
public sealed class EngineControl
{
    internal EngineControl(EngineControlDefinition definition, VarHandle[] handles, string[] labels)
    {
        Kind = definition.Kind switch
        {
            "selector" => EngineControlKind.Selector,
            "momentary" => EngineControlKind.Momentary,
            _ => EngineControlKind.Toggle,
        };
        PerEngine = definition.PerEngine;
        _positions = definition.Labels.ToArray();
        Handles = handles;
        Labels = labels;
        Variables = definition.PerEngine
            ? Enumerable.Range(1, handles.Length).Select(n => CockpitLayout.EngineVariable(definition.Var, n)).ToArray()
            : [definition.Var];
    }

    /// <summary>Toggle, selector or momentary.</summary>
    public EngineControlKind Kind { get; }

    /// <summary>One per engine (else one for the aircraft, in <see cref="Handles"/>[0]).</summary>
    public bool PerEngine { get; }

    private readonly string[] _positions;

    /// <summary>Position names, value = index.</summary>
    public IReadOnlyList<string> Positions => _positions;

    /// <summary>Position names as a span (segmented controls).</summary>
    public ReadOnlySpan<string> PositionNames => _positions;

    /// <summary>Bus handles, per engine (0-based) or a single one.</summary>
    public IReadOnlyList<VarHandle> Handles { get; }

    /// <summary>Display names, per engine or a single one (<c>{n}</c> expanded).</summary>
    public IReadOnlyList<string> Labels { get; }

    /// <summary>Bus variable names, per engine or a single one.</summary>
    public IReadOnlyList<string> Variables { get; }

    /// <summary>Handle of engine <paramref name="engine"/> (0-based), or the single handle.</summary>
    public VarHandle HandleFor(int engine) => PerEngine ? Handles[Math.Clamp(engine, 0, Handles.Count - 1)] : Handles[0];

    /// <summary>The position index a bus value stands for.</summary>
    public int PositionOf(double value) => (int)Math.Clamp(Math.Round(value), 0, Math.Max(0, Positions.Count - 1));
}

/// <summary>Kind of an <see cref="EngineControl"/>.</summary>
public enum EngineControlKind
{
    /// <summary>Two positions (start lever CUTOFF/IDLE, ENG MASTER OFF/ON).</summary>
    Toggle,

    /// <summary>Several positions (start switch GND/OFF/CONT/FLT, condition lever, ENG MODE).</summary>
    Selector,

    /// <summary>A button held in (value 1) that the package's systems release.</summary>
    Momentary,
}
