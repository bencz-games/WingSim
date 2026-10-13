using WingSim.Core.Geodesy;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.RealWeather;

namespace WingSim.Simulation.Weather;

/// <summary>
/// Owner of the session's weather: the one <see cref="WeatherSystem"/> every aircraft flies in and the
/// renderer draws from. A new <see cref="WeatherScenario"/> (menu, preset, METAR) is reached through a
/// <see cref="WeatherTransition"/> in simulation time, rebuilding the snapshot a few times a second, so
/// clouds, fog, wind and pressure change smoothly in flight. With real weather on, the source is polled
/// in the background and each new observation becomes the next transition target.
/// </summary>
/// <remarks>Call <see cref="Update"/> from the simulation thread once per frame (or tick).</remarks>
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

    /// <summary>Where real weather is requested for (the aerodrome or the aircraft).</summary>
    public GeodeticPosition RealWeatherPosition { get; set; }

    /// <summary>How often live weather is re-fetched (wall clock).</summary>
    public TimeSpan RealWeatherInterval { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Transition time used when a new observation arrives, s.</summary>
    public double RealWeatherTransition { get; set; } = 120;

    /// <summary>Last live-weather result (stations, origin, attribution), or null.</summary>
    public RealWeatherResult? LastRealWeather { get; private set; }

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

    /// <summary>Advances transitions and the real-weather poll to simulation time <paramref name="simTime"/> (s).</summary>
    public void Update(double simTime)
    {
        _time = simTime;
        if (Interlocked.Exchange(ref _pendingReal, null) is { } real)
        {
            LastRealWeather = real;
            if (real.Origin != RealWeatherOrigin.Fallback && Target.RealWeather)
                SetScenario(real.Scenario with { RealWeather = true }, _realFirst ? 0 : RealWeatherTransition);
            _realFirst = false;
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
        PollRealWeather();
    }

    private bool _realFirst = true;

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

    /// <summary>Waits for a pending live-weather request (start-up and scripted runs), up to <paramref name="timeout"/>.</summary>
    public bool WaitForRealWeather(TimeSpan timeout)
    {
        if (_realTask is not { } task)
            return true;
        bool done = task.Wait(timeout);
        Update(_time);
        return done;
    }

    private void PollRealWeather()
    {
        if (RealWeatherSource is null || !Target.RealWeather)
            return;
        if (DateTime.UtcNow - _lastRealRequest >= RealWeatherInterval)
            RequestRealWeather();
    }

    private void Publish(WeatherScenario scenario)
    {
        _lastBuild = _time;
        var next = WeatherScenarioMapper.Build(scenario, _fieldElevation, _frame);
        // Each layer's field carries on from where the previous snapshot's had drifted: a transition changes the winds
        // aloft, and wind × time would make every cloud jump (CloudLayers.ContinueDrift).
        if (next.Clouds is { } clouds)
            next = next with { Clouds = clouds.ContinueDrift(Snapshot.Clouds, _time) };
        System.Submit(next);
        Snapshot = System.Synchronize(_time);
    }
}
