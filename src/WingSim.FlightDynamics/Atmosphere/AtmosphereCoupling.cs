using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Atmosphere;

/// <summary>
/// Where the air meets the aircraft (JSBSim <c>FGAtmosphere</c> + <c>FGWinds</c> as seen by one FDM): once per step
/// it samples the weather snapshot at the CG (atmosphere, mean wind and features, Dryden turbulence, F-factor) into
/// the <see cref="StepContext"/>, keeps the rotational gust in body axes for the load evaluation, and publishes the
/// <c>weather.*</c> variables and the total air temperature after the step.
/// </summary>
/// <remarks>
/// The wind is applied in <see cref="FlightDynamicsModel.ComputeLoads"/>: the air velocity is the inertial velocity
/// minus <see cref="StepContext.WindNed"/>, and the body rates seen by the air are ω − <see cref="GustRateBody"/>.
/// Values are held constant over the four RK4 stages.
/// </remarks>
public sealed class AtmosphereCoupling
{
    private readonly AircraftWindCoupling _wind = new();
    private VariableBus _bus = null!;
    private VarHandle _tat, _densityAlt, _dewPoint, _humidity, _windFrom, _windSpeed, _windVertical, _fFactor, _fFactorAvg;
    private VarHandle _rwycc, _rwyContaminant, _rwyDepth;

    /// <summary>Creates the coupling for an aircraft of the given wingspan (scale of the rotational gusts).</summary>
    public AtmosphereCoupling(double wingspan) => _wind.Wingspan = wingspan;

    /// <summary>Source of the immutable weather snapshot read at each step boundary (may be shared by several aircraft).</summary>
    public WeatherSystem Weather { get; set; } = new();

    /// <summary>This aircraft's turbulence filters and wind-shear estimator.</summary>
    public AircraftWindCoupling WindCoupling => _wind;

    /// <summary>
    /// Mean wind only: the smooth wind (layers, boundary layer, deterministic features) without the stochastic
    /// Dryden turbulence and rotational gust. Set by the trim solver, which needs repeatable loads to converge
    /// (a trim is an equilibrium of the mean flow; with turbulence on, each evaluation saw a different gust).
    /// </summary>
    public bool MeanWindOnly { get; set; }

    /// <summary>Rotational gust ω_g in body axes for the current step, rad/s.</summary>
    public Vec3d GustRateBody { get; private set; }

    /// <summary>Registers the <c>weather.*</c> outputs and the total and density altitudes.</summary>
    public void Bind(VariableBus bus)
    {
        _bus = bus;
        const string o = "airdata";
        _tat = bus.Register("airdata.tat_c", "°C", 15, o, "Total air temperature (recovery 1)");
        _densityAlt = bus.Register("airdata.density_altitude_ft", "ft", 0, o);
        _dewPoint = bus.Register("weather.dewpoint_c", "°C", -273.15, o, "-273.15 = perfectly dry air");
        _humidity = bus.Register("weather.relative_humidity_pct", "%", 0, o);
        _windFrom = bus.Register("weather.wind_from_deg", "deg", 0, o, "Mean wind at the aircraft, direction from (true)");
        _windSpeed = bus.Register("weather.wind_speed_kt", "kt", 0, o, "Mean wind at the aircraft (no turbulence)");
        _windVertical = bus.Register("weather.wind_vertical_mps", "m/s", 0, o, "Mean vertical wind, + up (microbursts)");
        _fFactor = bus.Register("weather.windshear_f_factor", "", 0, o, "Instantaneous wind-shear F-factor");
        _fFactorAvg = bus.Register("weather.windshear_f_factor_avg", "", 0, o, "F-factor averaged over ~1 km");
        _rwycc = bus.Register("weather.runway_rwycc", "", 6, o, "Default runway condition code, worst third (0-6)");
        _rwyContaminant = bus.Register("weather.runway_contaminant", "", 0, o, "RunwayContaminant enum value, worst third");
        _rwyDepth = bus.Register("weather.runway_contaminant_depth_mm", "mm", 0, o);
    }

    /// <summary>
    /// Samples the weather snapshot at the CG once per step: atmosphere, smooth wind (mean + features),
    /// Dryden turbulence and F-factor. The linear gust goes into <see cref="StepContext.WindNed"/>; the
    /// rotational gust is kept in body axes (<see cref="GustRateBody"/>). <see cref="StepContext.NedToEcef"/> must
    /// already be set. Per-strip spatial gusts are a later step (see <see cref="IWindField"/>).
    /// </summary>
    /// <param name="step">The step's context (NED frame already set; receives the air and the wind).</param>
    /// <param name="state">State at the start of the step.</param>
    /// <param name="altitudeMsl">Orthometric height of the CG (above mean sea level, not the ellipsoid), m.</param>
    /// <param name="heightAboveGround">Height of the CG above the ground below it, m.</param>
    /// <param name="time">Simulation time, s.</param>
    /// <param name="dt">Step length, s.</param>
    public void Sample(StepContext step, in RigidBodyState state, double altitudeMsl, double heightAboveGround, double time, double dt)
    {
        var wx = Weather.Synchronize(time);
        step.Air = wx.Atmosphere.Sample(altitudeMsl);
        var query = new WindQuery(state.PositionEcef, altitudeMsl, heightAboveGround, time, step.NedToEcef);
        // A trim (MeanWindOnly) must not advance the turbulence: it evaluates the model many times at one instant.
        _wind.Update(wx, query, step.NedToEcef.InverseRotate(state.VelocityEcef), MeanWindOnly ? 0 : dt);
        if (MeanWindOnly)
        {
            step.WindNed = _wind.SmoothWindNed;
            GustRateBody = Vec3d.Zero;
            return;
        }
        step.WindNed = _wind.TotalWindNed;
        var bodyToNed = step.NedToEcef.Conjugate() * state.BodyToEcef;
        GustRateBody = bodyToNed.InverseRotate(_wind.GustRateNed);
    }

    /// <summary>Publishes TAT, density altitude, humidity, the mean wind at the aircraft, the F-factor and the runway condition.</summary>
    public void Publish(in AtmosphereSample air, double mach)
    {
        _bus[_tat] = AirDataRelations.TotalAirTemperature(air.Temperature, mach) - Units.CelsiusToKelvinOffset;
        _bus[_densityAlt] = air.DensityAltitude * Units.MetersToFeet;
        _bus[_dewPoint] = air.VaporPressure > 0 ? air.DewPoint - Units.CelsiusToKelvinOffset : -Units.CelsiusToKelvinOffset;
        _bus[_humidity] = air.RelativeHumidity * 100;
        var w = _wind.SmoothWindNed;
        double speed = Math.Sqrt(w.X * w.X + w.Y * w.Y);
        _bus[_windFrom] = speed > 0.01 ? MathUtil.Wrap2Pi(WindProfile.FromDirectionOf(w.X, w.Y)) * MathUtil.RadToDeg : 0;
        _bus[_windSpeed] = speed * Units.MpsToKnots;
        _bus[_windVertical] = -w.Z;
        _bus[_fFactor] = _wind.WindShear.Value;
        _bus[_fFactorAvg] = _wind.WindShear.Averaged;
        var runway = Weather.Snapshot.DefaultRunway.Lowest;
        _bus[_rwycc] = runway.Rwycc;
        _bus[_rwyContaminant] = (int)runway.Contaminant;
        _bus[_rwyDepth] = runway.Depth * 1000;
    }
}
