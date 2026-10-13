namespace WingSim.Sdk.Control;

/// <summary>
/// A measuring instrument between the true value and a system or display (JSBSim <c>&lt;sensor&gt;</c>,
/// <c>FGSensor</c>, re-implemented): first-order lag, transport delay in steps, gain, bias, drift, Gaussian noise
/// (deterministic for a seed, so replays are identical), quantisation and an output range. Each stage is skipped when
/// not configured. Allocation-free after construction.
/// </summary>
public sealed class Sensor
{
    private readonly double[] _delayLine;
    private int _delayIndex;
    private ulong _rng;
    private double _drift, _lagged;
    private bool _initialised;

    /// <summary>Creates a sensor.</summary>
    /// <param name="delaySteps">Transport delay in steps (0 = none).</param>
    /// <param name="seed">Seed of the noise generator.</param>
    public Sensor(int delaySteps = 0, ulong seed = 0x9E37_79B9_7F4A_7C15UL)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(delaySteps);
        _delayLine = new double[delaySteps];
        _rng = seed == 0 ? 1 : seed;
    }

    /// <summary>Lag time constant, s (0 = none).</summary>
    public double TimeConstant { get; set; }

    /// <summary>Scale factor error (1 = exact).</summary>
    public double Gain { get; set; } = 1;

    /// <summary>Constant offset.</summary>
    public double Bias { get; set; }

    /// <summary>Drift rate: the offset grows by this much per second.</summary>
    public double DriftRate { get; set; }

    /// <summary>Standard deviation of the additive Gaussian noise (0 = none).</summary>
    public double NoiseSigma { get; set; }

    /// <summary>Resolution: the output is rounded to a multiple of it (0 = none).</summary>
    public double Quantum { get; set; }

    /// <summary>Lower end of the measuring range.</summary>
    public double Minimum { get; set; } = double.NegativeInfinity;

    /// <summary>Upper end of the measuring range.</summary>
    public double Maximum { get; set; } = double.PositiveInfinity;

    /// <summary>Last reading.</summary>
    public double Output { get; private set; }

    /// <summary>Clears drift and fills the lag and delay line with <paramref name="value"/>.</summary>
    public void Reset(double value)
    {
        _drift = 0;
        _lagged = value;
        Array.Fill(_delayLine, value);
        _delayIndex = 0;
        Output = value;
        _initialised = true;
    }

    /// <summary>Measures <paramref name="trueValue"/> over one step and returns the reading.</summary>
    public double Update(double trueValue, double dt)
    {
        if (!_initialised)
            Reset(trueValue);
        double x = trueValue;
        if (TimeConstant > 0)
        {
            _lagged += (x - _lagged) * (1.0 - Math.Exp(-dt / TimeConstant));
            x = _lagged;
        }
        if (_delayLine.Length > 0)
        {
            double delayed = _delayLine[_delayIndex];
            _delayLine[_delayIndex] = x;
            _delayIndex = (_delayIndex + 1) % _delayLine.Length;
            x = delayed;
        }
        _drift += DriftRate * dt;
        x = x * Gain + Bias + _drift;
        if (NoiseSigma > 0)
            x += NoiseSigma * NextGaussian();
        if (Quantum > 0)
            x = Math.Round(x / Quantum) * Quantum;
        Output = Math.Clamp(x, Minimum, Maximum);
        return Output;
    }

    /// <summary>Standard normal deviate (xorshift64* + Box–Muller), deterministic for the seed.</summary>
    private double NextGaussian()
    {
        double u1 = Math.Max(NextUniform(), 1e-300), u2 = NextUniform();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    private double NextUniform()
    {
        _rng ^= _rng >> 12;
        _rng ^= _rng << 25;
        _rng ^= _rng >> 27;
        return ((_rng * 0x2545_F491_4F6C_DD1DUL) >> 11) * (1.0 / (1UL << 53));
    }
}
