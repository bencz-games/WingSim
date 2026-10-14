using WingSim.Sdk.Scripting;

namespace WingSim.Sdk.Control;

/// <summary>
/// Failure modes of an <see cref="Actuator"/> (failure injection, FMEA cases). The numeric values are the encoding on
/// the bus (<c>failures.&lt;system&gt;.&lt;actuator&gt;.mode</c>, read through <see cref="Actuator.BindFailure"/>).
/// </summary>
public enum ActuatorFailure
{
    /// <summary>Working normally.</summary>
    None = 0,

    /// <summary>The command is lost: the actuator drives to zero (e.g. a disconnected control rod with a centring spring).</summary>
    Zero = 1,

    /// <summary>Runaway: the actuator drives to the end stop in the direction of the command.</summary>
    Hardover = 2,

    /// <summary>Jammed: the output stays where it was when the failure occurred.</summary>
    Stuck = 3,

    /// <summary>
    /// No hydraulic pressure: the surface is free and trails where the aerodynamic hinge moment puts it
    /// (<see cref="Actuator.FloatPosition"/>, set by the system that knows the load) with <see cref="Actuator.FloatTimeConstant"/>.
    /// </summary>
    Floating = 4,

    /// <summary>Reduced rate (one hydraulic system, a sticking valve): the rate limits scaled by <see cref="Actuator.SlowRateFactor"/>.</summary>
    SlowRate = 5,

    /// <summary>
    /// Oscillatory runaway (a failed servo loop): a sinusoid of <see cref="Actuator.OscillationAmplitude"/> at
    /// <see cref="Actuator.OscillationFrequency"/> on top of the commanded output.
    /// </summary>
    Oscillating = 6,
}

/// <summary>
/// A servo actuator between a command and a surface (or any positioned device): first-order lag, separate extend and
/// retract rate limits, deadband, mechanical hysteresis (backlash), bias, travel limits and failure modes. The block
/// JSBSim calls <c>&lt;actuator&gt;</c> (<c>FGActuator</c>), re-implemented: the lag is discretised exactly, so the
/// response is independent of the step, and each stage is skipped when not configured, so a pure rate limiter gives
/// exactly <see cref="Core.Mathematics.MathUtil.MoveTowards"/>.
/// </summary>
/// <remarks>
/// Processing order: failure → lag → rate limit → deadband → hysteresis → bias → oscillation → travel limits. Rates and lags are
/// properties so a hydraulic model can lower them when pressure drops (blow-down, single-system operation).
/// Allocation-free; one instance per surface.
/// </remarks>
public sealed class Actuator
{
    private double _lagged, _limited, _hysteresis, _oscillationPhase;
    private bool _initialised, _failureBound;
    private VarRef _failureVar;

    /// <summary>Creates an actuator; zero disables a stage (no lag, no rate limit, no deadband…).</summary>
    /// <param name="rate">Rate limit in both directions, units/s (0 = unlimited).</param>
    /// <param name="minimum">Lower travel limit.</param>
    /// <param name="maximum">Upper travel limit.</param>
    public Actuator(double rate = 0, double minimum = double.NegativeInfinity, double maximum = double.PositiveInfinity)
    {
        RateIncrease = rate;
        RateDecrease = rate;
        Minimum = minimum;
        Maximum = maximum;
    }

    /// <summary>Maximum rate when the output increases, units/s (0 = unlimited).</summary>
    public double RateIncrease { get; set; }

    /// <summary>Maximum rate when the output decreases, units/s (0 = unlimited).</summary>
    public double RateDecrease { get; set; }

    /// <summary>First-order lag time constant, s (0 = none).</summary>
    public double TimeConstant { get; set; }

    /// <summary>Total deadband width around zero, in output units (0 = none).</summary>
    public double DeadbandWidth { get; set; }

    /// <summary>Total hysteresis (backlash) width, in output units (0 = none).</summary>
    public double HysteresisWidth { get; set; }

    /// <summary>Constant offset added to the output (rigging error).</summary>
    public double Bias { get; set; }

    /// <summary>Lower travel limit.</summary>
    public double Minimum { get; set; }

    /// <summary>Upper travel limit.</summary>
    public double Maximum { get; set; }

    /// <summary>Injected failure (read from the bus each step after <see cref="BindFailure"/>).</summary>
    public ActuatorFailure Failure { get; set; }

    /// <summary>Where a <see cref="ActuatorFailure.Floating"/> surface trails (hinge-moment equilibrium), output units.</summary>
    public double FloatPosition { get; set; }

    /// <summary>Time constant of a floating surface moving to <see cref="FloatPosition"/>, s.</summary>
    public double FloatTimeConstant { get; set; } = 0.5;

    /// <summary>Rate-limit factor of <see cref="ActuatorFailure.SlowRate"/>, 0..1.</summary>
    public double SlowRateFactor { get; set; } = 0.25;

