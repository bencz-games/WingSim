using WingSim.World.Airports;
using WingSim.World.City.Osm;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;

namespace WingSim.World.City;

/// <summary>
/// Procedural infill where OSM has the streets but not the buildings (docs/WORLD_DATA.md §9.3): on built-up land
/// (ESA WorldCover, W2's surface layer) whose mapped building cover within 120 m is under
/// <see cref="MappedCoverThreshold"/>, a row of lots is laid along each side of every local street (frontage
/// 8–14 m, set back 1–4 m from the kerb, 10–22 m deep), each lot a box house whose storeys and roof follow the
/// mix of Brazilian low-rise residential areas (1–4 storeys, half with flat concrete slabs). A lot is kept only
/// when its corners, edge midpoints and centre are built-up land, dry, off every road and clear of mapped and
/// earlier synthetic buildings. Every such building carries <see cref="BuildingTraits.Synthetic"/>, id 0: never
/// mistaken for data.
/// </summary>
public static class CityInfill
{
    /// <summary>Mapped building cover (fraction of the 120 m neighbourhood) below which a street gets infill.</summary>
    public const double MappedCoverThreshold = 0.04;

    private const double Cell = 4; // raster resolution, m

    /// <summary>Free strip between a road's edge and an infill lot (and the least setback), m.</summary>
    public const double RoadClearance = 2;
    private const int Window = 15; // 15 cells = 60 m half-window → 120 m neighbourhood

    // Not service roads: they run through car parks, industrial yards and airports, not along residential lots.
    private static readonly HashSet<string> LocalStreets = ["residential", "unclassified", "living_street", "tertiary", "secondary", "road"];

    /// <summary>Builds the infill of a region (city tiles in parallel). No surface layer on disk: no infill.</summary>
    public static List<BakedBuilding> Generate(string dataDirectory, IReadOnlyList<BakedBuilding> mapped, IReadOnlyList<OsmLineFeature> roads,
        CityConstraints constraints, double south, double west, double north, double east, int threads, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(mapped);
        ArgumentNullException.ThrowIfNull(roads);
        ArgumentNullException.ThrowIfNull(constraints);
        var surface = new SurfaceSource(dataDirectory);
        ISurfaceClass source = surface;
        return Generate(source, mapped, roads, constraints, south, west, north, east, threads, log);
    }

    /// <summary>Land class and water at a point (the surface layer; tests give their own).</summary>
    public interface ISurfaceClass
    {
        /// <summary>False where no surface layer covers the point.</summary>
        bool TrySample(double lat, double lon, out bool builtUp, out bool water);
    }

