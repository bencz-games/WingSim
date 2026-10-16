using System.Collections.Immutable;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Surface;
using WingSim.Environment.Weather.Gusts;
using WingSim.Environment.Weather.Turbulence;

namespace WingSim.Environment.Weather;

/// <summary>
/// Owner of the current <see cref="WeatherSnapshot"/> and the point where new weather enters the
/// simulation. Physics reads only <see cref="Snapshot"/>; changes are swapped in at fixed-step boundaries by
/// <see cref="Synchronize"/>.
/// </summary>
/// <remarks>
/// Two ways to change the weather:
/// <list type="number">
/// <item><see cref="Submit"/> a complete snapshot — thread-safe, meant for a background weather builder
/// (METAR/GRIB). The latest submission wins and also re-seeds the mutable front ends.</item>
/// <item>Edit the mutable front ends on the simulation thread (<see cref="Atmosphere"/>, <see cref="Wind"/>,
/// <see cref="Turbulence"/>, <see cref="Features"/>, <see cref="DefaultRunway"/>); their version counters
/// make <see cref="Synchronize"/> build a fresh snapshot (one small allocation, only when something
/// changed).</item>
/// </list>
/// With several aircraft sharing one system, the simulation loop should call <see cref="Synchronize"/> once
/// at the start of each tick; the per-aircraft calls are then no-ops unless a submission arrives mid-tick.
/// </remarks>
public sealed class WeatherSystem
{
    private WeatherSnapshot? _pending;
    private long _atmosphereVersion = -1, _windVersion = -1, _localVersion, _builtLocalVersion = -1;
    private AtmosphereModel _atmosphere;
    private WindModel _wind;
    private TurbulenceSettings _turbulence = TurbulenceSettings.Off;
    private ImmutableArray<WindFeature> _features = [];
    // Gust events of the instructor and the scenarios: they survive a submitted snapshot (the weather director's
    // rebuilds) and leave once over.
    private ImmutableArray<CosineGustEvent> _events = [];
    private RunwayConditionReport _defaultRunway = RunwayConditionReport.Dry;
    private ImmutableDictionary<string, RunwayConditionReport> _runways = ImmutableDictionary<string, RunwayConditionReport>.Empty;
    private long _nextVersion = 1;

    /// <summary>Creates the system with optional mutable front ends (defaults: ISA, calm).</summary>
    public WeatherSystem(AtmosphereModel? atmosphere = null, WindModel? wind = null)
    {
        _atmosphere = atmosphere ?? new AtmosphereModel();
        _wind = wind ?? new WindModel();
    }

    /// <summary>Snapshot in force for the current step.</summary>
    public WeatherSnapshot Snapshot { get; private set; } = WeatherSnapshot.Standard;

    /// <summary>Atmosphere front end (QNH, ISA deviation or a sounding).</summary>
    public AtmosphereModel Atmosphere
    {
        get => _atmosphere;
        set
        {
            _atmosphere = value ?? throw new ArgumentNullException(nameof(value));
            _atmosphereVersion = -1;
        }
    }

    /// <summary>Wind front end (layers, METAR surface wind, boundary layer).</summary>
    public WindModel Wind
    {
        get => _wind;
        set
        {
            _wind = value ?? throw new ArgumentNullException(nameof(value));
            _windVersion = -1;
        }
    }

    /// <summary>Continuous turbulence settings.</summary>
    public TurbulenceSettings Turbulence
    {
        get => _turbulence;
        set
        {
            _turbulence = value ?? throw new ArgumentNullException(nameof(value));
            _localVersion++;
        }
    }

    /// <summary>Deterministic wind features (microbursts, discrete gusts).</summary>
    public ImmutableArray<WindFeature> Features
    {
        get => _features;
        set
        {
            _features = value.IsDefault ? [] : value;
            _localVersion++;
        }
    }

    /// <summary>Default runway condition report.</summary>
    public RunwayConditionReport DefaultRunway
    {
        get => _defaultRunway;
        set
        {
            _defaultRunway = value;
            _localVersion++;
        }
    }

    /// <summary>Runway reports by designator.</summary>
    public ImmutableDictionary<string, RunwayConditionReport> Runways
    {
        get => _runways;
        set
        {
            _runways = value ?? throw new ArgumentNullException(nameof(value));
            _localVersion++;
        }
    }

