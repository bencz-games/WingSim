using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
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
/// <para>The wind is applied in <see cref="FlightDynamicsModel.ComputeLoads"/>: the air velocity is the inertial velocity
/// minus <see cref="StepContext.WindNed"/>, and the body rates seen by the air are ω − <see cref="GustRateBody"/>.
/// Values are held constant over the four RK4 stages.</para>
/// <para>With a 4D weather field in the snapshot (<see cref="WeatherSnapshot.Field"/>, research 14 B1) the air and the
/// mean wind come from this aircraft's <see cref="FieldColumnCache"/> at its own position instead of the snapshot's
/// single column; turbulence, features and clouds are added the same way. JSBSim's <c>FGAtmosphere</c>/<c>FGWinds</c>
/// hold one column and one wind for the whole simulation.</para>
/// </remarks>
public sealed class AtmosphereCoupling
{
    private readonly AircraftWindCoupling _wind = new();
    private readonly FieldColumnCache _field = new();
    private VariableBus _bus = null!;
    private VarHandle _tat, _densityAlt, _dewPoint, _humidity, _windFrom, _windSpeed, _windVertical, _fFactor, _fFactorAvg;
    private VarHandle _rwycc, _rwyContaminant, _rwyDepth;
    private VarHandle _source, _fieldAge, _fieldStale, _isaDeviation, _localQnh;
    private VarHandle _rainRate, _hailRate, _snowRate, _fallSpeed;
    private double _latitude, _longitude, _altitudeMsl, _heightAboveGround, _time;
    private WeatherSnapshot _snapshot = WeatherSnapshot.Standard;
    private bool _usedField;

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

    /// <summary>This aircraft's cache of the weather field's column (idle without a field).</summary>
    public FieldColumnCache FieldCache => _field;

    /// <summary>Rotational gust ω_g in body axes for the current step, rad/s.</summary>
    public Vec3d GustRateBody { get; private set; }