    /// <summary>Amplitude of <see cref="ActuatorFailure.Oscillating"/>, output units.</summary>
    public double OscillationAmplitude { get; set; } = 1;

    /// <summary>Frequency of <see cref="ActuatorFailure.Oscillating"/>, Hz.</summary>
    public double OscillationFrequency { get; set; } = 1;

    /// <summary>
    /// Reads <see cref="Failure"/> from a bus variable at every <see cref="Update"/> (its value is the
    /// <see cref="ActuatorFailure"/> number; 0 = serviceable), so the instructor station, scenarios and tests fail the
    /// actuator by writing the variable: <c>actuator.BindFailure(Context.DefineVar("failures.fctl.elevator.L.mode", "enum"))</c>.
    /// </summary>
    /// <param name="failure">The failure variable.</param>
    public void BindFailure(VarRef failure)
    {
        _failureVar = failure;
        _failureBound = true;
    }

    /// <summary>Current output.</summary>
    public double Output { get; private set; }

    /// <summary>True when the output sits on a travel limit (anti-windup trigger for a controller upstream).</summary>
    public bool Saturated { get; private set; }

    /// <summary>Puts the actuator at rest at <paramref name="value"/> (initial conditions, trim).</summary>
    public void Reset(double value)
    {
        _oscillationPhase = 0;
        _lagged = _limited = _hysteresis = value - Bias;
        Output = Math.Clamp(value, Minimum, Maximum);
        Saturated = false;
        _initialised = true;
    }

    /// <summary>Advances the actuator by one step towards <paramref name="command"/> and returns the new output.</summary>
    public double Update(double command, double dt)
    {
        if (!_initialised)
            Reset(Math.Clamp(command, Minimum, Maximum));
        if (_failureBound)
        {
            double f = Math.Round(_failureVar.Value);
            Failure = f is >= 1 and <= 6 ? (ActuatorFailure)(int)f : ActuatorFailure.None;
        }
        if (Failure == ActuatorFailure.Stuck)
            return Output;
        if (Failure == ActuatorFailure.Floating)
        {
            // No pressure: the surface trails with the air load; the internal state follows so a repair starts there.
            double floating = Output + (FloatPosition - Output) * (1.0 - Math.Exp(-dt / Math.Max(FloatTimeConstant, 1e-6)));
            Output = Math.Clamp(floating, Minimum, Maximum);
            _lagged = _limited = _hysteresis = Output - Bias;
            Saturated = Output <= Minimum || Output >= Maximum;
            return Output;
        }
        if (Failure == ActuatorFailure.Hardover)
        {
            // Runaway to the end stop the command points at; the internal state follows so a repair starts there.
            Output = command < 0 ? Minimum : Maximum;
            _lagged = _limited = _hysteresis = Output - Bias;
            Saturated = true;
            return Output;
        }
        double x = Failure == ActuatorFailure.Zero ? 0 : command;
        if (TimeConstant > 0)
        {
            _lagged += (x - _lagged) * (1.0 - Math.Exp(-dt / TimeConstant));
            x = _lagged;
        }
        if (RateIncrease > 0 || RateDecrease > 0)
        {
            double k = Failure == ActuatorFailure.SlowRate ? Math.Clamp(SlowRateFactor, 0, 1) : 1;
            double up = RateIncrease > 0 ? RateIncrease * k * dt : double.PositiveInfinity;
            double down = RateDecrease > 0 ? RateDecrease * k * dt : double.PositiveInfinity;
            double d = x - _limited;
            double step = d >= 0 ? up : down;
            _limited = Math.Abs(d) <= step ? x : _limited + Math.Sign(d) * step;
            // The ram stops at the end of its travel: it cannot run on beyond the stop and take time to come back.
            _limited = Math.Clamp(_limited, Minimum, Maximum);
            x = _limited;
        }
        if (DeadbandWidth > 0)
        {
            double half = 0.5 * DeadbandWidth;
            x = x > half ? x - half : x < -half ? x + half : 0;
        }
        if (HysteresisWidth > 0)
        {
            double half = 0.5 * HysteresisWidth;
            if (x > _hysteresis + half)
                _hysteresis = x - half;
            else if (x < _hysteresis - half)
                _hysteresis = x + half;
            x = _hysteresis;
        }
        x += Bias;
        if (Failure == ActuatorFailure.Oscillating)
        {
            _oscillationPhase += 2 * Math.PI * OscillationFrequency * dt;
            if (_oscillationPhase > 2 * Math.PI)
                _oscillationPhase -= 2 * Math.PI;
            x += OscillationAmplitude * Math.Sin(_oscillationPhase);
        }
        else
        {
            _oscillationPhase = 0;
        }
        Output = Math.Clamp(x, Minimum, Maximum);
        Saturated = Output <= Minimum || Output >= Maximum;
        return Output;
    }
}
