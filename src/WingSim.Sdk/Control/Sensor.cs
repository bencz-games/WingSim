using WingSim.Sdk.Scripting;

namespace WingSim.Sdk.Control;

/// <summary>
/// Failure modes of a <see cref="Sensor"/>. The numeric values are the encoding on the bus (read through
/// <see cref="Sensor.BindFailure"/>). Every mode but <see cref="Railed"/> and <see cref="Invalid"/> is "valid but
/// wrong": the reading keeps a <see cref="SensorValidity.Normal"/> status, which is what makes it dangerous (research
/// 14 A3 §2.6).
/// </summary>
public enum SensorFailure
{
    /// <summary>Working normally.</summary>
    None = 0,

    /// <summary>The reading stays at its value when the failure occurred (an iced pitot with the drain blocked).</summary>
    Frozen = 1,

    /// <summary>A step offset of <see cref="Sensor.FailureBias"/>.</summary>
    Bias = 2,

    /// <summary>An offset growing at <see cref="Sensor.FailureDriftRate"/> per second from the onset (a slow leak).</summary>
    Drift = 3,

    /// <summary>Extra Gaussian noise of <see cref="Sensor.FailureNoiseSigma"/>.</summary>
    Noise = 4,

    /// <summary>
    /// Stuck at the end of the measuring range (<see cref="Sensor.Maximum"/> with <see cref="Sensor.RailHigh"/>, else
    /// <see cref="Sensor.Minimum"/>); the range monitor flags it (<see cref="SensorValidity.FailureWarning"/>).
    /// </summary>
    Railed = 5,

    /// <summary>Random jumps (up to ±<see cref="Sensor.ErraticJump"/>, <see cref="Sensor.ErraticRate"/> per second) plus noise.</summary>
    Erratic = 6,

    /// <summary>No data: the output is held and marked <see cref="SensorValidity.NoComputedData"/>.</summary>
    Invalid = 7,
}

/// <summary>Validity of a reading, as the sign/status matrix of an ARINC 429 word carries it.</summary>
public enum SensorValidity
{
    /// <summary>Normal operation: the receiver uses the value.</summary>
    Normal = 0,

    /// <summary>No computed data: the source has no valid value to send (instrument flags, the value is ignored).</summary>
    NoComputedData = 1,

    /// <summary>Failure warning: the source detected its own failure.</summary>
    FailureWarning = 2,
}

/// <summary>
/// A measuring instrument between the true value and a system or display (JSBSim <c>&lt;sensor&gt;</c>,
/// <c>FGSensor</c>, re-implemented): first-order lag, transport delay in steps, gain, bias, drift, Gaussian noise
/// (deterministic for a seed, so replays are identical), quantisation, an output range and the failure modes of
/// <see cref="SensorFailure"/> with an ARINC 429-like <see cref="Validity"/>. Each stage is skipped when not configured.
/// Allocation-free after construction.
/// </summary>
public sealed class Sensor
{
    private readonly double[] _delayLine;
    private readonly ulong _seed;
    private int _delayIndex;
    private ulong _rng;
    private double _drift, _lagged, _failureTime, _erraticOffset, _frozen;
    private bool _initialised, _failureBound;
    private SensorFailure _activeFailure;
    private VarRef _failureVar;

    /// <summary>Creates a sensor.</summary>
    /// <param name="delaySteps">Transport delay in steps (0 = none).</param>
    /// <param name="seed">Seed of the noise generator.</param>
    public Sensor(int delaySteps = 0, ulong seed = 0x9E37_79B9_7F4A_7C15UL)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(delaySteps);
        _delayLine = new double[delaySteps];
        _seed = seed == 0 ? 1 : seed;
        _rng = _seed;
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

    /// <summary>Status of the last reading.</summary>
    public SensorValidity Validity { get; private set; }

    /// <summary>Injected failure (read from the bus each step after <see cref="BindFailure"/>).</summary>
    public SensorFailure Failure { get; set; }

