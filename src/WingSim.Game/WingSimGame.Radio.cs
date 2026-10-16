using WingSim.Core.Geodesy;
using WingSim.Simulation;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Navigation;

namespace WingSim.Game;

/// <summary>
/// The radio navigation environment of a world (research 14 A4 §6): the world's navaids (OurAirports
/// <c>navaids.csv</c>, read once per run) and an ILS synthesized for every runway end of the world's airport, over the
/// world's ground for the line of sight. Every aircraft's receivers tune into it; the magnetic sensors get the date.
/// </summary>
public sealed partial class WingSimGame
{
    private static readonly Lazy<NavaidDatabase> NavaidBase = new(LoadNavaids);
    private RadioEnvironment? _radio;

    private static NavaidDatabase LoadNavaids()
    {
        var path = Path.Combine(AirportDataStore.AirportsDirectory, "navaids.csv");
        if (!File.Exists(path))
            return new NavaidDatabase();
        using var reader = new StreamReader(path);
        // MSL elevations: the geoid is applied per world (the base is shared), so the stations sit at MSL here; the
        // ≤ 100 m of undulation is negligible against the line-of-sight profile's own sampling.
        return NavaidDatabase.FromOurAirports(reader);
    }

    /// <summary>Builds the radio environment of a world just installed: navaids plus its airport's ILS.</summary>
    private void BuildRadio(GameWorld world, AirportInfo airport)
    {
        var db = NavaidBase.Value.Copy();
        foreach (var end in _airports.GetRunways(airport.Ident))
        {
            if (end.Arrivals && end.Length >= 1200)
                db.AddIls(airport.Ident, end, geoidUndulation: world.GeoidUndulation(end.Threshold.Latitude, end.Threshold.Longitude));
        }
        _radio = new RadioEnvironment(db, world.Ground);
    }

    /// <summary>Connects an aircraft's receivers and magnetic sensors to the world's radio environment and date.</summary>
    private void BindAvionicsEnvironment(AircraftEntity aircraft)
    {
        aircraft.FlightModel.RadioEnvironment = _radio;
        aircraft.FlightModel.DecimalYear = WorldMagneticModel.DecimalYear(_setup.Utc.ToUniversalTime());
    }
}
