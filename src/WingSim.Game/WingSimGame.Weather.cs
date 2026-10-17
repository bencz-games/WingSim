using System.Globalization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Engine.Graphics.Atmosphere;
using WingSim.Engine.Cameras;
using WingSim.Engine.Graphics.Particles;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
using WingSim.Simulation;
using WingSim.Simulation.Weather;

namespace WingSim.Game;

// Weather workstream: one weather state (WeatherDirector → WeatherSnapshot) for the aircraft and the renderer.
// The menus edit a WeatherScenario (FlightSetup.Weather); this file applies it — at once in the set-up, as a smooth
// transition in flight — fetches live weather when "Real weather (METAR)" is on, and hands the snapshot to the
// clouds, the atmosphere pass (fog, rain, god rays, beams), the precipitation, contrails and smoke.
public sealed partial class WingSimGame
{
    /// <summary>Seconds over which a weather change made in flight (menu, new METAR) blends in.</summary>
    private const double InFlightWeatherTransition = 30;

    private WeatherDirector? _weather;
    private AtmosphereRenderer? _atmosphere;
    private PrecipitationRenderer? _precipitation;
    private TrailRenderer? _trails;
    private WeatherEffectsDriver? _effects;
    private AircraftEntity? _effectsAircraft;
    private AviationWeatherSource? _realWeather;
    private GfsFieldSource? _gfs;
    private EcmwfFieldSource? _ecmwf;
    private bool _weatherChanged;

    /// <summary>The live METAR/TAF source (NOAA aviationweather.gov), created on first use; a frozen snapshot's cache with
    /// <c>--weather-snapshot</c>.</summary>
    private AviationWeatherSource RealWeatherSource => _realWeather ??= _options.WeatherSnapshot is { } snapshot
        ? new AviationWeatherSource(snapshot, SnapshotClient)
        : new AviationWeatherSource(AviationWeatherSource.DefaultCacheDirectory);

    // --weather-snapshot: every request of the weather sources fails (they read the snapshot's cache instead).
    private HttpClient? _snapshotClient;

    private HttpClient SnapshotClient => _snapshotClient ??= OfflineHttpHandler.CreateClient();

    // --weather-snapshot: the field sources' "now" is the simulated time, so the snapshot's cycle is the newest they
    // expect and their cache trim (cycles older than a week) never touches it.
    private DateTime SnapshotClock() => _utc;

    /// <summary>The METAR the weather in force was decoded from (real weather), for the menus.</summary>
    private string? AppliedMetar => _weather?.Current.RealWeather == true ? _weather.Current.ReportedMetar : null;

    private void CreateWeatherRenderers()
    {
        _atmosphere = new AtmosphereRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Atmosphere"), _atmosphereSettings)
        {
            Clouds = _clouds,
            Lights = _frame.Lights,
        };
        _frame.Atmosphere = _atmosphere;
        _trails = new TrailRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Trails"));
        _frame.Overlays.Add(_trails);
        _precipitation = new PrecipitationRenderer(GraphicsDevice, Content.Load<Effect>("Shaders/Precipitation")) { Lights = _frame.Lights };
        _frame.Overlays.Add(_precipitation);
    }

    private void DisposeWeather()
    {
        _atmosphere?.Dispose();
        _precipitation?.Dispose();
        _trails?.Dispose();
        _realWeather?.Dispose();
        _gfs?.Dispose();
        _ecmwf?.Dispose();
        _snapshotClient?.Dispose();
    }

    /// <summary>The global model's source for the set-up's choice (null: none); the snapshot's subsets with <c>--weather-snapshot</c>.</summary>
    private IWeatherFieldSource? FieldSource => _setup.WeatherModel switch
    {
        WeatherFieldSource.Gfs => _gfs ??= _options.WeatherSnapshot is { } snapshot
            ? new GfsFieldSource(Path.Combine(snapshot, "gfs"), SnapshotClient, SnapshotClock)
            : new GfsFieldSource(),
        WeatherFieldSource.Ecmwf => _ecmwf ??= _options.WeatherSnapshot is { } snapshot
            ? new EcmwfFieldSource(Path.Combine(snapshot, "ecmwf"), SnapshotClient, SnapshotClock)
            : new EcmwfFieldSource(),
        _ => null,
    };

    /// <summary>
    /// UTC at simulation time 0 of the weather field: the aircraft's own clock (its physics samples the field at its
    /// <see cref="AircraftEntity.Time"/>), the session clock before an aircraft exists.
    /// </summary>
    private DateTime FieldEpoch => _utc.AddSeconds(-(_aircraft?.Time ?? _session.Clock.Time));

