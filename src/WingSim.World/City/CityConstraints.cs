using WingSim.World.City.Osm;

namespace WingSim.World.City;

/// <summary>
/// Where the city must not put buildings, from the OSM areas of the extract: aerodromes (their buildings are the
/// airports' own, W3, and nothing is invented there), aprons and runway/taxiway areas and centre lines, parking, and land
/// that is not built up. The bake drops OSM buildings that touch an aerodrome; the procedural infill avoids all of them
/// (<see cref="CityInfill"/>). Polygons are kept in degrees with their bounding boxes; lookups are linear over the few
/// areas whose box contains the point (thread-safe, read-only).
/// </summary>
public sealed class CityConstraints
{
    /// <summary>Clearance of infill around an aerodrome's boundary, m (fences, perimeter roads, approach lights).</summary>
    public const double AerodromeBuffer = 150;

    /// <summary>Clearance of infill around aprons and runway/taxiway areas, and beyond runway/taxiway centre-line half widths, m.</summary>
    public const double AerowayBuffer = 30;

    /// <summary>Clearance of infill around parking lots, m.</summary>
    public const double ParkingBuffer = 3;

    /// <summary>Clearance of infill from railway centre lines, m.</summary>
    public const double RailwayClearance = 8;

    public sealed record Area(OsmAreaKind Kind, (double Lat, double Lon)[] Outer, (double Lat, double Lon)[][] Holes, double South, double West, double North, double East);

    private readonly List<Area> _areas = [];
    private readonly List<Area> _aerodromes = [];

    public CityConstraints(IEnumerable<OsmAreaFeature> areas, IEnumerable<OsmLineFeature> aeroways, IEnumerable<OsmLineFeature> railways)
    {
        ArgumentNullException.ThrowIfNull(areas);
        foreach (var a in areas)
        {
            var outer = a.Rings[0];
            var area = new Area(a.Kind, outer, [.. a.Rings.Skip(1)], outer.Min(p => p.Lat), outer.Min(p => p.Lon), outer.Max(p => p.Lat), outer.Max(p => p.Lon));
            _areas.Add(area);
            if (a.Kind == OsmAreaKind.Aerodrome)
                _aerodromes.Add(area);
        }
        Aeroways = [.. aeroways];
        Railways = [.. railways];
    }

    public static readonly CityConstraints Empty = new([], [], []);

    public IReadOnlyList<Area> Areas => _areas;
    public IReadOnlyList<Area> Aerodromes => _aerodromes;
    public IReadOnlyList<OsmLineFeature> Aeroways { get; }
    public IReadOnlyList<OsmLineFeature> Railways { get; }

    /// <summary>Buffer of infill around an area of a kind, m.</summary>
    public static double Buffer(OsmAreaKind kind) => kind switch
    {
        OsmAreaKind.Aerodrome => AerodromeBuffer,
        OsmAreaKind.Aeroway => AerowayBuffer,
        OsmAreaKind.Parking => ParkingBuffer,
        _ => 0,
    };

    /// <summary>Paved width of a runway or taxiway centre line (its <c>width</c> tag, else 45 m or 23 m), m.</summary>
    public static double AerowayWidth(OsmLineFeature line)
    {
        ArgumentNullException.ThrowIfNull(line);
        double width = BuildingTags.ParseLength(line.Tags.GetValueOrDefault("width"));
        return width > 0 ? width : line.Tags.GetValueOrDefault("aeroway") == "runway" ? 45 : 23;
    }

    /// <summary>True when the point (degrees) lies inside an aerodrome boundary.</summary>
    public bool InAerodrome(double lat, double lon)
    {
        foreach (var a in _aerodromes)
        {
            if (lat < a.South || lat > a.North || lon < a.West || lon > a.East)
                continue;
            if (Inside(a, lat, lon))
                return true;
        }
        return false;
    }

    /// <summary>True when any point of the rings (or their centroid) lies inside an aerodrome boundary.</summary>
    public bool TouchesAerodrome(IReadOnlyList<(double Lat, double Lon)[]> rings, double centroidLat, double centroidLon)
    {
        ArgumentNullException.ThrowIfNull(rings);
        if (_aerodromes.Count == 0)
            return false;
        if (InAerodrome(centroidLat, centroidLon))
            return true;
        foreach (var p in rings[0])
        {
            if (InAerodrome(p.Lat, p.Lon))
                return true;
        }
        return false;
    }

    /// <summary>Even-odd containment in an area with its holes.</summary>
    public static bool Inside(Area area, double lat, double lon)
    {
        ArgumentNullException.ThrowIfNull(area);
        if (!CityExtractor.Contains(area.Outer, (lat, lon)))
            return false;
        foreach (var h in area.Holes)
        {
            if (CityExtractor.Contains(h, (lat, lon)))
                return false;
        }
        return true;
    }
}
