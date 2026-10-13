namespace WingSim.FlightDynamics.Structures;

/// <summary>
/// One mass-normalised structural mode <c>q̈ + 2ζω·q̇ + ω²·q = Q</c> advanced with the exact zero-order-hold
/// discretisation <c>x(n+1) = A·x(n) + B·Q(n)</c>, <c>A = e^{F·dt}</c>, <c>B = F⁻¹(A − I)·[0; 1]</c>,
/// <c>F = [[0, 1], [−ω², −2ζω]]</c> (Franklin, Powell &amp; Workman, <i>Digital Control of Dynamic
/// Systems</i>, §4.3; recommended in docs/research/04 §1.6).
/// <para>
/// Exact for a force held constant over the step, so it is unconditionally stable and free of numerical
/// damping or phase error whatever <c>ω·dt</c> is (a 40 Hz torsion mode at 240 Hz is as accurate as the
/// 2.5 Hz bending mode). Six multiplications per step; the coefficients depend only on ω, ζ and dt.
/// </para>
/// </summary>
public struct ModalOscillator
{
    private double _a11, _a12, _a21, _a22, _b1, _b2;

    /// <summary>Modal displacement q.</summary>
    public double Displacement { get; set; }

    /// <summary>Modal velocity q̇.</summary>
    public double Velocity { get; set; }

    public double Omega { get; private set; }
    public double Zeta { get; private set; }

    /// <summary>Kinetic + strain energy of the mass-normalised mode, ½(q̇² + ω²q²).</summary>
    public readonly double Energy => 0.5 * (Velocity * Velocity + Omega * Omega * Displacement * Displacement);

    /// <summary>Pre-computes the transition matrix for an underdamped mode (0 ≤ ζ &lt; 1, ω &gt; 0).</summary>
    public void Configure(double omega, double zeta, double dt)
    {
        if (!(omega > 0) || !(dt > 0))
            throw new ArgumentOutOfRangeException(nameof(omega), "Mode frequency and time step must be positive.");
        zeta = Math.Clamp(zeta, 0, 0.99);
        Omega = omega;
        Zeta = zeta;

        double sigma = zeta * omega;
        double wd = omega * Math.Sqrt(1 - zeta * zeta);
        double decay = Math.Exp(-sigma * dt);
        double cos = Math.Cos(wd * dt), sin = Math.Sin(wd * dt);
        _a11 = decay * (cos + sigma / wd * sin);
        _a12 = decay * sin / wd;
        _a21 = -decay * omega * omega / wd * sin;
        _a22 = decay * (cos - sigma / wd * sin);
        _b1 = (1 - _a11) / (omega * omega);
        _b2 = _a12;
    }

    /// <summary>Advances one step with the generalised force <paramref name="force"/> held constant.</summary>
    public void Step(double force)
    {
        double q = Displacement, v = Velocity;
        Displacement = _a11 * q + _a12 * v + _b1 * force;
        Velocity = _a21 * q + _a22 * v + _b2 * force;
    }
}