    /// <summary>The weather field in force for the menus: model, cycle, age, origin, credit (null without one).</summary>
    private string? WeatherFieldStatus
    {
        get
        {
            if (_weather?.Field is not { } f)
                return _weather?.LastFieldResult is { Field: null, Message: { } m } ? "No weather field: " + m : null;
            string origin = f.Offline ? "cached, offline" : _weather.LastFieldResult?.Origin == WeatherFieldOrigin.Cache ? "cached" : "live";
            string stale = f.IsStale(_session.Clock.Time) ? ", held (no newer data)" : "";
            return string.Create(CultureInfo.InvariantCulture,
                $"{f.Field.Attribution}; cycle {f.Field.Cycle:yyyy-MM-dd HH}Z, +{f.AgeHours(_session.Clock.Time):0.0} h ({origin}{stale}); {f.Analysis.Stations.Count} METARs analysed");
        }
    }

    /// <summary>The scenario of the session: the menus' weather, or the command line's (--metar, --clouds) in automation.</summary>
    private WeatherScenario SessionScenario(GameWorld world)
    {
        if (_options.Metar is not null || _useCliClouds)
            return WeatherSetup.Initial(_options, world.FieldElevationMsl, world.AirportReference.LatitudeDegrees, _utc);
        return _setup.Weather;
    }

    /// <summary>A new world (airport): a new weather state laid out over it, shared by the aircraft.</summary>
    private void ResetWeather(GameWorld world)
    {
        var scenario = SessionScenario(world);
        _weather = new WeatherDirector(world.FieldElevationMsl, world.Layout.Frame, scenario);
        ConfigureRealWeather(scenario);
        if (_options.RealWeather)
        {
            _weather.WaitForRealWeather(TimeSpan.FromSeconds(25));
            // Automation flies at once: wait for the field too (a NOMADS subset is a few hundred kB; the cache is instant).
            if (_weather.WaitForField(TimeSpan.FromSeconds(90)) && _weather.LastFieldResult is { } r)
                Console.WriteLine($"Weather field: {r.Origin}{(r.Offline ? " (offline)" : "")}{(r.Message is { } m ? " — " + m : "")}; {WeatherFieldStatus}");
        }
        if (_aircraft is not null)
            _aircraft.FlightModel.Weather = _weather.System;
        _trails?.Clear();
    }

    /// <summary>Applies <paramref name="scenario"/>: immediately (<paramref name="transitionSeconds"/> 0) or blended in.</summary>
    private void ApplyWeatherScenario(WeatherScenario scenario, double transitionSeconds)
    {
        if (_weather is null)
            return;
        // Real weather keeps the current state until the first report arrives (then applies it at once).
        if (!scenario.RealWeather || !_weather.Current.RealWeather)
            _weather.SetScenario(scenario, transitionSeconds);
        ConfigureRealWeather(scenario);
    }

    private void ConfigureRealWeather(WeatherScenario scenario)
    {
        if (_weather is null)
            return;
        bool real = scenario.RealWeather || _options.RealWeather;
        if (!real)
        {
            _weather.RealWeatherSource = null;
            _weather.FieldSource = null;
            _weather.StationSource = null;
            return;
        }
        if (!scenario.RealWeather)
            _weather.SetScenario(scenario with { RealWeather = true });
        _weather.RealWeatherSource = RealWeatherSource;
        _weather.RealWeatherInterval = TimeSpan.FromMinutes(2); // stations re-interpolated as the aircraft flies; requests are cached
        _weather.RealWeatherTransition = InFlightWeatherTransition;
        _weather.RealWeatherPosition = RealWeatherPosition();
        _weather.RequestRealWeather();
        // The 4D field (research 14 B1): sampled by each aircraft at its position, corrected by the METARs around it.
        _weather.FieldSource = FieldSource;
        _weather.StationSource = RealWeatherSource;
        _weather.EpochUtc = FieldEpoch;
        _weather.RequestField();
    }

    /// <summary>Where live weather is interpolated: the aircraft in flight, the aerodrome otherwise.</summary>
    private GeodeticPosition RealWeatherPosition() =>
        _aircraft is not null && _mode == Mode.Flying ? _aircraft.State.Geodetic : _gameWorld.AirportReference with { Height = _gameWorld.FieldElevation };

    /// <summary>Advances weather transitions (and the scripted <c>--weather-change</c>) in simulation time.</summary>
    private void UpdateWeather()
    {
        if (_weather is null)
            return;
        if (!_weatherChanged && _options.WeatherChange is { } change && _session.Clock.Time >= _options.WeatherChangeAt)
        {
            _weatherChanged = true;
            _weather.SetScenario(WeatherSetup.FromMetar(change, _gameWorld.AirportReference.LatitudeDegrees, _utc), _options.WeatherChangeDuration);
        }
        if (_weather.RealWeatherSource is not null)
            _weather.RealWeatherPosition = RealWeatherPosition();
        _weather.EpochUtc = FieldEpoch;
        _weather.Immediate = _mode != Mode.Flying; // menus: reports and fields show at once (the sim clock stands still)
        _weather.Update(_session.Clock.Time);
    }