    /// <summary>The gust events still in force (<see cref="AddEvent"/>).</summary>
    public ImmutableArray<CosineGustEvent> Events => _events;

    /// <summary>
    /// Adds a (1 − cos) gust event (an instructor's or a scenario's gust): it joins the snapshot's features from the next
    /// <see cref="Synchronize"/>, survives submitted snapshots and is dropped once it has decayed. Simulation thread.
    /// </summary>
    public void AddEvent(CosineGustEvent gust)
    {
        ArgumentNullException.ThrowIfNull(gust);
        _events = _events.Add(gust);
        _localVersion++;
    }

    /// <summary>Drops every gust event (a new flight).</summary>
    public void ClearEvents()
    {
        if (_events.Length == 0)
            return;
        _events = [];
        _localVersion++;
    }

    /// <summary>Queues a complete snapshot; applied at the next <see cref="Synchronize"/>. Thread-safe.</summary>
    public void Submit(WeatherSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Volatile.Write(ref _pending, snapshot);
    }

    /// <summary>
    /// Applies a pending submission or rebuilds the snapshot from edited front ends. Call at a step boundary.
    /// Allocation free when nothing changed.
    /// </summary>
    public WeatherSnapshot Synchronize(double simTime)
    {
        var pending = Interlocked.Exchange(ref _pending, null);
        PruneEvents(simTime);
        if (pending is not null)
        {
            Adopt(pending);
            Snapshot = pending with { Version = _nextVersion++, ValidFrom = simTime, Features = WithEvents(_features) };
            return Snapshot;
        }

        if (_atmosphere.Version != _atmosphereVersion || _wind.Version != _windVersion || _localVersion != _builtLocalVersion)
        {
            _atmosphereVersion = _atmosphere.Version;
            _windVersion = _wind.Version;
            _builtLocalVersion = _localVersion;
            // Clouds, medium and scenario are not edited through the front ends: keep them.
            Snapshot = Snapshot with
            {
                Version = _nextVersion++,
                ValidFrom = simTime,
                Atmosphere = _atmosphere.Column,
                Wind = _wind.Profile,
                Turbulence = _turbulence,
                Features = WithEvents(_features),
                DefaultRunway = _defaultRunway,
                Runways = _runways,
            };
        }
        return Snapshot;
    }

    /// <summary>The features plus the gust events in force.</summary>
    private ImmutableArray<WindFeature> WithEvents(ImmutableArray<WindFeature> features)
    {
        if (_events.Length == 0)
            return features;
        var b = ImmutableArray.CreateBuilder<WindFeature>(features.Length + _events.Length);
        b.AddRange(features);
        foreach (var e in _events)
            b.Add(e);
        return b.MoveToImmutable();
    }

    /// <summary>Drops the gust events that are over (a rebuild follows).</summary>
    private void PruneEvents(double simTime)
    {
        if (_events.Length == 0)
            return;
        int over = 0;
        foreach (var e in _events)
            over += simTime > e.EndTime ? 1 : 0;
        if (over == 0)
            return;
        // A loop, not RemoveAll with a lambda: a lambda capturing simTime would allocate its closure at every call.
        var kept = ImmutableArray.CreateBuilder<CosineGustEvent>(_events.Length - over);
        foreach (var e in _events)
        {
            if (simTime <= e.EndTime)
                kept.Add(e);
        }
        _events = kept.MoveToImmutable();
        _localVersion++;
    }

    /// <summary>Makes the front ends reflect a submitted snapshot so later edits start from it.</summary>
    private void Adopt(WeatherSnapshot s)
    {
        _atmosphere.SetColumn(s.Atmosphere);
        _wind.SetProfile(s.Wind);
        _turbulence = s.Turbulence;
        // A submitted snapshot built from this system's own (Snapshot with …) carries the gust events: they stay events.
        var features = s.Features.IsDefault ? [] : s.Features;
        _features = _events.Length == 0 ? features : features.RemoveAll(f => f is CosineGustEvent g && _events.Contains(g));
        _defaultRunway = s.DefaultRunway;
        _runways = s.Runways;
        _atmosphereVersion = _atmosphere.Version;
        _windVersion = _wind.Version;
        _builtLocalVersion = _localVersion;
    }
}