    /// <summary>The infill of a region from a surface source.</summary>
    public static List<BakedBuilding> Generate(ISurfaceClass surface, IReadOnlyList<BakedBuilding> mapped, IReadOnlyList<OsmLineFeature> roads,
        CityConstraints constraints, double south, double west, double north, double east, int threads, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(mapped);
        ArgumentNullException.ThrowIfNull(roads);
        ArgumentNullException.ThrowIfNull(constraints);
        // Index features by city tile (with neighbours: a feature near an edge matters on both sides).
        var buildingsByTile = new Dictionary<TileId, List<BakedBuilding>>();
        foreach (var b in mapped)
            Add(buildingsByTile, TileId.FromDegrees(CityTiles.Level, b.CentroidLat, b.CentroidLon), b);
        var roadsByTile = new Dictionary<TileId, List<OsmLineFeature>>();
        foreach (var r in roads)
        {
            var seen = new HashSet<TileId>();
            foreach (var p in r.Points)
            {
                var id = TileId.FromDegrees(CityTiles.Level, p.Lat, p.Lon);
                if (seen.Add(id))
                    Add(roadsByTile, id, r);
            }
        }
        var tiles = new List<TileId>();
        var first = TileId.FromDegrees(CityTiles.Level, north, west);
        var last = TileId.FromDegrees(CityTiles.Level, south, east);
        for (int y = first.Y; y <= last.Y; y++)
        {
            for (int x = first.X; x <= last.X; x++)
                tiles.Add(new TileId(CityTiles.Level, x, y));
        }
        var result = new List<BakedBuilding>();
        int noSurface = 0;
        Parallel.ForEach(tiles, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, id =>
        {
            if (!roadsByTile.ContainsKey(id))
                return;
            var near = new List<BakedBuilding>();
            var nearRoads = new HashSet<OsmLineFeature>();
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    var n = new TileId(id.Level, id.X + dx, id.Y + dy);
                    if (buildingsByTile.TryGetValue(n, out var bl))
                        near.AddRange(bl);
                    if (roadsByTile.TryGetValue(n, out var rl))
                        nearRoads.UnionWith(rl);
                }
            }
            var built = Tile(id, surface, near, [.. nearRoads.OrderBy(r => r.Id)], constraints);
            if (built is null)
            {
                Interlocked.Increment(ref noSurface);
                return;
            }
            lock (result)
                result.AddRange(built);
        });
        log?.Invoke($"  infill: {result.Count:N0} synthetic buildings{(noSurface > 0 ? $" ({noSurface} tiles without a surface layer skipped)" : "")}");
        return result;
    }

    private static void Add<T>(Dictionary<TileId, List<T>> map, TileId id, T item)
    {
        if (!map.TryGetValue(id, out var list))
            map[id] = list = [];
        list.Add(item);
    }

    /// <summary>The infill of one city tile; null when the surface layer is missing there.</summary>
    private static List<BakedBuilding>? Tile(TileId id, ISurfaceClass surface, List<BakedBuilding> mapped, List<OsmLineFeature> roads, CityConstraints constraints)
    {
        double lat0 = id.CentreLatitude, lon0 = id.CentreLongitude;
        var sw = FootprintGeometry.ToLocal(id.South, id.West, lat0, lon0);
        var ne = FootprintGeometry.ToLocal(id.North, id.East, lat0, lon0);
        double x0 = sw.East, y0 = sw.North;
        int w = (int)Math.Ceiling((ne.East - sw.East) / Cell), h = (int)Math.Ceiling((ne.North - sw.North) / Cell);
        // Raster bits: 1 built-up, 2 water, 4 road, 8 mapped building (+2 m), 16 synthetic, 32 forbidden (constraints).
        var mask = new byte[w * h];
        bool any = false;
        for (int j = 0; j < h; j++)
        {
            for (int i = 0; i < w; i++)
            {
                var (lat, lon) = FootprintGeometry.ToGeodetic(new PlanPoint(x0 + (i + 0.5) * Cell, y0 + (j + 0.5) * Cell), lat0, lon0);
                if (!surface.TrySample(lat, lon, out bool builtUp, out bool water))
                    continue;
                any = true;
                byte m = 0;
                if (builtUp)
                    m |= 1;
                if (water)
                    m |= 2;
                mask[j * w + i] = m;
            }
        }
        if (!any)
            return null;
        void Stamp(PlanPoint a, PlanPoint b, double radius, byte bit)
        {
            int i0 = Math.Max(0, (int)((Math.Min(a.East, b.East) - radius - x0) / Cell)), i1 = Math.Min(w - 1, (int)((Math.Max(a.East, b.East) + radius - x0) / Cell));
            int j0 = Math.Max(0, (int)((Math.Min(a.North, b.North) - radius - y0) / Cell)), j1 = Math.Min(h - 1, (int)((Math.Max(a.North, b.North) + radius - y0) / Cell));
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    var p = new PlanPoint(x0 + (i + 0.5) * Cell, y0 + (j + 0.5) * Cell);
                    if (WingSim.World.Airports.Geometry.Polygons.DistanceToSegment(p, a, b) <= radius)
                        mask[j * w + i] |= bit;
                }
            }
        }
        var local = roads.Select(r => (Road: r, Points: r.Points.Select(p => FootprintGeometry.ToLocal(p.Lat, p.Lon, lat0, lon0)).ToArray())).ToList();
        foreach (var (road, pts) in local)
        {
            double half = 0.5 * CityBaker.DefaultRoadWidth(road.Tags.GetValueOrDefault("highway") ?? "");
            for (int k = 1; k < pts.Length; k++)
                Stamp(pts[k - 1], pts[k], half + RoadClearance, 4);
        }
        // Constraints: railways, runway and taxiway centre lines, and the areas (aerodromes with their buffer, aprons,
        // parking, land that is not built up) all forbid infill (bit 32).
        double tileS = id.South - 0.02, tileN = id.North + 0.02, tileW = id.West - 0.02, tileE = id.East + 0.02;
        foreach (var rail in constraints.Railways)
        {
            var pts = rail.Points;
            if (!pts.Any(p => p.Lat > tileS && p.Lat < tileN && p.Lon > tileW && p.Lon < tileE))
                continue;
            for (int k = 1; k < pts.Length; k++)
                Stamp(FootprintGeometry.ToLocal(pts[k - 1].Lat, pts[k - 1].Lon, lat0, lon0), FootprintGeometry.ToLocal(pts[k].Lat, pts[k].Lon, lat0, lon0), CityConstraints.RailwayClearance, 32);
        }
        foreach (var line in constraints.Aeroways)
        {
            var pts = line.Points;
            if (!pts.Any(p => p.Lat > tileS && p.Lat < tileN && p.Lon > tileW && p.Lon < tileE))
                continue;
            double half = 0.5 * CityConstraints.AerowayWidth(line) + CityConstraints.AerowayBuffer;
            for (int k = 1; k < pts.Length; k++)
                Stamp(FootprintGeometry.ToLocal(pts[k - 1].Lat, pts[k - 1].Lon, lat0, lon0), FootprintGeometry.ToLocal(pts[k].Lat, pts[k].Lon, lat0, lon0), half, 32);
        }
        foreach (var area in constraints.Areas)
        {
            if (area.North < tileS || area.South > tileN || area.East < tileW || area.West > tileE)
                continue;
            double buffer = CityConstraints.Buffer(area.Kind);
            var ring = area.Outer.Select(p => FootprintGeometry.ToLocal(p.Lat, p.Lon, lat0, lon0)).ToArray();
            var holes = area.Holes.Select(hole => hole.Select(p => FootprintGeometry.ToLocal(p.Lat, p.Lon, lat0, lon0)).ToArray()).ToArray();
            double s = ring.Min(p => p.North) - buffer, n = ring.Max(p => p.North) + buffer, we = ring.Min(p => p.East) - buffer, ea = ring.Max(p => p.East) + buffer;
            int i0 = Math.Max(0, (int)((we - x0) / Cell)), i1 = Math.Min(w - 1, (int)((ea - x0) / Cell));
            int j0 = Math.Max(0, (int)((s - y0) / Cell)), j1 = Math.Min(h - 1, (int)((n - y0) / Cell));
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    if ((mask[j * w + i] & 32) != 0)
                        continue;
                    var p = new PlanPoint(x0 + (i + 0.5) * Cell, y0 + (j + 0.5) * Cell);
                    bool inside = WingSim.World.Airports.Geometry.Polygons.Contains(ring, holes, p);
                    if (inside || (buffer > 0 && WingSim.World.Airports.Geometry.Polygons.DistanceToEdges(ring, p) < buffer))
                        mask[j * w + i] |= 32;
                }
            }
        }
        // Mapped buildings: their outer rings filled, plus 2 m.
        var cover = new int[w * h];
        foreach (var b in mapped)
        {
            var ring = b.Rings[0].Select(p => FootprintGeometry.ToLocal(p.Lat, p.Lon, lat0, lon0)).ToArray();
            double s = ring.Min(p => p.North), n = ring.Max(p => p.North), we = ring.Min(p => p.East), ea = ring.Max(p => p.East);
            int i0 = Math.Max(0, (int)((we - 2 - x0) / Cell)), i1 = Math.Min(w - 1, (int)((ea + 2 - x0) / Cell));
            int j0 = Math.Max(0, (int)((s - 2 - y0) / Cell)), j1 = Math.Min(h - 1, (int)((n + 2 - y0) / Cell));
            for (int j = j0; j <= j1; j++)
            {
                for (int i = i0; i <= i1; i++)
                {
                    var p = new PlanPoint(x0 + (i + 0.5) * Cell, y0 + (j + 0.5) * Cell);
                    bool inside = WingSim.World.Airports.Geometry.Polygons.Contains(ring, p);
                    if (inside || WingSim.World.Airports.Geometry.Polygons.DistanceToEdges(ring, p) < 2)
                        mask[j * w + i] |= 8;
                    if (inside)
                        cover[j * w + i] = 1;
                }
            }
        }
        // Mapped cover in the 120 m neighbourhood (summed-area table).
        var sat = new int[(w + 1) * (h + 1)];
        for (int j = 0; j < h; j++)
        {
            int row = 0;
            for (int i = 0; i < w; i++)
            {
                row += cover[j * w + i];
                sat[(j + 1) * (w + 1) + i + 1] = sat[j * (w + 1) + i + 1] + row;
            }
        }
        double MappedCover(int i, int j)
        {
            int a0 = Math.Max(0, i - Window), a1 = Math.Min(w, i + Window + 1), b0 = Math.Max(0, j - Window), b1 = Math.Min(h, j + Window + 1);
            int sum = sat[b1 * (w + 1) + a1] - sat[b0 * (w + 1) + a1] - sat[b1 * (w + 1) + a0] + sat[b0 * (w + 1) + a0];
            return sum / (double)((a1 - a0) * (b1 - b0));
        }
        bool Free(PlanPoint p)
        {
            int i = (int)((p.East - x0) / Cell), j = (int)((p.North - y0) / Cell);
            if (i < 0 || j < 0 || i >= w || j >= h)
                return false;
            return mask[j * w + i] == 1; // built-up, nothing else
        }
        void Mark(PlanPoint[] box)
        {
            double s = box.Min(p => p.North), n = box.Max(p => p.North), we = box.Min(p => p.East), ea = box.Max(p => p.East);
            for (int j = Math.Max(0, (int)((s - y0) / Cell) - 1); j <= Math.Min(h - 1, (int)((n - y0) / Cell) + 1); j++)
            {
                for (int i = Math.Max(0, (int)((we - x0) / Cell) - 1); i <= Math.Min(w - 1, (int)((ea - x0) / Cell) + 1); i++)
                    mask[j * w + i] |= 16;
            }
        }

        var result = new List<BakedBuilding>();
        foreach (var (road, pts) in local)
        {
            string highway = road.Tags.GetValueOrDefault("highway") ?? "";
            if (!LocalStreets.Contains(highway) || road.Tags.ContainsKey("bridge") || road.Tags.ContainsKey("tunnel"))
                continue;
            double half = 0.5 * CityBaker.DefaultRoadWidth(highway);
            ulong seed = CityBaker.Hash((ulong)road.Id);
            for (int k = 1; k < pts.Length; k++)
            {
                var a = pts[k - 1];
                var d = pts[k] - a;
                double len = d.Length;
                if (len < 10)
                    continue;
                var u = d * (1 / len);
                foreach (int side in (ReadOnlySpan<int>)[1, -1])
                {
                    var v = new PlanPoint(u.North, -u.East) * side; // right of travel for side = 1
                    double t = 3;
                    while (t < len - 3)
                    {
                        seed = CityBaker.Hash(seed);
                        double frontage = 8 + 6 * Unit(seed);
                        double setback = RoadClearance + 3 * Unit(seed >> 16);
                        double depth = 10 + 12 * Unit(seed >> 32);
                        if (t + frontage > len - 2)
                            break;
                        var s0 = a + u * t + v * (half + setback);
                        PlanPoint[] box = [s0, s0 + u * (frontage - 1), s0 + u * (frontage - 1) + v * depth, s0 + v * depth];
                        var centre = s0 + u * (0.5 * (frontage - 1)) + v * (0.5 * depth);
                        int ci = (int)((centre.East - x0) / Cell), cj = (int)((centre.North - y0) / Cell);
                        bool ok = ci >= 0 && cj >= 0 && ci < w && cj < h && centre.East >= x0 && centre.North >= y0
                            && MappedCover(ci, cj) < MappedCoverThreshold && Free(centre)
                            && box.All(Free) && Free((box[0] + box[1]) * 0.5) && Free((box[1] + box[2]) * 0.5) && Free((box[2] + box[3]) * 0.5) && Free((box[3] + box[0]) * 0.5);
                        if (ok)
                        {
                            Mark(box);
                            result.Add(House(box, centre, lat0, lon0, seed, side < 0));
                        }
                        t += frontage;
                    }
                }
            }
        }
        // Keep only buildings whose centroid is in this tile (neighbours bake their own).
        result.RemoveAll(b => TileId.FromDegrees(CityTiles.Level, b.CentroidLat, b.CentroidLon) != id);
        return result;
    }

    private static double Unit(ulong x) => (x & 0xFFFF) / 65536.0;

    /// <summary>A synthetic low-rise house on a lot (storey and roof mix of Brazilian low-rise residential areas).</summary>
    private static BakedBuilding House(PlanPoint[] box, PlanPoint centre, double lat0, double lon0, ulong seed, bool counterClockwise)
    {
        double u = Unit(seed >> 48);
        int levels = u < 0.45 ? 1 : u < 0.85 ? 2 : u < 0.97 ? 3 : 4;
        double r = Unit(CityBaker.Hash(seed));
        var roof = r < 0.5 ? RoofShape.Flat : r < 0.8 ? RoofShape.Hipped : RoofShape.Gabled;
        double frontage = PlanPoint.Distance(box[0], box[1]), depth = PlanPoint.Distance(box[1], box[2]);
        var metrics = new FootprintMetrics(frontage * depth, Math.Min(frontage, depth), Math.Max(frontage, depth));
        double roofHeight = BuildingHeights.DefaultRoofHeight(roof, metrics);
        double height = levels * BuildingHeights.StoreyHeight(BuildingClass.Generic) + (roof == RoofShape.Flat ? BuildingHeights.Parapet : roofHeight);
        var ring = (counterClockwise ? box : box.Reverse()).Select(p => FootprintGeometry.ToGeodetic(p, lat0, lon0)).ToList();
        ring.Add(ring[0]);
        var (lat, lon) = FootprintGeometry.ToGeodetic(centre, lat0, lon0);
        return new BakedBuilding
        {
            Record = new CityBuilding
            {
                OsmId = 0, Height = (float)height, RoofHeight = (float)roofHeight, Levels = (byte)levels, Class = BuildingClass.Generic, Roof = roof,
                Material = CityBaker.MaterialOf(BuildingClass.Generic, height, seed), Flags = BuildingTraits.Synthetic | BuildingTraits.Estimated,
            },
            Rings = [[.. ring]], CentroidLat = lat, CentroidLon = lon,
        };
    }

    /// <summary>Level-11 surface tiles from disk (thread-safe, cached).</summary>
    private sealed class SurfaceSource(string dataDirectory) : ISurfaceClass
    {
        public bool TrySample(double lat, double lon, out bool builtUp, out bool water)
        {
            var tile = Get(lat, lon);
            builtUp = tile is not null && tile.ClassAt(lat, lon) == LandClass.BuiltUp;
            water = tile is not null && tile.WaterDistance(lat, lon) > -0.5;
            return tile is not null;
        }

        private readonly Dictionary<TileId, SurfaceTile?> _tiles = [];

        public SurfaceTile? Get(double lat, double lon)
        {
            for (int level = 11; level >= 10; level--)
            {
                var id = TileId.FromDegrees(level, lat, lon);
                SurfaceTile? tile;
                lock (_tiles)
                {
                    if (!_tiles.TryGetValue(id, out tile))
                    {
                        var path = TerrainLayers.SurfacePath(dataDirectory, id);
                        tile = File.Exists(path) ? SurfaceTileCodec.Decode(File.ReadAllBytes(path)) : null;
                        _tiles[id] = tile;
                    }
                }
                if (tile is not null)
                    return tile;
            }
            return null;
        }
    }
}