    /// <summary>Offset of <see cref="SensorFailure.Bias"/>.</summary>
    public double FailureBias { get; set; }

    /// <summary>Rate of <see cref="SensorFailure.Drift"/>, units/s.</summary>
    public double FailureDriftRate { get; set; }

    /// <summary>Extra standard deviation of <see cref="SensorFailure.Noise"/> and <see cref="SensorFailure.Erratic"/>.</summary>
    public double FailureNoiseSigma { get; set; }

    /// <summary><see cref="SensorFailure.Railed"/> goes to <see cref="Maximum"/> (true) or <see cref="Minimum"/>.</summary>
    public bool RailHigh { get; set; } = true;

    /// <summary>Largest jump of <see cref="SensorFailure.Erratic"/>, units.</summary>
    public double ErraticJump { get; set; }

    /// <summary>Mean number of jumps per second of <see cref="SensorFailure.Erratic"/> (Poisson).</summary>
    public double ErraticRate { get; set; } = 1;

    /// <summary>
    /// Reads <see cref="Failure"/> from a bus variable at every <see cref="Update"/> (its value is the
    /// <see cref="SensorFailure"/> number; 0 = serviceable).
    /// </summary>
    /// <param name="failure">The failure variable.</param>
    public void BindFailure(VarRef failure)
    {
        _failureVar = failure;
        _failureBound = true;
    }

    /// <summary>
    /// Clears drift and fills the lag and delay line with <paramref name="value"/>; the noise sequence restarts from the
    /// seed, so a reset flight repeats the same readings bit for bit (research 14 A0 §5: reset = a new aircraft).
    /// </summary>
    public void Reset(double value)
    {
        _rng = _seed;
        _drift = 0;
        _lagged = value;
        Array.Fill(_delayLine, value);
        _delayIndex = 0;
        Output = value;
        Validity = SensorValidity.Normal;
        _failureTime = _erraticOffset = 0;
        _activeFailure = SensorFailure.None;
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
        x = Math.Clamp(x, Minimum, Maximum);
        Output = ApplyFailure(x, dt);
        return Output;
    }

    /// <summary>The failure stage, after the healthy measurement chain (which keeps running, so a repair resumes it).</summary>
    private double ApplyFailure(double healthy, double dt)
    {
        if (_failureBound)
        {
            double f = Math.Round(_failureVar.Value);
            Failure = f is >= 1 and <= 7 ? (SensorFailure)(int)f : SensorFailure.None;
        }
        if (Failure != _activeFailure)
        {
            // Onset (or change) of a failure: the frozen value is the last good reading, the drift starts from zero.
            _frozen = Output;
            _failureTime = 0;
            _erraticOffset = 0;
            _activeFailure = Failure;
        }
        _failureTime += dt;
        Validity = Failure switch
        {
            SensorFailure.Railed => SensorValidity.FailureWarning,
            SensorFailure.Invalid => SensorValidity.NoComputedData,
            _ => SensorValidity.Normal,
        };
        switch (Failure)
        {
            case SensorFailure.Frozen:
            case SensorFailure.Invalid:
                return _frozen;
            case SensorFailure.Bias:
                return Math.Clamp(healthy + FailureBias, Minimum, Maximum);
            case SensorFailure.Drift:
                return Math.Clamp(healthy + FailureDriftRate * _failureTime, Minimum, Maximum);
            case SensorFailure.Noise:
                return Math.Clamp(healthy + FailureNoiseSigma * NextGaussian(), Minimum, Maximum);
            case SensorFailure.Railed:
                return RailHigh ? Maximum : Minimum;
            case SensorFailure.Erratic:
                // A jump with probability rate·dt per step (Poisson arrivals), held until the next one.
                if (NextUniform() < ErraticRate * dt)
                    _erraticOffset = ErraticJump * (2 * NextUniform() - 1);
                return Math.Clamp(healthy + _erraticOffset + FailureNoiseSigma * NextGaussian(), Minimum, Maximum);
            default:
                return healthy;
        }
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
