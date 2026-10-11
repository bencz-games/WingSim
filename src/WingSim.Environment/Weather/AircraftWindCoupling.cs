using WingSim.Core.Mathematics;
using WingSim.Environment.Weather.Shear;
using WingSim.Environment.Weather.Turbulence;

namespace WingSim.Environment.Weather;

/// <summary>
/// Per-aircraft weather state evaluated once per fixed step at the CG: smooth wind from the snapshot,
/// Dryden turbulence (linear and rotational) and the wind-shear F-factor. The flight model adds
/// <see cref="TotalWindNed"/> to the air-velocity computation and subtracts the rotational gust from the
/// angular rate it gives the aerodynamic components (ω_air = ω − ω_g, as JSBSim's FGAuxiliary does).
/// </summary>
/// <remarks>
/// Values are held constant over the four RK4 stages (doc 03 §9.2 item 6: at 240 Hz the aircraft moves
/// 0.3 m per step). Allocation free.
/// </remarks>
public sealed class AircraftWindCoupling
{
    private const double TwentyFeet = 6.096;

    public AircraftWindCoupling(ulong streamId = 0)
    {
        Turbulence = new DrydenTurbulence(TurbulenceSettings.Off.Seed, streamId);
    }

    /// <summary>The aircraft's turbulence filters.</summary>
    public DrydenTurbulence Turbulence { get; }

    /// <summary>F-factor estimator.</summary>
    public FFactorEstimator WindShear { get; } = new();

    /// <summary>Random stream of this aircraft (entity id).</summary>
    public ulong StreamId
    {
        get => Turbulence.Stream;
        set => Turbulence.Stream = value;
    }

    /// <summary>Wingspan b used by the rotational gusts, m.</summary>
    public double Wingspan { get; set; }

    /// <summary>Mean wind plus deterministic features at the CG, NED, m/s.</summary>
    public Vec3d SmoothWindNed { get; private set; }

    /// <summary>Dryden linear gust at the CG, NED, m/s.</summary>
    public Vec3d TurbulenceNed { get; private set; }

    /// <summary>Wind the air velocity is computed against: smooth + turbulence, NED, m/s.</summary>
    public Vec3d TotalWindNed { get; private set; }

    /// <summary>Rotational gust ω_g (p_g, q_g, r_g) in NED-aligned axes, rad/s.</summary>
    public Vec3d GustRateNed { get; private set; }

    /// <summary>Dryden parameters used in the last step.</summary>
    public TurbulenceParameters Parameters { get; private set; }

    /// <summary>Advances the turbulence and the F-factor by one step.</summary>
    /// <param name="weather">Snapshot in force.</param>
    /// <param name="query">Position of the CG.</param>
    /// <param name="groundVelocityNed">Inertial velocity relative to the ground, NED, m/s.</param>
    /// <param name="dt">Step, s.</param>
    public void Update(WeatherSnapshot weather, in WindQuery query, Vec3d groundVelocityNed, double dt)
    {
        var smooth = weather.WindNed(query);
        var airVelocity = groundVelocityNed - smooth;

        var settings = weather.Turbulence;
        var surface = weather.Wind.Surface;
        double gustSigma = surface?.GustSigmaU ?? 0;
        double gustHeight = surface?.ReferenceHeight ?? 10;
        double convective = weather.ConvectiveSigma(query, query.Time) * settings.IntensityScale;
        if (settings.ProbabilityOfExceedanceIndex > 0 || settings.EddyDissipationRate > 0 || gustSigma > 0 || convective > 0)
        {
            double groundMsl = query.AltitudeMsl - query.HeightAboveGround;
            var w20 = weather.Wind.VelocityNed(groundMsl + TwentyFeet, TwentyFeet);
            var p = TurbulenceIntensity.Compute(settings, query.HeightAboveGround, query.AltitudeMsl,
                Math.Sqrt(w20.X * w20.X + w20.Y * w20.Y), gustSigma, gustHeight);
            if (convective > 0)
            {
                // Convection adds independent energy: σ in quadrature, vertical strongest (σ_u,v ≈ 0.8 σ_w in cumulus).
                double cu = 0.8 * convective;
                p = p with
                {
                    SigmaU = Math.Sqrt(p.SigmaU * p.SigmaU + cu * cu),
                    SigmaV = Math.Sqrt(p.SigmaV * p.SigmaV + cu * cu),
                    SigmaW = Math.Sqrt(p.SigmaW * p.SigmaW + convective * convective),
                };
            }
            Parameters = p;
        }
        else
        {
            Parameters = default;
        }

        SmoothWindNed = smooth;
        if (dt > 0)
        {
            // dt = 0 is a probe (trim, derivative extraction): the stochastic and filtered states keep their values
            // (stepping the Dryden filters with dt = 0 produced NaN).
            Turbulence.Seed = settings.Seed;
            Turbulence.Step(dt, airVelocity, Parameters, Wingspan, settings.RotationalGusts);
            WindShear.Update(smooth, airVelocity, dt);
        }
        TurbulenceNed = Turbulence.VelocityNed;
        GustRateNed = Turbulence.AngularRateNed;
        TotalWindNed = smooth + TurbulenceNed;
    }
}
