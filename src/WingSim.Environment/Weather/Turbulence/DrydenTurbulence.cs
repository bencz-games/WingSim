using WingSim.Core.Mathematics;
using WingSim.Environment.Stochastic;

namespace WingSim.Environment.Weather.Turbulence;

/// <summary>
/// MIL-F-8785C / MIL-HDBK-1797 Dryden turbulence for one aircraft: linear gusts u_g, v_g, w_g and
/// rotational gusts p_g, q_g, r_g, generated with an <b>exact discretisation</b> of the shaping filters and
/// a counter-based random stream.
/// </summary>
/// <remarks>
/// <para><b>Spectra</b> (MIL-F-8785C §3.7.2.2; one-sided, ∫₀^∞Φ dω = σ²), τ = L/V:</para>
/// <code>
/// H_u(s) = σ_u·√(2L_u/(πV)) / (1 + τ_u s)
/// H_w(s) = σ_w·√(L_w/(πV)) · (1 + √3·τ_w s) / (1 + τ_w s)²            (v identical with L_v, σ_v)
/// H_p(s) = σ_w·√(0.8/V)·(π/(4b))^⅙ / (L_w^⅓·(1 + (4b/(πV)) s))
/// H_q(s) = −(s/V)/(1 + (4b/(πV)) s) · H_w(s),   H_r(s) = +(s/V)/(1 + (3b/(πV)) s) · H_v(s)
/// </code>
/// <para><b>Signs</b> of q_g and r_g (the specification leaves them convention-dependent): the rotational gust
/// ω_g is defined so that the air-relative rate seen by the airframe is ω_air = ω − ω_g, i.e. the equivalent
/// gust field is W(r) = ω_g × r (body X forward, Y right, Z down). Then q_g = −∂w_g/∂x, r_g = +∂v_g/∂x and,
/// for a frozen field crossed at speed V (Taylor), ∂/∂x = (1/V)·d/dt — hence the signs above. The low-pass
/// factors average the gradient over the airframe as in the specification.</para>
/// <para><b>Discretisation.</b> Each Dryden filter is a unit-variance Gauss–Markov state scaled by σ.
/// u: x ← a·x + √(1 − a²)·n, a = e^(−V·dt/L). v, w: (1 + √3τs)/(1 + τs)² = √3/(1+τs) + (1 − √3)/(1+τs)²
/// realised by the chain x1' = (−x1 + η)/τ, x2' = (x1 − x2)/τ with noise intensity τ, whose stationary
/// covariance is P = [[½, ¼], [¼, ¼]] for <i>every</i> τ; with ρ = dt/τ, a = e^(−ρ): Φ = [[a, 0], [ρa, a]] and the
/// discrete noise covariance Q = P − ΦPΦᵀ: Q11 = (1 − a²)/2, Q12 = (1 − a²(1 + 2ρ))/4,
/// Q22 = (1 − a²(1 + 2ρ + 2ρ²))/4 (doc 03 §4.3, re-derived). The output y = √3·x1 + (1 − √3)·x2 has variance
/// exactly 1 and autocorrelation (1 − ξ/2L)·e^(−ξ/L). Because P does not depend on τ, the variance is exact
/// for any V, L and dt, with no transient when they change — unlike Euler (JSBSim ttMilspec: wrong variance,
/// unstable for dt &gt; τ) or Tustin (JSBSim ttTustin: variance depends on dt/τ).
/// q_g and r_g are a first-order lag of the w_g/v_g samples, discretised exactly for an input that is linear
/// over the step (ramp-invariant), without new noise — as in Yeager (NASA CR-1998-206937) but stable and
/// exact for any dt.</para>
/// <para><b>Axes</b> (doc 03 §4.4): u along the horizontal projection of the air-relative velocity (the
/// direction the aircraft travels through the frozen field), v horizontal to the right, w down; rotated to
/// NED by the air-track angle. (JSBSim uses the mean-wind azimuth, which swaps the longitudinal and lateral
/// spectra in a strong crosswind.) The rotational gusts are rotated the same way and the flight model takes
/// them to body axes.</para>
/// <para><b>Airspeed</b>: V excludes the turbulence itself (feeding the output back into the time constants
/// makes the filters drift — lesson from JSBSim's FGWinds) and is floored at 5 m/s so the air still flows
/// past a parked aircraft.</para>
/// <para><b>Randomness</b>: <see cref="CounterRng"/> keyed by (seed, stream, step counter, channel), so a
/// replay is bit-identical and independent of other aircraft. On the first step the states are drawn from
/// their stationary distribution, so there is no warm-up transient.</para>
/// </remarks>
public sealed class DrydenTurbulence
{
    /// <summary>Floor on the airspeed used in the time constants, m/s.</summary>
    public const double MinimumAirspeed = 5.0;

    private static readonly double Sqrt3 = Math.Sqrt(3.0);

