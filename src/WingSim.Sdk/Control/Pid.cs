namespace WingSim.Sdk.Control;

/// <summary>
/// Proportional-integral-derivative controller for autopilot, autothrottle and governor loops (JSBSim
/// <c>&lt;pid&gt;</c>, <c>FGPID</c>, re-implemented). The derivative acts on the measurement, not on the error, so a
/// step in the set point does not kick the output; the integrator is trapezoidal, limited, and frozen while the output
/// is saturated or <c>hold</c> is set (anti-windup), so the loop recovers at once when it comes off a limit.
/// Allocation-free.
/// </summary>
public sealed class Pid
{
    private double _integral, _previousMeasurement, _previousError;
    private bool _initialised;

    /// <summary>Creates a controller with gains and output limits.</summary>
    /// <param name="kp">Proportional gain.</param>
    /// <param name="ki">Integral gain, 1/s.</param>
    /// <param name="kd">Derivative gain, s.</param>
    /// <param name="minimum">Lower output limit.</param>
    /// <param name="maximum">Upper output limit.</param>
    public Pid(double kp, double ki = 0, double kd = 0, double minimum = double.NegativeInfinity, double maximum = double.PositiveInfinity)
    {
        Kp = kp;
        Ki = ki;
        Kd = kd;
        Minimum = minimum;
        Maximum = maximum;
    }

    /// <summary>Proportional gain.</summary>
    public double Kp { get; set; }

    /// <summary>Integral gain, 1/s.</summary>
    public double Ki { get; set; }

    /// <summary>Derivative gain, s.</summary>
    public double Kd { get; set; }

    /// <summary>Lower output limit.</summary>
    public double Minimum { get; set; }

    /// <summary>Upper output limit.</summary>
    public double Maximum { get; set; }

    /// <summary>Current output.</summary>
    public double Output { get; private set; }

    /// <summary>True when the output is on a limit.</summary>
    public bool Saturated { get; private set; }

    /// <summary>Current integral term (output units).</summary>
    public double IntegralTerm => _integral;

    /// <summary>
    /// Clears the state; with <paramref name="output"/> the integrator is preset so the first output equals it for a
    /// zero error (bumpless engagement of an autopilot mode).
    /// </summary>
    public void Reset(double output = 0)
    {
        _integral = output;
        _initialised = false;
        Output = Math.Clamp(output, Minimum, Maximum);
        Saturated = false;
    }

    /// <summary>One step of the loop.</summary>
    /// <param name="setPoint">Target value.</param>
    /// <param name="measurement">Measured value.</param>
    /// <param name="dt">Step, s.</param>
    /// <param name="hold">Freeze the integrator (e.g. the actuator downstream is saturated).</param>
    /// <returns>The limited output.</returns>
    public double Update(double setPoint, double measurement, double dt, bool hold = false)
    {
        double error = setPoint - measurement;
        if (!_initialised)
        {
            _previousMeasurement = measurement;
            _previousError = error;
            _initialised = true;
        }
        double derivative = dt > 0 ? -(measurement - _previousMeasurement) / dt : 0;
        double unlimited = Kp * error + _integral + Kd * derivative;
        // Integrate only when that does not push further into a limit.
        bool pushesOut = (unlimited >= Maximum && error > 0) || (unlimited <= Minimum && error < 0);
        if (!hold && !pushesOut)
            _integral += Ki * 0.5 * (error + _previousError) * dt;
        Output = Math.Clamp(Kp * error + _integral + Kd * derivative, Minimum, Maximum);
        Saturated = Output <= Minimum || Output >= Maximum;
        _previousMeasurement = measurement;
        _previousError = error;
        return Output;
    }
}
