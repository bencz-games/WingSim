using WingSim.Core.Units;
using WingSim.FlightDynamics.Performance;
using WingSim.World.Airports;

namespace WingSim.Simulation.Performance;

/// <summary>
/// The take-off calculator's input for a runway start, as an EFB builds it: the distance available from the line-up
/// point, the field's pressure altitude from the QNH, the OAT, the reported wind's component along the runway, the slope
/// from the threshold elevations, the RWYCC, the mass and the CG. The flight-setup menu and the tests build it here, so
/// what the plan is computed from is defined once.
/// </summary>
public static class TakeoffPlanning
{
    /// <summary>
    /// The runway start lines the aircraft up this far from the runway end (the game's AirportSession.TakeoffPosition),
    /// so the distance behind it is not available for the take-off, m.
    /// </summary>
    public const double LineUpDistance = 60;

    /// <summary>The calculator input for a take-off from <paramref name="runway"/> in <paramref name="weather"/>.</summary>
    /// <param name="runway">The departure runway end (threshold height = elevation above MSL, m).</param>
    /// <param name="runways">Every runway end of the aerodrome (for the slope: the reciprocal end's elevation).</param>
    /// <param name="weather">The weather the plan uses.</param>
    /// <param name="grossMass">Take-off mass, kg.</param>
    /// <param name="cgX">Take-off CG, body x (m); NaN = unknown.</param>
    public static TakeoffInput Input(RunwayEndInfo runway, IReadOnlyList<RunwayEndInfo> runways, in TakeoffWeather weather, double grossMass,
        double cgX = double.NaN)
    {
        ArgumentNullException.ThrowIfNull(runway);
        ArgumentNullException.ThrowIfNull(runways);
        double elevationFt = runway.Threshold.Height * Units.MetersToFeet;
        return new TakeoffInput(Math.Max(0, runway.Length - LineUpDistance), PressureAltitudeFt(elevationFt, weather.QnhHpa), weather.OatC,
            weather.HeadwindKt(runway.HeadingDeg), SlopePercent(runways, runway), weather.Rwycc, grossMass, cgX);
    }

    /// <summary>Pressure altitude, ft, of a field at <paramref name="elevationFt"/> with <paramref name="qnhHpa"/> (ISA pressure–height relation, ≈ 27 ft/hPa near sea level).</summary>
    public static double PressureAltitudeFt(double elevationFt, double qnhHpa) =>
        elevationFt + 145442.16 * (1 - Math.Pow(qnhHpa / 1013.25, 0.190263));

    /// <summary>
    /// Mean slope of a runway in its take-off direction, % (+ uphill): the elevation difference of its two ends
    /// (the catalog's threshold elevations, OurAirports le/he_elevation_ft) over its length; 0 when the other end is
    /// not listed. Clamped to ±2 % (ICAO Annex 14 allows 1 % on code 4 runways; anything beyond is a data error).
    /// </summary>
    public static double SlopePercent(IReadOnlyList<RunwayEndInfo> runways, RunwayEndInfo runway)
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
}
