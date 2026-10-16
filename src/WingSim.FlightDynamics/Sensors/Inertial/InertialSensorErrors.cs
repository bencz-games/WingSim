using WingSim.Core.Mathematics;
using WingSim.Environment.Stochastic;

namespace WingSim.FlightDynamics.Sensors.Inertial;

/// <summary>
/// The errors of a gyro and accelerometer triad (research 14 A4 §4.1): turn-on biases, scale factors and axis
/// misalignments drawn once from the seed (1σ of <see cref="InertialErrorDefinition"/>), plus the white-noise random
/// walks of every interval, all from the counter-based generator so a replay is bit-identical. Applied to the ideal
/// increments: Δθ_m = (I + S_g + M_g)·Δθ + b_g·dt + n_θ, Δv_m = (I + S_a + M_a)·Δv + b_a·dt + n_v.
/// </summary>
public sealed class InertialSensorErrors
{
    private const double DegPerHour = Math.PI / 180 / 3600;
    private const double MicroG = 9.80665e-6;
    private readonly ulong _seed;
    private readonly double _arw, _vrw;
    private ulong _counter;

    /// <summary>Draws the turn-on errors of one unit.</summary>
    /// <param name="def">1σ error figures.</param>
    /// <param name="seed">Seed of the unit.</param>
    public InertialSensorErrors(InertialErrorDefinition def, ulong seed)
    {
        _seed = seed;
        GyroBias = Draw(0, def.GyroBiasDegPerHour * DegPerHour);
        AccelBias = Draw(3, def.AccelBiasMicroG * MicroG);
        GyroScale = Draw(6, def.GyroScaleFactorPpm * 1e-6);
        AccelScale = Draw(9, def.AccelScaleFactorPpm * 1e-6);
        var mg = Draw(12, def.MisalignmentMicroRad * 1e-6);
        var ma = Draw(15, def.MisalignmentMicroRad * 1e-6);
        GyroMisalignment = Mat3d.Skew(mg);
        AccelMisalignment = Mat3d.Skew(ma);
        _arw = def.GyroRandomWalkDegPerRootHour * Math.PI / 180 / 60;
        _vrw = def.AccelNoiseMicroGPerRootHz * MicroG;
    }

    private Vec3d Draw(ulong channel, double sigma) => new(
        sigma * CounterRng.Normal(_seed, 0xA4, 0, channel),
        sigma * CounterRng.Normal(_seed, 0xA4, 0, channel + 1),
        sigma * CounterRng.Normal(_seed, 0xA4, 0, channel + 2));

    /// <summary>Gyro bias, rad/s.</summary>
    public Vec3d GyroBias { get; set; }

    /// <summary>Accelerometer bias, m/s².</summary>
    public Vec3d AccelBias { get; set; }

    /// <summary>Gyro scale-factor errors (fraction).</summary>
    public Vec3d GyroScale { get; set; }

    /// <summary>Accelerometer scale-factor errors (fraction).</summary>
    public Vec3d AccelScale { get; set; }

    /// <summary>Gyro axis misalignment (small-angle skew matrix).</summary>
    public Mat3d GyroMisalignment { get; set; }

    /// <summary>Accelerometer axis misalignment (small-angle skew matrix).</summary>
    public Mat3d AccelMisalignment { get; set; }

    /// <summary>An extra gyro bias injected by a failure, rad/s.</summary>
    public Vec3d FailureGyroBias { get; set; }

    /// <summary>Turns the random walks off (deterministic error studies).</summary>
    public bool NoiseOff { get; set; }

    /// <summary>Corrupts the ideal increments of one interval.</summary>
    /// <param name="deltaTheta">Ideal Δθ, rad, replaced by the measured one.</param>
    /// <param name="deltaV">Ideal Δv, m/s, replaced by the measured one.</param>
    /// <param name="dt">Interval, s.</param>
    public void Apply(ref Vec3d deltaTheta, ref Vec3d deltaV, double dt)
    {
        ulong n = ++_counter;
        var dth = deltaTheta + Vec3d.Scale(GyroScale, deltaTheta) + GyroMisalignment * deltaTheta + (GyroBias + FailureGyroBias) * dt;
        var dv = deltaV + Vec3d.Scale(AccelScale, deltaV) + AccelMisalignment * deltaV + AccelBias * dt;
        if (!NoiseOff)
        {
            double sa = _arw * Math.Sqrt(dt), sv = _vrw * Math.Sqrt(dt);
            dth += new Vec3d(sa * CounterRng.Normal(_seed, 0xA5, n, 0), sa * CounterRng.Normal(_seed, 0xA5, n, 1),
                sa * CounterRng.Normal(_seed, 0xA5, n, 2));
            dv += new Vec3d(sv * CounterRng.Normal(_seed, 0xA5, n, 3), sv * CounterRng.Normal(_seed, 0xA5, n, 4),
                sv * CounterRng.Normal(_seed, 0xA5, n, 5));
        }
        deltaTheta = dth;
        deltaV = dv;
    }

    /// <summary>Restarts the noise sequence (a reset flight repeats the same noise).</summary>
    public void ResetNoise() => _counter = 0;
}