    private ulong _counter;
    private bool _initialized;
    private double _track;
    private double _xu, _xv1, _xv2, _xw1, _xw2, _xp, _zq, _zr;

    /// <summary>Creates the filters for one aircraft.</summary>
    /// <param name="seed">Seed of the scenario's random stream.</param>
    /// <param name="stream">Stream of this aircraft (entity id), so aircraft see independent turbulence.</param>
    public DrydenTurbulence(ulong seed = 0, ulong stream = 0)
    {
        Seed = seed;
        Stream = stream;
    }

    /// <summary>Seed of the random stream (normally <see cref="TurbulenceSettings.Seed"/>).</summary>
    public ulong Seed { get; set; }

    /// <summary>Stream id (aircraft/entity id) so two aircraft never share a sequence.</summary>
    public ulong Stream { get; set; }

    /// <summary>Number of steps taken since the last reset (the random counter).</summary>
    public ulong StepCount => _counter;

    /// <summary>Linear gusts in turbulence axes (along air track, right, down), m/s.</summary>
    public double Ug { get; private set; }

    /// <summary>Lateral linear gust v_g, m/s.</summary>
    public double Vg { get; private set; }

    /// <summary>Vertical linear gust w_g (down), m/s.</summary>
    public double Wg { get; private set; }

    /// <summary>Rotational gusts in turbulence axes, rad/s (ω_air = ω − ω_g).</summary>
    public double Pg { get; private set; }

    /// <summary>Pitch-rate gust q_g, rad/s.</summary>
    public double Qg { get; private set; }

    /// <summary>Yaw-rate gust r_g, rad/s.</summary>
    public double Rg { get; private set; }

    /// <summary>Linear gust velocity (air velocity) in NED, m/s.</summary>
    public Vec3d VelocityNed { get; private set; }

    /// <summary>Rotational gust in NED-aligned axes, rad/s.</summary>
    public Vec3d AngularRateNed { get; private set; }

    /// <summary>Restarts the stream (counter 0) and redraws the states from the stationary distribution.</summary>
    public void Reset()
    {
        _counter = 0;
        _initialized = false;
        _track = 0;
        Ug = Vg = Wg = Pg = Qg = Rg = 0;
        VelocityNed = AngularRateNed = Vec3d.Zero;
    }

    /// <summary>
    /// Advances the filters by one fixed step. Allocation free.
    /// </summary>
    /// <param name="dt">Step, s.</param>
    /// <param name="airVelocityNed">Aircraft velocity relative to the mean (non-turbulent) air, NED, m/s.</param>
    /// <param name="parameters">σ and L at the aircraft.</param>
    /// <param name="wingspan">b, m (≤ 0 disables the rotational gusts).</param>
    /// <param name="rotational">Generate p_g, q_g, r_g.</param>
    public void Step(double dt, Vec3d airVelocityNed, in TurbulenceParameters parameters, double wingspan, bool rotational = true)
    {
        ulong k = _counter++;
        double horizontal = Math.Sqrt(airVelocityNed.X * airVelocityNed.X + airVelocityNed.Y * airVelocityNed.Y);
        if (horizontal > 0.5)
            _track = Math.Atan2(airVelocityNed.Y, airVelocityNed.X);
        if (parameters.IsZero)
        {
            Ug = Vg = Wg = Pg = Qg = Rg = 0;
            VelocityNed = AngularRateNed = Vec3d.Zero;
            return;
        }

        double v = Math.Max(airVelocityNed.Length, MinimumAirspeed);
        bool rot = rotational && wingspan > 0;
        double b = wingspan;

        if (!_initialized)
        {
            // Stationary start: x ~ N(0, 1); (x1, x2) ~ N(0, P) with chol(P) = [[√½, 0], [√⅛, √⅛]].
            const double c1 = 0.70710678118654752, c2 = 0.35355339059327376;
            _xu = Normal(k, 16);
            double n1 = Normal(k, 17), n2 = Normal(k, 18);
            _xv1 = c1 * n1;
            _xv2 = c2 * (n1 + n2);
            n1 = Normal(k, 19);
            n2 = Normal(k, 20);
            _xw1 = c1 * n1;
            _xw2 = c2 * (n1 + n2);
            _xp = Normal(k, 21);
            _initialized = true;
            Ug = parameters.SigmaU * _xu;
            Vg = parameters.SigmaV * (Sqrt3 * _xv1 + (1 - Sqrt3) * _xv2);
            Wg = parameters.SigmaW * (Sqrt3 * _xw1 + (1 - Sqrt3) * _xw2);
            _zq = Wg;
            _zr = Vg;
            Pg = rot ? SigmaP(parameters.SigmaW, parameters.LengthW, b) * _xp : 0;
            Qg = Rg = 0;
            Publish();
            return;
        }

        double wPrev = Wg, vPrev = Vg;

        // u: first order.
        double rhoU = v * dt / parameters.LengthU;
        _xu = Math.Exp(-rhoU) * _xu + Math.Sqrt(TailOfExponential(1, 2 * rhoU)) * Normal(k, 0);

        // v, w: second order (Dryden transverse).
        SecondOrderStep(v * dt / parameters.LengthV, ref _xv1, ref _xv2, Normal(k, 1), Normal(k, 2));
        SecondOrderStep(v * dt / parameters.LengthW, ref _xw1, ref _xw2, Normal(k, 3), Normal(k, 4));

        Ug = parameters.SigmaU * _xu;
        Vg = parameters.SigmaV * (Sqrt3 * _xv1 + (1 - Sqrt3) * _xv2);
        Wg = parameters.SigmaW * (Sqrt3 * _xw1 + (1 - Sqrt3) * _xw2);

        if (rot)
        {
            double tauPq = 4 * b / (Math.PI * v);
            double rhoP = dt / tauPq;
            _xp = Math.Exp(-rhoP) * _xp + Math.Sqrt(TailOfExponential(1, 2 * rhoP)) * Normal(k, 5);
            Pg = SigmaP(parameters.SigmaW, parameters.LengthW, b) * _xp;

            _zq = RampInvariantLag(_zq, wPrev, Wg, rhoP);
            Qg = -Math.PI / (4 * b) * (Wg - _zq);

            double rhoR = dt * Math.PI * v / (3 * b);
            _zr = RampInvariantLag(_zr, vPrev, Vg, rhoR);
            Rg = Math.PI / (3 * b) * (Vg - _zr);
        }
        else
        {
            Pg = Qg = Rg = 0;
            _zq = Wg;
            _zr = Vg;
        }
        Publish();
    }

