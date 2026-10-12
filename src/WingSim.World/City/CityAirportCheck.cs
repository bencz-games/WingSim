using WingSim.Core.Geodesy;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;
using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>A city building that violates an airport: what it is and why.</summary>
public readonly record struct CityAirportViolation(long OsmId, bool Synthetic, double Latitude, double Longitude, string Reason);

/// <summary>
/// An airport's keep-out for the city, from the same layout W3 renders (OurAirports + OSM): a building violates it when a
/// footprint vertex or its centroid lies on the pavement (runways, taxiways, aprons, any surface piece) or inside the
/// aerodrome boundary, when the footprint contains a pavement vertex, or when it comes within half the width of an airport
/// service road. The bake removes violators (<c>worldgen city</c>), the acceptance check counts them
/// (<see cref="CityAirportCheck"/>). Thread-safe after construction.
/// </summary>
public sealed class AirportKeepOut
{
    private const double GridCell = 100;
    private readonly AirportLayout _layout;
    private readonly List<PlanPoint[]> _boundary;
    private readonly Dictionary<(int, int), List<PlanPoint>> _pavementVertices = [];
    private readonly (double MinE, double MinN, double MaxE, double MaxN) _extent;

    public AirportKeepOut(AirportLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _layout = layout;
        _boundary = [.. layout.Features.Boundary.Where(r => r.Length >= 3)];
        double minE = double.MaxValue, minN = double.MaxValue, maxE = double.MinValue, maxN = double.MinValue;
        foreach (var v in layout.Surface.Vertices)
        {
            var p = v.Position;
            var key = ((int)Math.Floor(p.East / GridCell), (int)Math.Floor(p.North / GridCell));
            if (!_pavementVertices.TryGetValue(key, out var list))
                _pavementVertices[key] = list = [];
            list.Add(p);
            minE = Math.Min(minE, p.East);
            maxE = Math.Max(maxE, p.East);
            minN = Math.Min(minN, p.North);
            maxN = Math.Max(maxN, p.North);
        }
        foreach (var p in _boundary.SelectMany(r => r).Concat(layout.Features.ServiceRoads.SelectMany(r => r.Points)))
        {
            minE = Math.Min(minE, p.East);
            maxE = Math.Max(maxE, p.East);
            minN = Math.Min(minN, p.North);
            maxN = Math.Max(maxN, p.North);
        }
        _extent = (minE - 100, minN - 100, maxE + 100, maxN + 100);
        // The same box in degrees (generous: 200 m more), for a cheap test before projecting a footprint.
        var r = layout.Reference;
        double mPerDegLat = TileId.MetresPerDegree, mPerDegLon = mPerDegLat * Math.Cos(r.Latitude);
        BoundsDegrees = (r.LatitudeDegrees + (_extent.MinN - 200) / mPerDegLat, r.LongitudeDegrees + (_extent.MinE - 200) / mPerDegLon,
            r.LatitudeDegrees + (_extent.MaxN + 200) / mPerDegLat, r.LongitudeDegrees + (_extent.MaxE + 200) / mPerDegLon);
    }

    /// <summary>Box of everything the keep-out covers, degrees (with a margin).</summary>
    public (double South, double West, double North, double East) BoundsDegrees { get; }

    public string Code => _layout.Code;

