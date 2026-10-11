using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;

namespace WingSim.Game;

/// <summary>
/// The airport data a game run shares between the flight-setup menus and every world it builds (workstream
/// W3): the OurAirports database, the OpenStreetMap client (cache and downloads) and the catalog the menus
/// search. Opened once at start-up; worlds come and go as the user repositions between airports.
/// </summary>
public sealed class AirportServices : IDisposable
{
    private AirportServices(AirportDatabase database, OverpassClient? osm)
    {
        Database = database;
        Osm = osm;
        Catalog = new AirportCatalog(database, osm);
    }

    public AirportDatabase Database { get; }

    /// <summary>OpenStreetMap layouts (null with <c>--osm off</c>).</summary>
    public OverpassClient? Osm { get; }

    public AirportCatalog Catalog { get; }

    /// <summary>
    /// Opens the database (downloading and compiling OurAirports on the first run unless <c>--osm off</c> or
    /// <c>--offline</c>). Null when there is none: the game then falls back to the synthetic test field.
    /// </summary>
    public static AirportServices? Open(CommandLineOptions options, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(options);
        var db = AirportDataStore.Open(log, allowDownload: options.Osm && !options.Offline);
        return db is null ? null : new AirportServices(db, options.Osm ? new OverpassClient() : null);
    }

    public void Dispose() => Osm?.Dispose();
}
