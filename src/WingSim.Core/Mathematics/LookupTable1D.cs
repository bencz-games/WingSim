namespace WingSim.Core.Mathematics;

/// <summary>
/// Immutable 1D lookup table with linear interpolation and clamped (or linear) extrapolation.
/// Breakpoints may be non-uniform; a uniform table takes the O(1) fast path.
/// </summary>
public sealed class LookupTable1D
{
    private readonly double[] _x;
    private readonly double[] _y;
    private readonly bool _uniform;
    private readonly double _invStep;

    /// <summary>True: outside the breakpoints the end segments are extended; false: the end values are held.</summary>
    public bool ExtrapolateLinearly { get; }

    /// <summary>Creates the table; breakpoints must be strictly increasing (at least two).</summary>
    public LookupTable1D(ReadOnlySpan<double> x, ReadOnlySpan<double> y, bool extrapolateLinearly = false)
    {
        if (x.Length != y.Length || x.Length < 2)
            throw new ArgumentException("Lookup table needs at least two (x, y) pairs of equal length.");
        for (int i = 1; i < x.Length; i++)
            if (x[i] <= x[i - 1])
                throw new ArgumentException("Lookup table breakpoints must be strictly increasing.");

        _x = x.ToArray();
        _y = y.ToArray();
        ExtrapolateLinearly = extrapolateLinearly;

        double step = (_x[^1] - _x[0]) / (_x.Length - 1);
        _uniform = true;
        for (int i = 1; i < _x.Length; i++)
        {
            if (Math.Abs(_x[i] - _x[i - 1] - step) > 1e-9 * Math.Max(1.0, Math.Abs(step)))
            {
                _uniform = false;
                break;
            }
        }
        _invStep = 1.0 / step;
    }

    /// <summary>First breakpoint.</summary>
    public double MinX => _x[0];

    /// <summary>Last breakpoint.</summary>
    public double MaxX => _x[^1];

    /// <summary>The breakpoints (independent variable).</summary>
    public ReadOnlySpan<double> Breakpoints => _x;

    /// <summary>The tabulated values.</summary>
    public ReadOnlySpan<double> Values => _y;

    /// <summary>Interpolated value at <paramref name="x"/>; allocation-free, O(1) on uniform tables, O(log n) otherwise.</summary>
    public double Evaluate(double x)
    {
        int last = _x.Length - 1;
        if (x <= _x[0])
            return ExtrapolateLinearly ? Interpolate(0, x) : _y[0];
        if (x >= _x[last])
            return ExtrapolateLinearly ? Interpolate(last - 1, x) : _y[last];

        int i;
        if (_uniform)
        {
            i = Math.Min((int)((x - _x[0]) * _invStep), last - 1);
        }
        else
        {
            i = Array.BinarySearch(_x, x);
            if (i < 0) i = ~i - 1;
            i = Math.Clamp(i, 0, last - 1);
        }
        return Interpolate(i, x);
    }

    private double Interpolate(int i, double x)
    {
        double t = (x - _x[i]) / (_x[i + 1] - _x[i]);
        return _y[i] + (_y[i + 1] - _y[i]) * t;
    }
}