    /// <summary>Why a footprint (outer ring, degrees) violates the airport, or null.</summary>
    public string? Violation(IReadOnlyList<(double Lat, double Lon)> footprint)
    {
        ArgumentNullException.ThrowIfNull(footprint);
        var (bs, bw, bn, be) = BoundsDegrees;
        bool near = false;
        foreach (var (lat, lon) in footprint)
        {
            if (lat >= bs && lat <= bn && lon >= bw && lon <= be)
            {
                near = true;
                break;
            }
        }
        if (!near)
            return null;
        var frame = _layout.Frame;
        var ring = new PlanPoint[footprint.Count];
        for (int k = 0; k < ring.Length; k++)
            ring[k] = PlanPoint.FromGeodetic(frame, GeodeticPosition.FromDegrees(footprint[k].Lat, footprint[k].Lon, 0));
        double minE = ring.Min(p => p.East), maxE = ring.Max(p => p.East), minN = ring.Min(p => p.North), maxN = ring.Max(p => p.North);
        if (maxE < _extent.MinE || minE > _extent.MaxE || maxN < _extent.MinN || minN > _extent.MaxN)
            return null;
        var centroid = FootprintGeometry.Centroid(ring);
        foreach (var p in ring.Append(centroid))
        {
            if (_layout.Surface.TryLocate(p, out var piece))
                return $"on {piece.Kind}";
            foreach (var r in _boundary)
            {
                if (Polygons.Contains(r, p))
                    return "inside the aerodrome boundary";
            }
        }
        for (int x = (int)Math.Floor(minE / GridCell); x <= (int)Math.Floor(maxE / GridCell); x++)
        {
            for (int y = (int)Math.Floor(minN / GridCell); y <= (int)Math.Floor(maxN / GridCell); y++)
            {
                if (!_pavementVertices.TryGetValue((x, y), out var list))
                    continue;
                foreach (var q in list)
                {
                    if (q.East >= minE && q.East <= maxE && q.North >= minN && q.North <= maxN && Polygons.Contains(ring, q))
                        return "contains pavement";
                }
            }
        }
        foreach (var road in _layout.Features.ServiceRoads)
        {
            for (int k = 1; k < road.Points.Length; k++)
            {
                foreach (var p in ring.Append(centroid))
                {
                    if (Polygons.DistanceToSegment(p, road.Points[k - 1], road.Points[k]) < 0.5 * road.Width)
                        return "on a service road";
                }
            }
        }
        return null;
    }
}

/// <summary>Acceptance check of baked city tiles against airport layouts (<c>worldgen city-check</c>, tests).</summary>
public static class CityAirportCheck
{
    public static List<CityAirportViolation> Check(AirportLayout layout, IEnumerable<CityTile> tiles)
    {
        ArgumentNullException.ThrowIfNull(tiles);
        var keepOut = new AirportKeepOut(layout);
        var result = new List<CityAirportViolation>();
        foreach (var tile in tiles)
        {
            for (int b = 0; b < tile.Buildings.Length; b++)
            {
                var building = tile.Buildings[b];
                var (start, end) = tile.Ring(building.FirstRing);
                var ring = new (double, double)[end - start];
                for (int k = start; k < end; k++)
                    ring[k - start] = (tile.Latitudes[k], tile.Longitudes[k]);
                if (keepOut.Violation(ring) is { } reason)
                {
                    var (bs, bw, bn, be) = tile.Bounds[b];
                    result.Add(new CityAirportViolation(building.OsmId, (building.Flags & BuildingTraits.Synthetic) != 0, 0.5 * (bs + bn), 0.5 * (bw + be), reason));
                }
            }
        }
        return result;
    }

    /// <summary>The city tiles within <paramref name="radius"/> metres of the layout's reference point.</summary>
    public static IEnumerable<CityTile> TilesAround(CityTileStore store, AirportLayout layout, double radius)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(layout);
        var r = layout.Reference;
        double lat = r.LatitudeDegrees, lon = r.LongitudeDegrees;
        double dLat = radius / TileId.MetresPerDegree, dLon = dLat / Math.Cos(lat * Math.PI / 180);
        var nw = TileId.FromDegrees(CityTiles.Level, lat + dLat, lon - dLon);
        var se = TileId.FromDegrees(CityTiles.Level, lat - dLat, lon + dLon);
        for (int y = nw.Y; y <= se.Y; y++)
        {
            for (int x = nw.X; x <= se.X; x++)
            {
                if (store.Load(new TileId(CityTiles.Level, x, y)) is { } tile)
                    yield return tile;
            }
        }
    }
}
