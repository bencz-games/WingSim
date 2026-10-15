using WingSim.FlightDynamics.Performance;
using WingSim.Packages.Performance;
using WingSim.Simulation.Performance;

namespace WingSim.Game.Menus;

/// <summary>
/// The flight setup's take-off performance page: the selected aircraft's AFM data (package <c>performance.json</c>)
/// evaluated for the chosen runway, the weather in force there (<see cref="TakeoffWeather"/>: manual, METAR or the
/// global field) and the load, as an EFB does. Recomputed only when one of its inputs changes (the menus ask every
/// frame); a new plan is a new <see cref="TakeoffResult"/> object, so callers detect a change by reference.
/// </summary>
public sealed class TakeoffPlanner
{
    private Key _key;
    private TakeoffResult? _result;

    /// <summary>Performance for the setup's runway start in <paramref name="weather"/>, or null (no runway, no data for the aircraft).</summary>
    public TakeoffResult? Plan(FlightSetup setup, AircraftEntry? entry, in TakeoffWeather weather)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (entry?.Takeoff is not { } model || setup.Runway is not { } runway)
            return null;
        var (gross, _, cgX, _) = entry.Loading(setup);
        var key = new Key(entry.Id, setup.Airport.Ident, runway.Designator, runway.Length, runway.Threshold.Height, Math.Round(gross), Math.Round(cgX, 3),
            weather.Source, weather.OatC, weather.QnhHpa, weather.WindFromDeg, weather.WindKt, weather.Rwycc, setup.TakeoffFlaps);
        if (_result is not null && key == _key)
            return _result;
        _key = key;
        _result = model.Compute(TakeoffPlanning.Input(runway, setup.Runways, weather, gross, cgX), setup.TakeoffFlaps);
        return _result;
    }

    /// <summary>The selected aircraft's take-off flap setting to fly: the one the planner chose, or null when there is no plan.</summary>
    public static TakeoffFlapDefinition? FlapToFly(TakeoffResult? plan) => plan?.Selected.Flap;

    // Plain fields only: comparing a RunwayEndInfo record compares its GeodeticPosition through the default
    // comparer, which boxes (64 B per menu frame).
    private readonly record struct Key(string Aircraft, string Airport, string Runway, double Length, double Elevation, double Gross, double Cg,
        TakeoffWeatherSource Source, double Oat, double Qnh, double WindFrom, double WindKt, int Rwycc, string? Flaps);
}