    /// <summary>
    /// σ_p of MIL-F-8785C: ∫₀^∞ |H_p|² dω = σ_w²·0.1π²·(πL_w/(4b))^⅓ / (b·L_w).
    /// (Yeager's 1.9σ_w/√(L_w·b) is a different curve fit, ~25 % higher for a 737 at altitude.)
    /// </summary>
    public static double SigmaP(double sigmaW, double lengthW, double wingspan) =>
        sigmaW * Math.Sqrt(0.1 * Math.PI * Math.PI * Math.Cbrt(Math.PI * lengthW / (4 * wingspan)) / (wingspan * lengthW));

    /// <summary>
    /// G_n(x) = 1 − e^(−x)·Σ_{k&lt;n} x^k/k! (regularised lower incomplete gamma P(n, x)), computed without
    /// cancellation for small x: the noise covariances of the exact discretisation are G_1, G_2, G_3 of 2ρ
    /// and are O(ρ), O(ρ²), O(ρ³) at 240 Hz.
    /// </summary>
    public static double TailOfExponential(int n, double x)
    {
        if (x <= 0)
            return 0;
        if (x > 0.5)
        {
            double s = 0, t = 1;
            for (int k = 0; k < n; k++)
            {
                s += t;
                t *= x / (k + 1);
            }
            return 1 - Math.Exp(-x) * s;
        }
        double term = 1;
        for (int k = 1; k <= n; k++)
            term *= x / k;
        double sum = 0;
        int j = n;
        do
        {
            sum += term;
            j++;
            term *= x / j;
        }
        while (term > 1e-18 * sum);
        return Math.Exp(-x) * sum;
    }

    private static void SecondOrderStep(double rho, ref double x1, ref double x2, double n1, double n2)
    {
        double a = Math.Exp(-rho);
        double x = 2 * rho;
        double q11 = 0.5 * TailOfExponential(1, x);
        double q12 = 0.25 * TailOfExponential(2, x);
        double q22 = 0.25 * TailOfExponential(3, x);
        double c11 = Math.Sqrt(q11);
        double c21 = q12 / c11;
        double c22 = Math.Sqrt(Math.Max(q22 - c21 * c21, 0));
        double nx1 = a * x1 + c11 * n1;
        double nx2 = rho * a * x1 + a * x2 + c21 * n1 + c22 * n2;
        x1 = nx1;
        x2 = nx2;
    }

    /// <summary>Exact step of τz' = u − z for u varying linearly from u0 to u1 over the step (ρ = dt/τ).</summary>
    private static double RampInvariantLag(double z, double u0, double u1, double rho)
    {
        double oneMinusA = TailOfExponential(1, rho);
        return (1 - oneMinusA) * z + oneMinusA * u0 + (u1 - u0) * (1 - oneMinusA / rho);
    }

    private double Normal(ulong counter, ulong channel) => CounterRng.Normal(Seed, Stream, counter, channel);

    private void Publish()
    {
        double c = Math.Cos(_track), s = Math.Sin(_track);
        VelocityNed = new Vec3d(c * Ug - s * Vg, s * Ug + c * Vg, Wg);
        AngularRateNed = new Vec3d(c * Pg - s * Qg, s * Pg + c * Qg, Rg);
    }
}
