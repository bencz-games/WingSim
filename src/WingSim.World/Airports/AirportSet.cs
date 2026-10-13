using WingSim.Physics.Contact;
using WingSim.World.Terrain;

namespace WingSim.World.Airports;

/// <summary>
/// The airports currently in memory, as the terrain contracts see them (<see cref="IAirportSurfaces"/>,
/// <see cref="ITerrainFlattening"/>). The set is an immutable array swapped atomically by the streamer
/// on the main thread, so queries from physics (main thread) and from terrain tile builders (worker
/// threads) never see a half-updated list; each query allocates nothing.
/// <para>
/// Surface type ids are <c>(int)</c><see cref="SurfaceType"/> (Asphalt 0, Concrete 1, Grass 2, Dirt 3,
/// Water 4, Gravel 5).
/// </para>
/// </summary>
public sealed class AirportSet : IAirportSurfaces, ITerrainFlattening
{
    private volatile LoadedAirport[] _airports = [];

    /// <summary>
    /// Raised (on the thread that changed the set) after a fully loaded airport was added or removed: terrain
    /// built with <see cref="TryFlatten"/> inside its <see cref="LoadedAirport.BoundsDegrees"/> must be rebuilt.
    /// Lights-only airports (far away) neither flatten the terrain nor carry the gear, so they raise nothing.
    /// </summary>
    public event Action<LoadedAirport>? Changed;

    /// <summary>Snapshot of the loaded airports.</summary>
    public IReadOnlyList<LoadedAirport> Airports => _airports;

    public void Add(LoadedAirport airport)
    {
        // A newer load of the same database airport (lights → full detail) replaces the older one.
        _airports = [.. _airports.Where(a => airport.DatabaseIndex < 0 ? !ReferenceEquals(a, airport) : a.DatabaseIndex != airport.DatabaseIndex), airport];
        if (airport.Detail == AirportDetail.Full)
            Changed?.Invoke(airport);
    }

    public void Remove(LoadedAirport airport)
    {
        _airports = [.. _airports.Where(a => !ReferenceEquals(a, airport))];
        if (airport.Detail == AirportDetail.Full)
            Changed?.Invoke(airport);
    }

    /// <summary>The loaded airport with a database index, or null.</summary>
    public LoadedAirport? Find(int databaseIndex)
    {
        foreach (var a in _airports)
        {
            if (a.DatabaseIndex == databaseIndex)
                return a;
        }
        return null;
    }

    /// <inheritdoc />
    public bool TryGetSurface(double latitudeRad, double longitudeRad, out double height, out int surfaceType)
    {
        bool found = TryGetSurface(latitudeRad, longitudeRad, out height, out var surface, out _);
        surfaceType = (int)surface;
        return found;
    }

    /// <inheritdoc />
    public bool TryGetSurface(double latitudeRad, double longitudeRad, out double height, out int surfaceType, out int rwycc,
        out double contaminantDepth)
    {
        bool found = TryGetSurface(latitudeRad, longitudeRad, out height, out var surface, out var airport);
        surfaceType = (int)surface;
        var condition = airport?.Condition ?? AirportRunwayCondition.Dry;
        rwycc = condition.Rwycc;
        contaminantDepth = condition.ContaminantDepthMm * 0.001;
        return found;
    }

    /// <summary>Surface at a point with its airport (for the normal and the runway condition).</summary>
    public bool TryGetSurface(double latitudeRad, double longitudeRad, out double height, out SurfaceType surface, out LoadedAirport? airport)
    {
        var list = _airports;
        foreach (var a in list)
        {
            if (a.Detail != AirportDetail.Full || !a.Covers(latitudeRad, longitudeRad))
                continue;
            if (a.TryGetSurface(a.ToPlan(latitudeRad, longitudeRad), out height, out surface, out _))
            {
                airport = a;
                return true;
            }
        }
        height = 0;
        surface = SurfaceType.Grass;
        airport = null;
        return false;
    }

    /// <inheritdoc />
    public bool TryFlatten(double latitudeRad, double longitudeRad, double terrainHeight, out double height)
    {
        var list = _airports;
        height = terrainHeight;
        bool any = false;
        double best = double.MaxValue;
        foreach (var a in list)
        {
            if (a.Detail != AirportDetail.Full || !a.Covers(latitudeRad, longitudeRad))
                continue;
            var p = a.ToPlan(latitudeRad, longitudeRad);
            if (!a.TryFlatten(p, terrainHeight, out double h))
                continue;
            // Overlapping rings (neighbouring airfields): the airport whose footprint is nearest wins.
            double d = a.Footprint.Sample(p);
            if (d < best)
            {
                best = d;
                height = h;
                any = true;
            }
        }
        return any;
    }

    /// <summary>The loaded airport nearest a point (by distance to its reference point), or null.</summary>
    public LoadedAirport? Nearest(double latitudeDeg, double longitudeDeg)
    {
        LoadedAirport? best = null;
        double bestD = double.MaxValue;
        foreach (var a in _airports)
        {
            var r = a.Layout.Reference;
            double d = Database.AirportDatabase.Distance(latitudeDeg, longitudeDeg, r.LatitudeDegrees, r.LongitudeDegrees);
            if (d < bestD)
            {
                bestD = d;
                best = a;
            }
        }
        return best;
    }
}
