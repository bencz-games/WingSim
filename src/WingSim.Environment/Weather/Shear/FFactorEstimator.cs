using WingSim.Core.Mathematics;
using WingSim.Core.Units;

namespace WingSim.Environment.Weather.Shear;

/// <summary>
/// Wind-shear hazard index (F-factor) along the aircraft's path:
/// F = (dW_x/dt)/g − W_h/V, with W_x the tailwind component along the horizontal air track and W_h the
/// vertical wind (+ up). F &gt; 0 means the air mass is taking energy from the aircraft; reactive and
/// predictive systems alert when F averaged over about 1 km exceeds ≈ 0.1–0.13 (Bowles, NASA Langley
/// wind-shear programme; FAA AC 120-41; doc 03 §3.5). The 737 PWS/GPWS "WINDSHEAR" logic belongs to package scripts that read
/// the published values.
/// </summary>
/// <remarks>
/// dW_x/dt is the rate experienced by the aircraft (advection along the path plus local change), taken as
/// the finite difference of the smooth (non-turbulent) wind sampled at the aircraft on consecutive steps.
/// The average is a first-order filter whose time constant spans <see cref="AveragingDistance"/> of flight.
/// </remarks>
public sealed class FFactorEstimator
{
    private Vec3d _previousWind;
    private bool _hasPrevious;

    /// <summary>Distance over which the averaged F-factor is computed, m.</summary>
    public double AveragingDistance { get; set; } = 1000.0;

    /// <summary>Instantaneous F-factor.</summary>
    public double Value { get; private set; }

    /// <summary>F-factor averaged over ≈ <see cref="AveragingDistance"/>.</summary>
    public double Averaged { get; private set; }

    /// <summary>Tailwind component along the air track, m/s.</summary>
    public double Tailwind { get; private set; }

    /// <summary>Clears the filters (new flight or teleport).</summary>
    public void Reset()
    {
        _hasPrevious = false;
        Value = Averaged = Tailwind = 0;
    }

    /// <param name="smoothWindNed">Mean + deterministic features at the aircraft (no turbulence), NED, m/s.</param>
    /// <param name="airVelocityNed">Aircraft velocity relative to that air, NED, m/s.</param>
    /// <param name="dt">Step, s.</param>
    public void Update(Vec3d smoothWindNed, Vec3d airVelocityNed, double dt)
    {
        double horizontal = Math.Sqrt(airVelocityNed.X * airVelocityNed.X + airVelocityNed.Y * airVelocityNed.Y);
        double v = airVelocityNed.Length;
        if (!_hasPrevious || horizontal < 10 || dt <= 0)
        {
            _previousWind = smoothWindNed;
            _hasPrevious = true;
            Value = 0;
            Averaged += (0 - Averaged) * Math.Min(1, dt);
            return;
        }
        double dirN = airVelocityNed.X / horizontal, dirE = airVelocityNed.Y / horizontal;
        var dWdt = (smoothWindNed - _previousWind) / dt;
        Tailwind = smoothWindNed.X * dirN + smoothWindNed.Y * dirE;
        double dWxdt = dWdt.X * dirN + dWdt.Y * dirE;
        double wUp = -smoothWindNed.Z;
        Value = dWxdt / Units.StandardGravity - wUp / v;
        double tau = AveragingDistance / v;
        Averaged += (Value - Averaged) * (1 - Math.Exp(-dt / tau));
        _previousWind = smoothWindNed;
    }
}
