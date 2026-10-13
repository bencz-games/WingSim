using WingSim.Core.Mathematics;
using WingSim.Environment.Surface;
using WingSim.FlightDynamics.Performance;
using WingSim.Packages.Performance;

namespace WingSim.Game.Menus;

/// <summary>
/// The flight setup's take-off performance page: the selected aircraft's AFM data (package <c>performance.json</c>)
/// evaluated for the chosen runway, the weather and the load, as an EFB does. Recomputed only when one of its
/// inputs changes (the menus ask every frame).
/// </summary>
public sealed class TakeoffPlanner
{
    /// <summary>
    /// The runway start lines the aircraft up this far from the runway end (AirportSession.TakeoffPosition), so the
    /// distance behind it is not available for the take-off.
    /// </summary>
    public const double LineUpDistance = 60;

    private Key _key;
    private TakeoffResult? _result;

    /// <summary>Performance for the setup's runway start, or null (no runway, other start, no data for the aircraft).</summary>
    public TakeoffResult? Plan(FlightSetup setup, AircraftEntry? entry)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (entry?.Takeoff is not { } model || setup.Runway is not { } runway)
            return null;
        var (gross, _, cgX, _) = entry.Loading(setup.FuelFraction, setup.Payload);
        var w = setup.Weather;
        var key = new Key(entry.Id, setup.Airport.Ident, runway.Designator, runway.Length, runway.Threshold.Height, Math.Round(gross), Math.Round(cgX, 3), w.SurfaceTemperatureC, w.QnhHpa, w.SurfaceWind.FromDirectionDeg, w.SurfaceWind.SpeedKt,
            w.RunwayCondition.Contaminant, w.RunwayCondition.DepthMm, setup.TakeoffFlaps);
        if (_result is not null && key == _key)
            return _result;
        _key = key;
        _result = model.Compute(Input(setup, runway, gross) with { CgX = cgX }, setup.TakeoffFlaps);
        return _result;
    }

    /// <summary>The calculator input for a runway start: available distance, pressure altitude, OAT, wind component, RWYCC, mass.</summary>
    public static TakeoffInput Input(FlightSetup setup, World.Airports.RunwayEndInfo runway, double grossMass)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(runway);
        var w = setup.Weather;
        double elevationFt = runway.Threshold.Height * Core.Units.Units.MetersToFeet;
        // Pressure altitude from the QNH (ISA pressure–height relation, ≈ 27 ft/hPa near sea level).
        double pressureAltitude = elevationFt + 145442.16 * (1 - Math.Pow(w.QnhHpa / 1013.25, 0.190263));
        double windAngle = (w.SurfaceWind.FromDirectionDeg - runway.HeadingDeg) * MathUtil.DegToRad;
        double headwind = w.SurfaceWind.SpeedKt * Math.Cos(windAngle);
        int rwycc = w.BuildRunwayReport().Touchdown.Rwycc;
        return new TakeoffInput(Math.Max(0, runway.Length - LineUpDistance), pressureAltitude, w.SurfaceTemperatureC, headwind,
            SlopePercent(setup.Runways, runway), rwycc, grossMass);
    }

    /// <summary>
    /// Mean slope of a runway in its take-off direction, % (+ uphill): the elevation difference of its two ends
    /// (the catalog's threshold elevations, OurAirports le/he_elevation_ft) over its length; 0 when the other end is
    /// not listed. Clamped to ±2 % (ICAO Annex 14 allows 1 % on code 4 runways; anything beyond is a data error).
    /// </summary>
    public static double SlopePercent(IReadOnlyList<World.Airports.RunwayEndInfo> runways, World.Airports.RunwayEndInfo runway)
    {
        ArgumentNullException.ThrowIfNull(runways);
        ArgumentNullException.ThrowIfNull(runway);
        if (!(runway.Length > 0))
            return 0;
        for (int i = 0; i < runways.Count; i++)
        {
            var other = runways[i];
            if (string.Equals(other.Designator, runway.ReciprocalDesignator, StringComparison.OrdinalIgnoreCase))
                return Math.Clamp(100 * (other.Threshold.Height - runway.Threshold.Height) / runway.Length, -2, 2);
        }
        return 0;
    }

    /// <summary>The selected aircraft's take-off flap setting to fly: the one the planner chose, or null when there is no plan.</summary>
    public static TakeoffFlapDefinition? FlapToFly(TakeoffResult? plan) => plan?.Selected.Flap;

    // Plain fields only: comparing a RunwayEndInfo record compares its GeodeticPosition through the default
    // comparer, which boxes (64 B per menu frame).
    private readonly record struct Key(string Aircraft, string Airport, string Runway, double Length, double Elevation, double Gross, double Cg, double Oat, double Qnh, double WindFrom,
        double WindKt, RunwayContaminant Contaminant, double Depth, string? Flaps);
}
