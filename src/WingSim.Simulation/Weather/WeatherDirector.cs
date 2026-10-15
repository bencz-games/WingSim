using WingSim.Core.Geodesy;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;

namespace WingSim.Simulation.Weather;

/// <summary>
/// Owner of the session's weather: the one <see cref="WeatherSystem"/> every aircraft flies in and the
/// renderer draws from. A new <see cref="WeatherScenario"/> (menu, preset, METAR) is reached through a
/// <see cref="WeatherTransition"/> in simulation time, rebuilding the snapshot a few times a second, so
/// clouds, fog, wind and pressure change smoothly in flight. With real weather on, the source is polled
/// in the background and each new observation becomes the next transition target.
/// </summary>
/// <remarks>
/// <para><b>4D weather field</b> (research 14 B1): with a <see cref="FieldSource"/> and real weather on, the director keeps a
/// GFS/ECMWF field around <see cref="RealWeatherPosition"/> (a region of ±<see cref="FieldHalfSize"/>, renewed before the
/// aircraft reaches its edge or its last valid time) with the METAR analysis of the stations in it
/// (<see cref="StationSource"/>, refreshed every <see cref="AnalysisInterval"/>). The snapshot then carries the field
/// (<see cref="WeatherSnapshot.Field"/>, sampled by each aircraft) and its <see cref="WeatherSnapshot.Atmosphere"/> and
/// <see cref="WeatherSnapshot.Wind"/> are the field's column at the reference point, re-sampled as it moves (at most once a
/// second; every 10 s at rest) and blended over <see cref="RealWeatherTransition"/> when the field or the analysis is
/// replaced. The scenario still supplies what the field does not: clouds, visibility, precipitation, runway state (the
/// nearest METAR through <see cref="MetarScenarioBuilder"/>). Without a field, nothing changes.</para>
/// <para>Call <see cref="Update"/> from the simulation thread once per frame (or tick).</para>
/// </remarks>
public sealed class WeatherDirector
{
    private readonly double _fieldElevation;
    private readonly LocalTangentFrame? _frame;
    private WeatherTransition? _transition;
    private double _lastBuild = double.NegativeInfinity;
    private double _time;
    private RealWeatherResult? _pendingReal;
    private Task? _realTask;
    private DateTime _lastRealRequest = DateTime.MinValue;
    private bool _realFirst = true;

    private Task? _fieldTask;
    private PendingField? _pendingField;
    private DateTime _lastFieldRequest = DateTime.MinValue;
    private DateTime _lastAnalysis = DateTime.MinValue;
    private Task? _analysisTask;
    private MetarAnalysis? _pendingAnalysis;
    private FieldColumn? _reference;
    private double _referenceTime = double.NegativeInfinity;
    private GeodeticPosition _referencePosition;
    private FieldColumn? _blendFrom;
    private double _blendStart;
    private bool _manualField;

    /// <param name="fieldElevation">Elevation of the reference aerodrome, m MSL.</param>
    /// <param name="cloudFrame">Local tangent plane of the world anchor (cloud and fog layout).</param>
    /// <param name="initial">Initial scenario (default: standard).</param>
    /// <param name="system">The weather system to drive (default: a new one).</param>
    public WeatherDirector(double fieldElevation, LocalTangentFrame? cloudFrame, WeatherScenario? initial = null, WeatherSystem? system = null)
    {
        _fieldElevation = fieldElevation;
        _frame = cloudFrame;
        System = system ?? new WeatherSystem();
        Current = Target = initial ?? WeatherScenario.Standard;
        Publish(Current);
    }

    /// <summary>The weather system shared by physics and rendering.</summary>
    public WeatherSystem System { get; }

    /// <summary>The scenario in force (blended during a transition).</summary>
    public WeatherScenario Current { get; private set; }

    /// <summary>The scenario being transitioned to.</summary>
    public WeatherScenario Target { get; private set; }

    /// <summary>Last snapshot built (what the renderer should draw this frame).</summary>
    public WeatherSnapshot Snapshot { get; private set; } = WeatherSnapshot.Standard;

    /// <summary>Snapshots per second built during a transition.</summary>
    public double TransitionRate { get; set; } = 4;

