using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;
using WingSim.World.Airports.Packages;

namespace WingSim.Game;

/// <summary>
/// The airport data a game run shares between the flight-setup menus and every world it builds (workstream
/// W3): the OurAirports database, the OpenStreetMap client (cache and downloads) and the catalog the menus
/// search. Opened once at start-up; worlds come and go as the user repositions between airports. The optional airport packages (<c>data/airports/&lt;ICAO&gt;</c>)
/// override the procedural layout of the few airports that have one, in the menus and in the world alike.
/// </summary>
public sealed class AirportServices : IDisposable
{
    private AirportServices(AirportDatabase database, OverpassClient? osm, AirportPackageLibrary packages)
    {
        Database = database;
        Osm = osm;
        Packages = packages;
        Catalog = new AirportCatalog(database, osm, packages);
    }

    public AirportDatabase Database { get; }

    /// <summary>OpenStreetMap layouts (null with <c>--osm off</c>).</summary>
    public OverpassClient? Osm { get; }

    /// <summary>Hand-made airport overrides (<c>data/airports</c>); most airports have none.</summary>
    public AirportPackageLibrary Packages { get; }

    public AirportCatalog Catalog { get; }

    /// <summary>
    /// Opens the database (downloading and compiling OurAirports on the first run unless <c>--osm off</c> or
    /// <c>--offline</c>). Null when there is none: the game then falls back to the synthetic test field.
    /// </summary>
    public static AirportServices? Open(CommandLineOptions options, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(log);
        var db = AirportDataStore.Open(log, allowDownload: options.Osm && !options.Offline);
        if (db is null)
            return null;
        var packages = AirportPackageLibrary.Load(Path.Combine(AppContext.BaseDirectory, "data", "airports"), log);
        if (packages.Packages.Count > 0)
            log($"Airport packages: {string.Join(", ", packages.Packages.Select(p => p.Icao).Order())}");
        return new AirportServices(db, options.Osm ? new OverpassClient() : null, packages);
    }

    public void Dispose() => Osm?.Dispose();
}
