using System.Text.Json;
using WingSim.Aircraft.Aerodynamics;
using WingSim.Aircraft.Packages;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.Aircraft.FlightModel;

/// <summary>
/// Assembles the components of <c>flight_model.json</c> into one force model for the rigid-body
/// integrator, provides the per-step environment and publishes air data (the "standard variables"
/// every instrument, script and UI can rely on regardless of the aircraft).
/// </summary>
public sealed class AircraftFlightModel : IForceModel
{
    private readonly List<FlightComponent> _components;
    private readonly StepContext _step = new();
    private VariableBus _bus = null!;
    private Vec3d _lastSpecificForceBody;

    // Weather coupling (workstream C): per-aircraft turbulence/F-factor state and the rotational gust in
    // body axes, held constant over the RK4 stages of a step.
    private readonly AircraftWindCoupling _wind = new();
    private Vec3d _gustRateBody;
    private VarHandle _tat, _densityAlt, _dewPoint, _humidity, _windFrom, _windSpeed, _windVertical, _fFactor, _fFactorAvg;
    private VarHandle _rwycc, _rwyContaminant, _rwyDepth;

    // Standard outputs.
    private VarHandle _tas, _ias, _mach, _alpha, _beta, _altFt, _altMsl, _agl, _vs, _oat, _qbar;
    private VarHandle _pitch, _roll, _heading, _track, _gs, _nz, _p, _q, _r, _lat, _lon, _baro, _groundSpeed;

    public AircraftFlightModel(FlightModelDocument document, ComponentRegistry registry)
    {
        Document = document;
        Mass = new MassModel(document.Mass);
        _components = document.Components.Select(registry.Create).ToList();
        foreach (var surface in _components.OfType<AeroSurfaceComponent>())
            surface.ResolveDownwashSource(_components);
        foreach (var beam in _components.OfType<Structures.StructureBeamComponent>())
            beam.ResolveLoadSource(_components);
        _wind.Wingspan = document.Reference.Span;
    }