    /// <summary>Source of live weather (null: real weather unavailable).</summary>
    public IAreaWeatherSource? RealWeatherSource { get; set; }

    /// <summary>Where real weather is requested for (the aerodrome or the aircraft); also the field's reference point.</summary>
    public GeodeticPosition RealWeatherPosition { get; set; }

    /// <summary>How often live weather is re-fetched (wall clock).</summary>
    public TimeSpan RealWeatherInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Transition time used when a new observation arrives (and a new field or analysis), s.</summary>
    public double RealWeatherTransition { get; set; } = 120;

    /// <summary>
    /// New observations, fields and analyses apply at once instead of blending over <see cref="RealWeatherTransition"/>.
    /// The host sets it while the user is in a menu: the blends run in simulation time, which stands still there, so
    /// turning real weather back on in the flight set-up showed nothing (owner's report, 2026-10-15).
    /// </summary>
    public bool Immediate { get; set; }

    /// <summary>Last live-weather result (stations, origin, attribution), or null.</summary>
    public RealWeatherResult? LastRealWeather { get; private set; }

    /// <summary>Source of the 4D weather field (null: the scenario's single column only).</summary>
    public IWeatherFieldSource? FieldSource { get; set; }

    /// <summary>Stations for the field's METAR analysis (null: the model alone).</summary>
    public IStationSource? StationSource { get; set; }

    /// <summary>
    /// UTC at simulation time 0 (the session's clock origin). The host keeps it current; a change of more than a minute
    /// (a time jump in the menu) re-times the field.
    /// </summary>
    public DateTime EpochUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Half size of the field's region, m (B1 §3.6: a 1 000 km box).</summary>
    public double FieldHalfSize { get; set; } = 500_000;

    /// <summary>Wall-clock interval of the METAR analysis refresh.</summary>
    public TimeSpan AnalysisInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The field in force, or null.</summary>
    public WeatherFieldState? Field { get; private set; }

    /// <summary>Last field result (origin, offline flag, message), or null.</summary>
    public WeatherFieldResult? LastFieldResult { get; private set; }

    /// <summary>The field's column at the reference point (null without a field).</summary>
    public FieldColumn? ReferenceColumn => _reference;