    /// <summary>A new flight: the wind coupling's filters and stream, the weather field's column cache, nothing sampled yet.</summary>
    public void Reset()
    {
        _wind.Reset();
        _field.Reset();
        _usedField = false;
        _snapshot = WeatherSnapshot.Standard;
        _latitude = _longitude = _altitudeMsl = _heightAboveGround = _time = 0;
        GustRateBody = Vec3d.Zero;
    }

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
        _source = bus.Register("weather.source", "", 0, o, "Weather at the aircraft: 0 scenario column, 1 GFS field, 2 ECMWF field");
        _fieldAge = bus.Register("weather.field_age_h", "h", 0, o, "Hours since the weather field's model analysis");
        _fieldStale = bus.Register("weather.field_stale", "", 0, o, "1 = the field is held frozen (no newer data) or extended past its edge");
        _isaDeviation = bus.Register("weather.isa_deviation_c", "°C", 0, o, "Static air temperature minus ISA at the pressure altitude");
        _localQnh = bus.Register("weather.qnh_local_hpa", "hPa", 1013.25, o, "QNH a station on the ground below the aircraft would report");
        _rainRate = bus.Register("weather.rain_rate_mmh", "mm/h", 0, o, "Liquid precipitation falling at the aircraft (rain, drizzle, freezing rain; area mean)");
        _hailRate = bus.Register("weather.hail_rate_mmh", "mm/h", 0, o, "Hail and ice pellets falling at the aircraft, liquid equivalent");
        _snowRate = bus.Register("weather.snow_rate_mmh", "mm/h", 0, o, "Snow and snow grains falling at the aircraft, liquid equivalent");
        _fallSpeed = bus.Register("weather.precip_fall_speed_mps", "m/s", 0, o, "Typical fall speed of the hydrometeors at the aircraft");
    }

    /// <summary>
    /// Samples the weather snapshot at the CG once per step: atmosphere, smooth wind (mean + features),
    /// Dryden turbulence and F-factor. The linear gust goes into <see cref="StepContext.WindNed"/>; the
    /// rotational gust is kept in body axes (<see cref="GustRateBody"/>). <see cref="StepContext.NedToEcef"/> must
    /// already be set. Per-strip spatial gusts are a later step (see <see cref="IWindField"/>).
    /// </summary>
    /// <param name="step">The step's context (NED frame already set; receives the air and the wind).</param>
    /// <param name="state">State at the start of the step.</param>
    /// <param name="latitude">Geodetic latitude of the CG, rad (the weather field is sampled there).</param>
    /// <param name="longitude">Longitude of the CG, rad.</param>
    /// <param name="altitudeMsl">Orthometric height of the CG (above mean sea level, not the ellipsoid), m.</param>
    /// <param name="heightAboveGround">Height of the CG above the ground below it, m.</param>
    /// <param name="time">Simulation time, s.</param>
    /// <param name="dt">Step length, s.</param>
    public void Sample(StepContext step, in RigidBodyState state, double latitude, double longitude, double altitudeMsl, double heightAboveGround,
        double time, double dt)
    {
        var wx = Weather.Synchronize(time);
        _snapshot = wx;
        _latitude = latitude;
        _longitude = longitude;
        _altitudeMsl = altitudeMsl;
        _heightAboveGround = heightAboveGround;
        _time = time;
        var query = new WindQuery(state.PositionEcef, altitudeMsl, heightAboveGround, time, step.NedToEcef);
        var groundVelocityNed = step.NedToEcef.InverseRotate(state.VelocityEcef);
        // A trim (MeanWindOnly) must not advance the turbulence: it evaluates the model many times at one instant.
        double turbulenceDt = MeanWindOnly ? 0 : dt;
        if (wx.Field is { } field)
        {
            var air = _field.Sample(field, latitude, longitude, altitudeMsl, heightAboveGround, time);
            step.Air = air.Air;
            var column = _field.Column!;
            _wind.Update(wx, query, groundVelocityNed, turbulenceDt, air.WindNed, column.Wind, column.Atmosphere);
            _usedField = true;
        }
        else
        {
            step.Air = wx.Atmosphere.Sample(altitudeMsl);
            _wind.Update(wx, query, groundVelocityNed, turbulenceDt);
            if (_usedField)
            {
                _field.Reset();
                _usedField = false;
            }
        }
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

        _bus[_isaDeviation] = air.Temperature - StandardAtmosphere.Temperature(StandardAtmosphere.PressureAltitude(air.Pressure));
        double groundMsl = _altitudeMsl - _heightAboveGround;
        if (_snapshot.Field is { } field && _usedField)
        {
            _bus[_source] = (int)field.Field.Source;
            _bus[_fieldAge] = field.AgeHours(_time);
            _bus[_fieldStale] = field.IsStale(_time) || _field.Clamped ? 1 : 0;
            _bus[_localQnh] = _field.LocalQnh(_latitude, _longitude, groundMsl, _time) / Units.HectopascalToPascal;
        }
        else
        {
            _bus[_source] = (int)WeatherFieldSource.Scenario;
            _bus[_fieldAge] = 0;
            _bus[_fieldStale] = 0;
            _bus[_localQnh] = _snapshot.Atmosphere.Qnh(groundMsl) / Units.HectopascalToPascal;
        }
        PublishPrecipitation();
    }

    /// <summary>
    /// The precipitation the aircraft flies through: the medium's rate below the precipitating cloud's base and inside
    /// that cloud up to its top, where the drops form (virga fades out towards the ground as its extinction does), split
    /// by kind. An area mean: a shower's shaft is not resolved (backlog 08). The sound of rain and hail on the airframe
    /// reads it.
    /// </summary>
    private void PublishPrecipitation()
    {
        double rain = 0, hail = 0, snow = 0, fall = 0;
        var medium = _snapshot.Medium;
        if (medium.Precipitation is { } p)
        {
            // The precipitating layer's top: the volumetric layer whose base the precipitation falls from.
            double top = p.BaseMsl;
            if (_snapshot.Clouds is { } clouds)
            {
                foreach (var layer in clouds.Volumetric)
                {
                    if (Math.Abs(layer.BaseMsl - p.BaseMsl) < 50)
                        top = Math.Max(top, layer.TopMsl);
                }
            }
            double share = 0;
            if (_altitudeMsl <= top)
            {
                double extinction = medium.PrecipitationExtinctionAt(Math.Min(_altitudeMsl, p.BaseMsl));
                share = p.Extinction > 0 ? Math.Clamp(extinction / p.Extinction, 0, 1) : 0;
            }
            double rate = p.RateMmPerHour * share;
            switch (p.Type)
            {
                case PrecipitationType.Hail:
                case PrecipitationType.IcePellets:
                    hail = rate;
                    break;
                case PrecipitationType.Snow:
                case PrecipitationType.SnowGrains:
                    snow = rate;
                    break;
                case PrecipitationType.RainAndSnow:
                    rain = 0.5 * rate;
                    snow = 0.5 * rate;
                    break;
                default:
                    rain = rate;
                    break;
            }
            fall = rate > 0 ? p.FallSpeed : 0;
        }
        _bus[_rainRate] = rain;
        _bus[_hailRate] = hail;
        _bus[_snowRate] = snow;
        _bus[_fallSpeed] = fall;
    }
}