    /// <summary>
    /// The renderer draws the same snapshot the aircraft flies in: the haze visibility for the sky model, fog and
    /// precipitation for the medium pass and the light sprites, the sky's response to cloud cover, the cloud layers.
    /// Called after the sky lighting of the frame.
    /// </summary>
    private void ApplyWeatherVisuals()
    {
        if (_weather is null || _atmosphere is null || _precipitation is null)
            return;
        var wx = _weather.Snapshot;
        _atmosphere.SunAboveWeather = WeatherVisuals.Apply(_render, wx);
        _skyLighting.AirColumn = wx.Atmosphere;   // the refraction of the sun, Moon and stars (re-traced on a new column)
        if (_options.VisibilityKm is null)
        {
            double visibility = WeatherVisuals.SkyVisibility(wx.Medium);
            if (Math.Abs(visibility / _skyLighting.VisibilityM - 1) > 0.03)
                _skyLighting.VisibilityM = visibility; // the tables rebuild off-thread; not every frame of a transition
        }
        if (_clouds is not null)
        {
            _clouds.Layers = wx.Clouds;
            _clouds.Profiler = _frame.Profiler;
            // The light under the clouds at the camera's column (N1 §3.2): ambient, ground, diffuse illuminance.
            _clouds.ApplyAmbient(_render);
        }
        _atmosphere.Medium = wx.Medium;
        _atmosphere.Time = _session.Clock.Time;
        _atmosphere.Profiler = _frame.Profiler;
        _atmosphere.MediumStartDistance = ActiveCamera is CockpitCamera ? 2.5f : 0f;
        if (_gameWorld.Globe is { } globeTerrain)
            globeTerrain.WeatherSnowCover = (float)wx.Medium.SnowCover;

        // Precipitation particles: the wind and fog at the camera, the aircraft's airspeed for the windscreen.
        var medium = wx.Medium;
        float alt = _render.CameraAltitude;
        _precipitation.Precipitation = medium.Precipitation;
        _precipitation.FogExtinction = (float)(medium.Fog?.ExtinctionAt(alt) ?? 0);
        var w = wx.Wind.VelocityNed(alt, Math.Max(alt - _gameWorld.FieldElevationMsl, 0)); // CameraAltitude is MSL
        _precipitation.Wind = new Vector3((float)w.Y, (float)-w.Z, (float)-w.X);
        _precipitation.Time = _session.Clock.Time;
        _precipitation.Cockpit = ActiveCamera is CockpitCamera;
        double tas = 0;
        if (_aircraft is not null && _aircraft.Instance.Variables.TryResolve("airdata.tas_mps", out var tasHandle))
            tas = _aircraft.Instance.Variables[tasHandle];
        _precipitation.Airspeed = (float)tas;
        _precipitation.SunVisibility = _clouds?.Column.BeamShareAtCamera ?? 1f;
    }

    /// <summary>Contrails and smoke: emitted from the aircraft's state in the shared weather, then drifted.</summary>
    private void UpdateTrails(double dt)
    {
        if (_trails is null || _weather is null || _aircraft is null)
            return;
        if (!ReferenceEquals(_effectsAircraft, _aircraft))
        {
            _effects = new WeatherEffectsDriver(_aircraft);
            _effectsAircraft = _aircraft;
            _trails.Clear();
        }
        var wx = _weather.Snapshot;
        var geo = _aircraft.State.Geodetic;
        double altitude = geo.Height - _gameWorld.GeoidUndulation(geo.Latitude, geo.Longitude); // the weather is above MSL
        var w = wx.Wind.VelocityNed(altitude, Math.Max(altitude - _gameWorld.FieldElevationMsl, 0));
        _trails.Wind = new Vector3((float)w.Y, (float)-w.Z, (float)-w.X);
        _trails.Time = _session.Clock.Time;
        _trails.Update((float)dt);
        if (_viewerPose is null && _mode == Mode.Flying && !_paused)
            _effects!.Update(_trails, _pose, wx, altitude, _session.Clock.Time);
    }

    /// <summary>One line for capture runs: what the weather is doing where the camera is.</summary>
    private string WeatherReport()
    {
        if (_weather is null)
            return "Weather: none";
        var medium = _weather.Snapshot.Medium;
        var c = _effects?.Contrail ?? default;
        return string.Create(CultureInfo.InvariantCulture,
            $"Weather: visibility {medium.VisibilityAt(_render.CameraAltitude):0} m at the camera, RVR {medium.RunwayVisualRange(5_000):0} m (day), trail points {_trails?.TrailPointCount ?? 0}, contrail {c.Kind}{(AppliedMetar is { } m ? ", METAR " + m : "")}");
    }
}