    /// <summary>
    /// Changes the weather. <paramref name="transitionSeconds"/> 0 applies it at once (session start, a
    /// teleport); otherwise the current weather morphs into it.
    /// </summary>
    public void SetScenario(WeatherScenario scenario, double transitionSeconds = 0)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        Target = scenario;
        if (transitionSeconds <= 0)
        {
            _transition = null;
            Current = scenario;
            Publish(scenario);
            return;
        }
        _transition = new WeatherTransition(Current, scenario, _time, transitionSeconds);
    }

    /// <summary>Sets the field directly (tests, a host that loads it itself); null removes it.</summary>
    public void SetField(WeatherFieldState? field)
    {
        _manualField = field is not null;
        AdoptField(field);
        Publish(Current);
    }

    /// <summary>Advances transitions and the real-weather poll to simulation time <paramref name="simTime"/> (s).</summary>
    public void Update(double simTime)
    {
        _time = simTime;
        if (Interlocked.Exchange(ref _pendingReal, null) is { } real)
        {
            LastRealWeather = real;
            if (real.Origin != RealWeatherOrigin.Fallback && Target.RealWeather)
                SetScenario(real.Scenario with { RealWeather = true }, _realFirst || Immediate ? 0 : RealWeatherTransition);
            _realFirst = false;
        }
        bool republish = false;
        if (Interlocked.Exchange(ref _pendingField, null) is { } field)
        {
            LastFieldResult = field.Result;
            if (field.State is not null && Target.RealWeather && !_manualField)
            {
                AdoptField(field.State);
                republish = true;
            }
        }
        if (Interlocked.Exchange(ref _pendingAnalysis, null) is { } analysis && Field is { } current && Target.RealWeather)
        {
            AdoptField(current with { Analysis = analysis });
            republish = true;
        }
        if (Field is { } f && Math.Abs((EpochUtc - f.EpochUtc).TotalSeconds) > 60)
        {
            AdoptField(f with { EpochUtc = EpochUtc });
            republish = true;
        }
        if (Field is not null && !_manualField && (!Target.RealWeather || FieldSource is null))
        {
            AdoptField(null);
            republish = true;
        }

        if (_transition is { } tr && simTime - _lastBuild >= 1.0 / TransitionRate)
        {
            Current = tr.At(simTime);
            Publish(Current);
            if (tr.IsComplete(simTime))
            {
                _transition = null;
                Current = tr.To;
            }
        }
        else if (republish || ReferenceDue(simTime))
        {
            Publish(Current);
        }
        PollRealWeather();
        PollField();
    }

    /// <summary>Requests live weather now (no-op while a request runs or without a source).</summary>
    public void RequestRealWeather()
    {
        if (RealWeatherSource is not { } source || _realTask is { IsCompleted: false })
            return;
        _lastRealRequest = DateTime.UtcNow;
        var position = RealWeatherPosition;
        var fallback = Target;
        _realTask = Task.Run(async () =>
        {
            var result = await source.FetchAreaAsync(position, DateTime.UtcNow, fallback).ConfigureAwait(false);
            Volatile.Write(ref _pendingReal, result);
        });
    }

    /// <summary>Requests a weather field around <see cref="RealWeatherPosition"/> now (no-op while one runs or without a source).</summary>
    public void RequestField()
    {
        if (FieldSource is not { } source || _fieldTask is { IsCompleted: false })
            return;
        _lastFieldRequest = DateTime.UtcNow;
        var position = RealWeatherPosition;
        var utc = EpochUtc.AddSeconds(_time);
        var epoch = EpochUtc;
        var region = WeatherFieldRegion.Around(position.LatitudeDegrees, position.LongitudeDegrees, FieldHalfSize);
        var request = new WeatherFieldRequest(region, utc.AddMinutes(-10), utc.AddMinutes(70));
        var stations = StationSource;
        _fieldTask = Task.Run(async () =>
        {
            var result = await source.FetchFieldAsync(request).ConfigureAwait(false);
            WeatherFieldState? state = null;
            if (result.Field is { } f)
            {
                var analysis = await AnalyseAsync(f, stations, region).ConfigureAwait(false);
                state = new WeatherFieldState(f, epoch) { Analysis = analysis, Offline = result.Offline };
            }
            Volatile.Write(ref _pendingField, new PendingField(result, state));
        });
    }

    /// <summary>Waits for a pending live-weather request (start-up and scripted runs), up to <paramref name="timeout"/>.</summary>
    public bool WaitForRealWeather(TimeSpan timeout)
    {
        if (_realTask is not { } task)
            return true;
        bool done = task.Wait(timeout);
        Update(_time);
        return done;
    }

    /// <summary>Waits for a pending field request (start-up and scripted runs), up to <paramref name="timeout"/>.</summary>
    public bool WaitForField(TimeSpan timeout)
    {
        if (_fieldTask is not { } task)
            return true;
        bool done = task.Wait(timeout);
        Update(_time);
        return done;
    }

    private static async Task<MetarAnalysis> AnalyseAsync(WeatherField field, IStationSource? stations, WeatherFieldRegion region)
    {
        if (stations is null)
            return MetarAnalysis.Empty;
        var list = await stations.FetchStationsAsync(region.SouthDeg, region.NorthDeg, region.WestDeg, region.EastDeg).ConfigureAwait(false);
        return list.Count == 0 ? MetarAnalysis.Empty : MetarAnalysis.Build(field, list, DateTime.UtcNow);
    }

    private void PollRealWeather()
    {
        if (RealWeatherSource is null || !Target.RealWeather)
            return;
        if (DateTime.UtcNow - _lastRealRequest >= RealWeatherInterval)
            RequestRealWeather();
    }

    private void PollField()
    {
        if (FieldSource is null || !Target.RealWeather || _fieldTask is { IsCompleted: false })
            return;
        var now = DateTime.UtcNow;
        var position = RealWeatherPosition;
        var utc = EpochUtc.AddSeconds(_time);
        bool due = Field is not { } f
            || f.Field.CellsFromEdge(position.LatitudeDegrees, position.LongitudeDegrees) < 12   // ~300 km: renew the region ahead
            || utc.AddMinutes(30) > f.Field.LastTime;
        // A failed or empty answer is retried after two minutes; a working one when due.
        var retry = LastFieldResult is { Field: null } ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(30);
        if (due && now - _lastFieldRequest >= retry)
        {
            RequestField();
            return;
        }
        if (Field is { } current && StationSource is { } stations && now - _lastAnalysis >= AnalysisInterval && _analysisTask is not { IsCompleted: false })
        {
            _lastAnalysis = now;
            var field = current.Field;
            var region = new WeatherFieldRegion(field.SouthDeg, field.NorthDeg, field.WestDeg, field.EastDeg);
            _analysisTask = Task.Run(async () =>
            {
                var analysis = await AnalyseAsync(field, stations, region).ConfigureAwait(false);
                if (analysis.Stations.Count > 0)
                    Volatile.Write(ref _pendingAnalysis, analysis);
            });
        }
    }

    private void AdoptField(WeatherFieldState? state)
    {
        if (state is not null && Field is null)
            _lastAnalysis = DateTime.UtcNow; // a new field arrives with its analysis
        if (state is not null && _reference is not null && !Immediate)
        {
            // Render transition from the column on screen now.
            _blendFrom = CurrentReferenceColumn() ?? _reference;
            _blendStart = _time;
        }
        else
        {
            _blendFrom = null;
        }
        Field = state;
        _reference = null;
        _referenceTime = double.NegativeInfinity;
    }

    /// <summary>The reference column is re-sampled at most once a second, when moved 1 km or after 10 s, and during a blend.</summary>
    private bool ReferenceDue(double simTime)
    {
        if (Field is null)
            return false;
        double age = simTime - _referenceTime;
        if (age < 1)
            return false;
        if (_blendFrom is not null || age >= 10)
            return true;
        var p = RealWeatherPosition;
        double d = StationInterpolation.Distance(p.LatitudeDegrees, p.LongitudeDegrees, _referencePosition.LatitudeDegrees, _referencePosition.LongitudeDegrees);
        return d > 1_000;
    }

    private FieldColumn? CurrentReferenceColumn()
    {
        if (Field is not { } f)
            return null;
        var p = RealWeatherPosition;
        // Outside the region (until the next one arrives) the column at its edge.
        double lat = Math.Clamp(p.LatitudeDegrees, f.Field.SouthDeg, f.Field.NorthDeg);
        double east = ((p.LongitudeDegrees - f.Field.WestDeg + 180) % 360 + 360) % 360 - 180;
        double lon = f.Field.WestDeg + Math.Clamp(east, 0, f.Field.EastDeg - f.Field.WestDeg);
        return FieldColumnBuilder.Build(f.Field, lat, lon, f.UtcAt(_time), f.Analysis);
    }

    private void Publish(WeatherScenario scenario)
    {
        _lastBuild = _time;
        var column = Field is null ? null : CurrentReferenceColumn();
        // With a field the clouds drift with the field's wind at their heights.
        var next = WeatherScenarioMapper.Build(scenario, _fieldElevation, _frame, column?.Wind);
        if (Field is { } field && column is not null)
        {
            _reference = column;
            _referenceTime = _time;
            _referencePosition = RealWeatherPosition;
            var atmosphere = column.Atmosphere;
            var wind = column.Wind;
            if (_blendFrom is { } from)
            {
                double f = (_time - _blendStart) / Math.Max(RealWeatherTransition, 1e-3);
                if (f >= 1)
                    _blendFrom = null;
                else
                    (atmosphere, wind) = FieldColumnBlend.Blend(from, column, f);
            }
            next = next with { Field = field, Atmosphere = atmosphere, Wind = wind };
        }
        // Each layer's field carries on from where the previous snapshot's had drifted: a transition changes the winds
        // aloft, and wind × time would make every cloud jump (CloudLayers.ContinueDrift).
        if (next.Clouds is { } clouds)
            next = next with { Clouds = clouds.ContinueDrift(Snapshot.Clouds, _time) };
        System.Submit(next);
        Snapshot = System.Synchronize(_time);
    }

    private sealed record PendingField(WeatherFieldResult Result, WeatherFieldState? State);
}
