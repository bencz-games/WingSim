namespace WingSim.Sdk.Control;

/// <summary>
/// First-order lag 1/(τs + 1), discretised exactly for an input held over the step: the response does not depend on
/// the step length (JSBSim's <c>&lt;lag_filter&gt;</c> uses Tustin, whose response does). Allocation-free.
/// </summary>
/// <param name="timeConstant">Time constant τ, s (0 = no lag).</param>
public sealed class LagFilter(double timeConstant)
{
    private bool _initialised;

    /// <summary>Time constant τ, s (0 = no lag).</summary>
    public double TimeConstant { get; set; } = timeConstant;

    /// <summary>Current output.</summary>
    public double Output { get; private set; }

    /// <summary>Sets the state (initial conditions): the next output starts from <paramref name="value"/>.</summary>
    public void Reset(double value)
    {
        Output = value;
        _initialised = true;
    }

    /// <summary>Advances by one step: <c>y += (u − y)(1 − e^(−dt/τ))</c>; the first call starts at the input.</summary>
    public double Update(double input, double dt)
    {
        if (!_initialised)
            Reset(input);
        Output = TimeConstant <= 0 ? input : Output + (input - Output) * (1.0 - Math.Exp(-dt / TimeConstant));
        return Output;
    }
}

/// <summary>
/// Washout (high-pass) τs/(τs + 1) = input − lag(input): passes changes and removes the steady part. A yaw damper
/// uses it so a steady turn rate is not opposed. Exact discretisation of the underlying lag. Allocation-free.
/// </summary>
/// <param name="timeConstant">Time constant τ, s.</param>
public sealed class WashoutFilter(double timeConstant)
{
    private readonly LagFilter _lag = new(timeConstant);

    /// <summary>Time constant τ, s.</summary>
    public double TimeConstant
    {
        get => _lag.TimeConstant;
        set => _lag.TimeConstant = value;
    }

    /// <summary>Current output.</summary>
    public double Output { get; private set; }

    /// <summary>Sets the steady state to <paramref name="input"/> (output 0).</summary>
    public void Reset(double input)
    {
        _lag.Reset(input);
        Output = 0;
    }

    /// <summary>Advances by one step and returns <c>input − lag(input)</c>.</summary>
    public double Update(double input, double dt)
    {
        Output = input - _lag.Update(input, dt);
        return Output;
    }
}

/// <summary>
/// General first-order filter (C1·s + C2)/(C3·s + C4), discretised with the bilinear (Tustin) transform: lead-lag
/// compensators and the other first-order shapes JSBSim's <c>FGFilter</c> offers. Allocation-free.
/// </summary>
public sealed class FirstOrderFilter
{
    private readonly double _c1, _c2, _c3, _c4;
    private double _previousInput, _previousOutput, _dt = double.NaN;
    private double _a0, _a1, _b1;
    private bool _initialised;

    /// <summary>Creates the filter (C1·s + C2)/(C3·s + C4); C3 and C4 must not both be zero.</summary>
    public FirstOrderFilter(double c1, double c2, double c3, double c4)
    {
        if (c3 == 0 && c4 == 0)
            throw new ArgumentException("The denominator C3·s + C4 must not vanish.");
        (_c1, _c2, _c3, _c4) = (c1, c2, c3, c4);
    }

    /// <summary>Lead-lag (τ_lead·s + 1)/(τ_lag·s + 1).</summary>
    public static FirstOrderFilter LeadLag(double leadTime, double lagTime) => new(leadTime, 1, lagTime, 1);

    /// <summary>Current output.</summary>
    public double Output { get; private set; }

    /// <summary>Sets a steady state for a constant input (output = DC gain × input).</summary>
    public void Reset(double input)
    {
        _previousInput = input;
        _previousOutput = _c4 != 0 ? input * _c2 / _c4 : 0;
        Output = _previousOutput;
        _initialised = true;
    }

    /// <summary>Advances by one step and returns the output.</summary>
    public double Update(double input, double dt)
    {
        if (!_initialised)
            Reset(input);
        if (dt != _dt)
        {
            // s ← (2/dt)(z − 1)/(z + 1): y_k = a0·u_k + a1·u_{k−1} − b1·y_{k−1}.
            double k = 2 / dt;
            double den = _c3 * k + _c4;
            _a0 = (_c1 * k + _c2) / den;
            _a1 = (_c2 - _c1 * k) / den;
            _b1 = (_c4 - _c3 * k) / den;
            _dt = dt;
        }
        Output = _a0 * input + _a1 * _previousInput - _b1 * _previousOutput;
        _previousInput = input;
        _previousOutput = Output;
        return Output;
    }
}

/// <summary>
/// Second-order low-pass ω²/(s² + 2ζωs + ω²), integrated exactly as a spring-mass-damper over each step with the
/// input held: a control column against its feel spring, a sensor with its own dynamics. Allocation-free.
/// </summary>
/// <param name="naturalFrequency">Natural frequency ω, rad/s.</param>
/// <param name="dampingRatio">Damping ratio ζ.</param>
public sealed class SecondOrderFilter(double naturalFrequency, double dampingRatio)
{
    private double _velocity;
    private bool _initialised;

    /// <summary>Natural frequency ω, rad/s.</summary>
    public double NaturalFrequency { get; set; } = naturalFrequency;

    /// <summary>Damping ratio ζ.</summary>
    public double DampingRatio { get; set; } = dampingRatio;

    /// <summary>Current output.</summary>
    public double Output { get; private set; }

    /// <summary>Rate of the output, units/s.</summary>
    public double Rate => _velocity;

    /// <summary>Puts the filter at rest at <paramref name="value"/>.</summary>
    public void Reset(double value)
    {
        Output = value;
        _velocity = 0;
        _initialised = true;
    }

    /// <summary>
    /// Advances by one step (semi-implicit Euler on the spring-mass-damper: velocity first, then position, which is
    /// stable for ω·dt &lt; 2) and returns the output.
    /// </summary>
    public double Update(double input, double dt)
    {
        if (!_initialised)
            Reset(input);
        double w = NaturalFrequency;
        double accel = w * w * (input - Output) - 2 * DampingRatio * w * _velocity;
        _velocity += accel * dt;
        Output += _velocity * dt;
        return Output;
    }
}

/// <summary>Integrator with output limits and a hold input (anti-windup), trapezoidal rule. Allocation-free.</summary>
/// <param name="minimum">Lower limit of the output.</param>
/// <param name="maximum">Upper limit of the output.</param>
public sealed class Integrator(double minimum = double.NegativeInfinity, double maximum = double.PositiveInfinity)
{
    private double _previousInput;
    private bool _initialised;

    /// <summary>Lower limit of the output.</summary>
    public double Minimum { get; set; } = minimum;

    /// <summary>Upper limit of the output.</summary>
    public double Maximum { get; set; } = maximum;

    /// <summary>Current output.</summary>
    public double Output { get; private set; }

    /// <summary>Sets the integrated value.</summary>
    public void Reset(double value)
    {
        Output = Math.Clamp(value, Minimum, Maximum);
        _initialised = false;
    }

    /// <summary>Integrates <paramref name="input"/> over one step unless <paramref name="hold"/> is set.</summary>
    public double Update(double input, double dt, bool hold = false)
    {
        double previous = _initialised ? _previousInput : input;
        _previousInput = input;
        _initialised = true;
        if (!hold)
            Output = Math.Clamp(Output + 0.5 * (input + previous) * dt, Minimum, Maximum);
        return Output;
    }
}