    public static AircraftFlightModel Load(string path, ComponentRegistry? registry = null)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var doc = JsonSerializer.Deserialize(stream, FlightModelJsonContext.Default.FlightModelDocument)
                      ?? throw new PackageException($"{path}: empty document.");
            return new AircraftFlightModel(doc, registry ?? ComponentRegistry.CreateDefault());
        }
        catch (JsonException ex)
        {
            throw new PackageException($"{path}: {ex.Message}", ex);
        }
    }

    public FlightModelDocument Document { get; }
    public MassModel Mass { get; }
    public IReadOnlyList<FlightComponent> Components => _components;

    /// <summary>Clears every component's latched damage (new flight).</summary>
    public void Repair()
    {
        foreach (var component in _components)
            component.Repair();
    }

    /// <summary>Atmosphere front end (forwards to <see cref="Weather"/>).</summary>
    public AtmosphereModel Atmosphere
    {
        get => Weather.Atmosphere;
        set => Weather.Atmosphere = value;
    }

    /// <summary>Wind front end (forwards to <see cref="Weather"/>).</summary>
    public WindModel Wind
    {
        get => Weather.Wind;
        set => Weather.Wind = value;
    }

    /// <summary>Source of the immutable weather snapshot read at each step boundary (may be shared).</summary>
    public WeatherSystem Weather { get; set; } = new();

    /// <summary>This aircraft's turbulence filters and wind-shear estimator.</summary>
    public AircraftWindCoupling WindCoupling => _wind;

    public IGroundProvider Ground { get; set; } = null!;

    public StepContext CurrentStep => _step;

    public T Component<T>(string name) where T : FlightComponent =>
        _components.OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new KeyNotFoundException($"No {typeof(T).Name} named '{name}'.");

    public void Bind(VariableBus bus)
    {
        _bus = bus;
        Mass.Bind(bus);
        foreach (var c in _components)
            c.Bind(bus);

        const string o = "airdata";
        _tas = bus.Register("airdata.tas_mps", "m/s", 0, o);
        _ias = bus.Register("airdata.ias_kt", "kt", 0, o);
        _mach = bus.Register("airdata.mach", "", 0, o);
        _alpha = bus.Register("airdata.alpha_deg", "deg", 0, o);
        _beta = bus.Register("airdata.beta_deg", "deg", 0, o);
        _altFt = bus.Register("airdata.altitude_ft", "ft", 0, o, "Indicated altitude for the altimeter setting");
        _altMsl = bus.Register("airdata.altitude_msl_m", "m", 0, o, "True altitude");
        _agl = bus.Register("airdata.height_agl_m", "m", 0, o);
        _vs = bus.Register("airdata.vs_fpm", "ft/min", 0, o);
        _oat = bus.Register("airdata.oat_c", "°C", 15, o);
        _qbar = bus.Register("airdata.qbar_pa", "Pa", 0, o);
        _baro = bus.Register("controls.altimeter_hpa", "hPa", 1013.25, "package", "Altimeter setting");
        _pitch = bus.Register("attitude.pitch_deg", "deg", 0, o);
        _roll = bus.Register("attitude.roll_deg", "deg", 0, o);
        _heading = bus.Register("attitude.heading_deg", "deg", 0, o, "True heading");
        _track = bus.Register("motion.track_deg", "deg", 0, o);
        _gs = bus.Register("motion.groundspeed_kt", "kt", 0, o);
        _groundSpeed = bus.Register("gear.ground_speed_mps", "m/s", 0, o);
        _nz = bus.Register("motion.load_factor", "g", 1, o);
        _p = bus.Register("motion.p_dps", "deg/s", 0, o);
        _q = bus.Register("motion.q_dps", "deg/s", 0, o);
        _r = bus.Register("motion.r_dps", "deg/s", 0, o);
        _lat = bus.Register("position.lat_deg", "deg", 0, o);
        _lon = bus.Register("position.lon_deg", "deg", 0, o);
        BindWeather(bus);
    }

    // ---- Weather coupling (workstream C) -------------------------------------------------------------

    private void BindWeather(VariableBus bus)
    {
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
    /// Mean wind only: the smooth wind (layers, boundary layer, deterministic features) without the stochastic
    /// Dryden turbulence and rotational gust. Set by the trim solver, which needs repeatable loads to converge
    /// (a trim is an equilibrium of the mean flow; with turbulence on, each evaluation saw a different gust).
    /// </summary>
    public bool MeanWindOnly { get; set; }

    /// <summary>
    /// Samples the weather snapshot at the CG once per step: atmosphere, smooth wind (mean + features),
    /// Dryden turbulence and F-factor. The linear gust goes into <see cref="StepContext.WindNed"/>; the
    /// rotational gust is kept in body axes and subtracted from the angular rate in <see cref="ComputeLoads"/>.
    /// Per-strip spatial gusts are a later step (see <see cref="IWindField"/>).
    /// </summary>
    private void SampleWeather(in RigidBodyState state, in GeodeticPosition geo, double heightAboveGround, double time, double dt)
    {
        var wx = Weather.Synchronize(time);
        _step.Air = wx.Atmosphere.Sample(geo.Height);
        var query = new WindQuery(state.PositionEcef, geo.Height, heightAboveGround, time, _step.NedToEcef);
        // A trim (MeanWindOnly) must not advance the turbulence: it evaluates the model many times at one instant.
        _wind.Update(wx, query, _step.NedToEcef.InverseRotate(state.VelocityEcef), MeanWindOnly ? 0 : dt);
        if (MeanWindOnly)
        {
            _step.WindNed = _wind.SmoothWindNed;
            _gustRateBody = Vec3d.Zero;
            return;
        }
        _step.WindNed = _wind.TotalWindNed;
        var bodyToNed = _step.NedToEcef.Conjugate() * state.BodyToEcef;
        _gustRateBody = bodyToNed.InverseRotate(_wind.GustRateNed);
    }

    private void PublishWeather(double mach)
    {
        var air = _step.Air;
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

    // ---------------------------------------------------------------------------------------------------

    /// <summary>Prepares the environment and slow component dynamics for the coming step.</summary>
    public void BeginStep(in RigidBodyState state, double time, double dt)
    {
        Mass.SyncFromBus();
        var geo = state.Geodetic;
        var groundBelow = Ground.Query(state.PositionEcef);
        _step.Dt = dt;
        _step.Time = time;
        _step.AltitudeMsl = geo.Height;
        _step.HeightAboveGround = groundBelow.HeightAboveGround;
        _step.NedToEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
        SampleWeather(state, geo, groundBelow.HeightAboveGround, time, dt);
        _step.Cg = Mass.Cg;
        _step.Mass = Mass.Properties.Mass;
        _step.InverseInertia = Mass.Properties.InverseInertia;
        _step.TrueAirspeed = (state.VelocityEcef - _step.NedToEcef.Rotate(_step.WindNed)).Length;
        _step.Ground = Ground;
        foreach (var c in _components)
            c.PreStep(_step, state);
    }

    public Wrench ComputeLoads(in RigidBodyState state, double time, bool isFirstStage)
    {
        var windEcef = _step.NedToEcef.Rotate(_step.WindNed);
        var airVelocityBody = state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef);
        // Rotational gust: the airframe sees the air rotating at ω_air = ω − ω_g (JSBSim FGAuxiliary vAeroPQR).
        var ctx = new LoadContext(state, _step, airVelocityBody, state.AngularVelocityRelativeToEarthBody - _gustRateBody);
        var loads = new Wrench();
        foreach (var c in _components)
            c.AddLoads(ctx, ref loads, isFirstStage);
        if (isFirstStage)
            _lastSpecificForceBody = loads.Force / Mass.Properties.Mass;
        return loads;
    }

    public Vec3d InternalAngularMomentumBody
    {
        get
        {
            var h = Vec3d.Zero;
            foreach (var c in _components)
                h += c.AngularMomentumBody;
            return h;
        }
    }

    /// <summary>Fuel burn, component outputs and air data after the step.</summary>
    public void EndStep(in RigidBodyState state, double dt)
    {
        double fuelFlow = 0;
        foreach (var c in _components)
            fuelFlow += c.FuelFlow;
        Mass.Burn(fuelFlow * dt);
        _step.FuelAvailable = Mass.TotalFuel > 0.01;

        foreach (var c in _components)
            c.PostStep(_step, state);
        Mass.Publish();
        PublishAirData(state);
    }

    private void PublishAirData(in RigidBodyState state)
    {
        var air = _step.Air;
        var windEcef = _step.NedToEcef.Rotate(_step.WindNed);
        var vAir = state.BodyToEcef.InverseRotate(state.VelocityEcef - windEcef);
        double tas = vAir.Length;
        double mach = tas / air.SpeedOfSound;

        // Calibrated airspeed from impact pressure (subsonic isentropic relation).
        double qc = air.Pressure * (Math.Pow(1 + 0.2 * mach * mach, 3.5) - 1);
        double cas = 340.294 * Math.Sqrt(5 * (Math.Pow(qc / StandardAtmosphere.SeaLevelPressure + 1, 2.0 / 7.0) - 1));

        var bodyToNed = _step.NedToEcef.Conjugate() * state.BodyToEcef;
        var (roll, pitch, yaw) = bodyToNed.ToEuler();
        var vNed = _step.NedToEcef.InverseRotate(state.VelocityEcef);
        double gs = Math.Sqrt(vNed.X * vNed.X + vNed.Y * vNed.Y);
        var omega = state.AngularVelocityRelativeToEarthBody;
        var geo = state.Geodetic;

        _bus[_tas] = tas;
        _bus[_ias] = cas * Units.MpsToKnots;
        _bus[_mach] = mach;
        _bus[_alpha] = tas > 1 ? Math.Atan2(vAir.Z, vAir.X) * MathUtil.RadToDeg : 0;
        _bus[_beta] = tas > 1 ? Math.Asin(Math.Clamp(vAir.Y / tas, -1, 1)) * MathUtil.RadToDeg : 0;
        _bus[_altMsl] = geo.Height;
        _bus[_altFt] = AtmosphereModel.IndicatedAltitude(air.Pressure, _bus[_baro] * 100) * Units.MetersToFeet;
        _bus[_agl] = _step.HeightAboveGround;
        _bus[_vs] = -vNed.Z * Units.MpsToFeetPerMinute;
        _bus[_oat] = air.Temperature - Units.CelsiusToKelvinOffset;
        _bus[_qbar] = 0.5 * air.Density * tas * tas;
        _bus[_pitch] = pitch * MathUtil.RadToDeg;
        _bus[_roll] = roll * MathUtil.RadToDeg;
        _bus[_heading] = MathUtil.Wrap2Pi(yaw) * MathUtil.RadToDeg;
        _bus[_track] = gs > 0.5 ? MathUtil.Wrap2Pi(Math.Atan2(vNed.Y, vNed.X)) * MathUtil.RadToDeg : _bus[_heading];
        _bus[_gs] = gs * Units.MpsToKnots;
        _bus[_groundSpeed] = Vec3d.Dot(state.VelocityBody, Vec3d.UnitX);
        _bus[_nz] = -_lastSpecificForceBody.Z / Units.StandardGravity;
        _bus[_p] = omega.X * MathUtil.RadToDeg;
        _bus[_q] = omega.Y * MathUtil.RadToDeg;
        _bus[_r] = omega.Z * MathUtil.RadToDeg;
        _bus[_lat] = geo.LatitudeDegrees;
        _bus[_lon] = geo.LongitudeDegrees;
        PublishWeather(mach);
    }
}
