using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;
using WingSim.World.City.Osm;
using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>Counters of a bake (reported by worldgen and the docs).</summary>
public sealed class CityBakeReport
{
    public int Buildings { get; set; }
    public int Parts { get; set; }
    public int OutlinesReplacedByParts { get; set; }
    public int HeightTagged { get; set; }
    public int LevelsTagged { get; set; }
    public int Estimated { get; set; }
    public int Landmarks { get; set; }
    public int Bridges { get; set; }
    public int Synthetic { get; set; }
    public int Dropped { get; set; }

    /// <summary>Buildings whose <c>height</c> or <c>building:levels</c> tag was impossible and was replaced by the next rule.</summary>
    public int ImplausibleTags { get; set; }

    /// <summary>OSM buildings dropped because they touch an aerodrome (the airport renders its own).</summary>
    public int InsideAerodromes { get; set; }
    public int Tiles { get; set; }
}

/// <summary>A building ready for a tile: rings in degrees plus the resolved record.</summary>
public sealed class BakedBuilding
{
    public required CityBuilding Record { get; set; }
    public required List<(double Lat, double Lon)[]> Rings { get; init; }
    public double CentroidLat { get; init; }
    public double CentroidLon { get; init; }
}

/// <summary>
/// Turns an OSM extract into city tiles: classification, building parts, height rules with regional statistics
/// (<see cref="BuildingHeights"/>, <see cref="StoreyStatistics"/>), roofs and materials, landmarks from tagged nodes,
/// bridge decks, and the grouping by tile (by footprint centroid).
/// </summary>
public static class CityBaker
{
    /// <summary>Smallest footprint kept, m² (sheds, kiosks smaller than this are noise at flight distances).</summary>
    public const double MinArea = 6;

    public static List<BakedBuilding> Buildings(OsmCityExtract extract, CityBakeReport report, Action<string>? log = null, IReadOnlyList<LandmarkModel>? models = null)
    {
        ArgumentNullException.ThrowIfNull(extract);
        ArgumentNullException.ThrowIfNull(report);
        var constraints = new CityConstraints(extract.Areas, extract.Aeroways, extract.Railways);
        // Local geometry of every feature (about its first point).
        var items = new List<(OsmBuildingFeature F, PlanPoint[] Outer, List<PlanPoint[]> Holes, FootprintMetrics M, double Lat, double Lon)>();
        foreach (var f in extract.Buildings)
        {
            var first = f.Rings[0][0];
            var outer = Polygons.Clean(f.Rings[0].Select(p => FootprintGeometry.ToLocal(p.Lat, p.Lon, first.Lat, first.Lon)).ToList());
            if (outer.Length < 3)
            {
                report.Dropped++;
                continue;
            }
            var holes = f.Rings.Skip(1).Select(r => Polygons.Clean(r.Select(p => FootprintGeometry.ToLocal(p.Lat, p.Lon, first.Lat, first.Lon)).ToList())).Where(h => h.Length >= 3).ToList();
            var m = FootprintGeometry.Metrics(outer, holes);
            if (m.Area < MinArea || m.Area > 2e6)
            {
                report.Dropped++;
                continue;
            }
            var c = FootprintGeometry.Centroid(outer);
            var (lat, lon) = FootprintGeometry.ToGeodetic(c, first.Lat, first.Lon);
            if (constraints.TouchesAerodrome(f.Rings, lat, lon))
            {
                report.InsideAerodromes++;
                continue;
            }
            items.Add((f, outer, holes, m, lat, lon));
        }

        // Building parts replace their outline (Simple 3D Buildings): drop outlines that contain a part's centroid.
        var partGrid = new Dictionary<(int, int), List<int>>();
        static (int, int) Cell(double lat, double lon) => ((int)Math.Floor(lat * 1000), (int)Math.Floor(lon * 1000));
        for (int i = 0; i < items.Count; i++)
        {
            if (!items[i].F.IsPart)
                continue;
            var key = Cell(items[i].Lat, items[i].Lon);
            if (!partGrid.TryGetValue(key, out var list))
                partGrid[key] = list = [];
            list.Add(i);
        }
        var replaced = new bool[items.Count];
        if (partGrid.Count > 0)
        {
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it.F.IsPart)
                    continue;
                var ring = it.F.Rings[0];
                double s = ring.Min(p => p.Lat), n = ring.Max(p => p.Lat), w = ring.Min(p => p.Lon), e = ring.Max(p => p.Lon);
                var (c0, r0) = Cell(s, w);
                var (c1, r1) = Cell(n, e);
                for (int a = c0; a <= c1 && !replaced[i]; a++)
                {
                    for (int b = r0; b <= r1 && !replaced[i]; b++)
                    {
                        if (!partGrid.TryGetValue((a, b), out var parts))
                            continue;
                        foreach (int p in parts)
                        {
                            if (CityExtractor.Contains(ring, (items[p].Lat, items[p].Lon)))
                            {
                                replaced[i] = true;
                                break;
                            }
                        }
                    }
                }
            }
        }

        // Regional statistics from every tagged outline (parts are pieces of buildings, not buildings).
        var stats = new StoreyStatistics();
        for (int i = 0; i < items.Count; i++)
        {
            var (f, _, _, m, lat, lon) = items[i];
            if (f.IsPart)
                continue;
            var cls = BuildingTags.Classify(f.Tags);
            double levels = BuildingTags.ParseLength(f.Tags.GetValueOrDefault("building:levels"));
            if (double.IsNaN(levels))
                levels = BuildingTags.ParseLength(f.Tags.GetValueOrDefault("height")) / BuildingHeights.StoreyHeight(cls);
            if (levels >= 1)
                stats.Add(cls, m.Area, lat, lon, Math.Round(levels));
        }
        stats.Freeze();
        log?.Invoke($"  storey statistics from {stats.Count:N0} tagged buildings");

        var result = new List<BakedBuilding>(items.Count);
        for (int i = 0; i < items.Count; i++)
        {
            if (replaced[i])
            {
                report.OutlinesReplacedByParts++;
                continue;
            }
            var (f, outer, _, m, lat, lon) = items[i];
            ulong seed = Hash((ulong)f.Id);
            var cls = BuildingTags.Classify(f.Tags);
            var roof = RoofOf(f.Tags, cls, outer, m, seed);
            var h = BuildingHeights.Estimate(f.Tags, cls, roof, m, lat, lon, stats, seed);
            var flags = h.Flags | (f.IsPart ? BuildingTraits.Part : 0);
            int wall = 0, roofColour = 0;
            if (BuildingTags.ParseColour(f.Tags.GetValueOrDefault("building:colour")) is { } wc)
            {
                wall = wc;
                flags |= BuildingTraits.WallColourTagged;
            }
            if (BuildingTags.ParseColour(f.Tags.GetValueOrDefault("roof:colour")) is { } rc)
            {
                roofColour = rc;
                flags |= BuildingTraits.RoofColourTagged;
            }
            if (f.Tags.GetValueOrDefault("roof:orientation") == "across")
                flags |= BuildingTraits.RidgeAcross;
            if (f.Tags.ContainsKey("wikidata") || f.Tags.ContainsKey("wikipedia") || h.Height > 100)
                flags |= BuildingTraits.Landmark;
            var material = BuildingTags.ParseMaterial(f.Tags.GetValueOrDefault("building:material")) ?? MaterialOf(cls, h.Height, seed);
            result.Add(new BakedBuilding
            {
                Record = new CityBuilding
                {
                    OsmId = f.Id, Height = h.Height, MinHeight = h.MinHeight, RoofHeight = h.RoofHeight, Levels = (byte)h.Levels,
                    Class = cls, Roof = roof, Material = material, Flags = flags, WallColour = wall, RoofColour = roofColour,
                },
                Rings = f.Rings, CentroidLat = lat, CentroidLon = lon,
            });
            Count(report, flags);
        }

        // Landmark nodes: a model from data/world/landmarks.json, else statues, towers, monuments with a height.
        foreach (var p in extract.Points)
        {
            if (models?.FirstOrDefault(m => m.NodeId == p.Id) is { } model)
            {
                result.AddRange(LandmarkModels.Place(model, p));
                report.Landmarks++;
                log?.Invoke($"  landmark model: {model.Name} (node {p.Id})");
                continue;
            }
            var landmark = Landmark(p);
            if (landmark is null || constraints.InAerodrome(p.Lat, p.Lon))
                continue;
            result.Add(landmark);
            report.Landmarks++;
        }
        return result;
    }

    private static void Count(CityBakeReport report, BuildingTraits flags)
    {
        report.Buildings++;
        if ((flags & BuildingTraits.ImplausibleTag) != 0)
            report.ImplausibleTags++;
        if ((flags & BuildingTraits.Part) != 0)
            report.Parts++;
        if ((flags & BuildingTraits.HeightTagged) != 0)
            report.HeightTagged++;
        else if ((flags & BuildingTraits.LevelsTagged) != 0)
            report.LevelsTagged++;
        else
            report.Estimated++;
    }

    /// <summary>
    /// A thin structure from a tagged node: <c>man_made=statue|tower|mast|chimney|communications_tower|lighthouse|obelisk</c>
    /// or <c>historic=monument</c> with a <c>height</c> of at least 8 m, as a small square prism (side from
    /// <c>diameter</c>/<c>width</c>, else 12 % of the height, 2–12 m). Null for anything else.
    /// </summary>
    public static BakedBuilding? Landmark(OsmPointFeature p)
    {
        ArgumentNullException.ThrowIfNull(p);
        string manMade = p.Tags.GetValueOrDefault("man_made") ?? "";
        string historic = p.Tags.GetValueOrDefault("historic") ?? "";
        if (manMade is not ("statue" or "tower" or "mast" or "chimney" or "communications_tower" or "lighthouse" or "obelisk") && historic != "monument")
            return null;
        double height = BuildingTags.ParseLength(p.Tags.GetValueOrDefault("height"));
        if (!(height >= 8) || height > BuildingHeights.TallestStructure)
            return null;
        double side = BuildingTags.ParseLength(p.Tags.GetValueOrDefault("diameter"));
        if (double.IsNaN(side))
            side = BuildingTags.ParseLength(p.Tags.GetValueOrDefault("width"));
        if (double.IsNaN(side))
            side = Math.Clamp(0.12 * height, 2, 12);
        double h = side / 2;
        var ring = new (double, double)[5];
        PlanPoint[] corners = [new(-h, -h), new(h, -h), new(h, h), new(-h, h), new(-h, -h)];
        for (int k = 0; k < 5; k++)
            ring[k] = FootprintGeometry.ToGeodetic(corners[k], p.Lat, p.Lon);
        var material = manMade is "statue" or "obelisk" || historic == "monument" ? FacadeMaterial.Stone : FacadeMaterial.Concrete;
        return new BakedBuilding
        {
            Record = new CityBuilding
            {
                OsmId = p.Id, Height = (float)height, Levels = 0, Class = BuildingClass.Tower, Roof = RoofShape.Flat, Material = material,
                Flags = BuildingTraits.HeightTagged | BuildingTraits.Landmark,
            },
            Rings = [ring], CentroidLat = p.Lat, CentroidLon = p.Lon,
        };
    }

    /// <summary>
    /// Roof shape: <c>roof:shape</c> when tagged; untagged houses and small low buildings with a nearly rectangular
    /// footprint get the region's usual pitched ceramic roofs (hipped 60 % / gabled 40 % for houses; half of the
    /// small generic buildings keep a flat concrete slab, the Brazilian <i>laje</i>), everything else is flat.
    /// </summary>
    public static RoofShape RoofOf(IReadOnlyDictionary<string, string> tags, BuildingClass cls, PlanPoint[] outer, FootprintMetrics m, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.TryGetValue("roof:shape", out var tagged))
            return BuildingTags.ParseRoofShape(tagged);
        bool levelsLow = !(BuildingTags.ParseLength(tags.GetValueOrDefault("building:levels")) > 3);
        double u = (seed & 0xFFFF) / 65536.0;
        if (!levelsLow || m.Area > 400 || !FootprintGeometry.IsNearlyRectangular(outer))
            return RoofShape.Flat;
        return cls switch
        {
            BuildingClass.House => u < 0.6 ? RoofShape.Hipped : RoofShape.Gabled,
            BuildingClass.Generic when m.Area < 250 => u < 0.5 ? RoofShape.Flat : u < 0.75 ? RoofShape.Hipped : RoofShape.Gabled,
            BuildingClass.Religious => RoofShape.Gabled,
            _ => RoofShape.Flat,
        };
    }

    /// <summary>Facade material when untagged: glass curtain walls on a share of tall commercial towers, metal sheds, else plaster or concrete.</summary>
    public static FacadeMaterial MaterialOf(BuildingClass cls, double height, ulong seed)
    {
        double u = ((seed >> 16) & 0xFFFF) / 65536.0;
        return cls switch
        {
            BuildingClass.Commercial when height > 40 => u < 0.55 ? FacadeMaterial.Glass : FacadeMaterial.Concrete,
            BuildingClass.Commercial => u < 0.15 ? FacadeMaterial.Glass : FacadeMaterial.Plaster,
            BuildingClass.Industrial => u < 0.6 ? FacadeMaterial.Metal : FacadeMaterial.Concrete,
            BuildingClass.Religious => u < 0.5 ? FacadeMaterial.Stone : FacadeMaterial.Plaster,
            BuildingClass.Garage or BuildingClass.Stadium or BuildingClass.Tower => FacadeMaterial.Concrete,
            _ when height > 60 => u < 0.25 ? FacadeMaterial.Glass : FacadeMaterial.Concrete,
            _ => u < 0.8 ? FacadeMaterial.Plaster : u < 0.92 ? FacadeMaterial.Concrete : FacadeMaterial.Brick,
        };
    }

    /// <summary>Bridge decks from roads and railways tagged <c>bridge=*</c> (not "no").</summary>
    public static List<(CityBridge Bridge, (double Lat, double Lon)[] Points)> Bridges(OsmCityExtract extract, CityBakeReport report)
    {
        ArgumentNullException.ThrowIfNull(extract);
        ArgumentNullException.ThrowIfNull(report);
        var list = new List<(CityBridge, (double, double)[])>();
        var lines = extract.Roads.Select(r => (Line: r, Rail: false)).Concat(extract.Railways.Select(r => (Line: r, Rail: true)))
            .Where(x => x.Line.Points.Length >= 2 && x.Line.Tags.GetValueOrDefault("bridge") is not (null or "no")).ToList();
        // End points shared by two bridge ways (a long bridge is split into many ways): no ramp down there.
        var ends = new Dictionary<(int, int), int>();
        static (int, int) Key((double Lat, double Lon) p) => (CityTileCodec.ToFixed(p.Lat), CityTileCodec.ToFixed(p.Lon));
        foreach (var (line, _) in lines)
        {
            foreach (var p in (ReadOnlySpan<(double, double)>)[line.Points[0], line.Points[^1]])
                ends[Key(p)] = ends.GetValueOrDefault(Key(p)) + 1;
        }
        foreach (var (line, rail) in lines)
        {
            double layer = BuildingTags.ParseLength(line.Tags.GetValueOrDefault("layer"));
            string highway = line.Tags.GetValueOrDefault("highway") ?? "";
            double width = BuildingTags.ParseLength(line.Tags.GetValueOrDefault("width"));
            if (double.IsNaN(width))
            {
                double lanes = BuildingTags.ParseLength(line.Tags.GetValueOrDefault("lanes"));
                width = rail ? 5 : !double.IsNaN(lanes) && lanes > 0 ? lanes * 3.5 + 1.5 : DefaultRoadWidth(highway);
            }
            var kind = rail ? BridgeKind.Rail : highway is "pedestrian" or "footway" or "cycleway" or "path" ? BridgeKind.Path : BridgeKind.Road;
            byte continues = (byte)((ends[Key(line.Points[0])] > 1 ? 1 : 0) | (ends[Key(line.Points[^1])] > 1 ? 2 : 0));
            list.Add((new CityBridge
            {
                OsmId = line.Id, Width = (float)Math.Clamp(width, 2, 60), Layer = (sbyte)(double.IsNaN(layer) ? 1 : Math.Clamp(layer, -5, 5)), Kind = kind, Continues = continues,
            }, line.Points));
            report.Bridges++;
        }
        return list;
    }

    /// <summary>Paved width of a road class when untagged, m (one carriageway).</summary>
    public static double DefaultRoadWidth(string highway) => highway switch
    {
        "motorway" or "trunk" => 11,
        "primary" => 10,
        "secondary" => 8,
        "tertiary" => 7,
        "motorway_link" or "trunk_link" or "primary_link" or "secondary_link" or "tertiary_link" => 6,
        "residential" or "unclassified" or "living_street" or "road" or "busway" => 6,
        "service" => 4,
        _ => 3,
    };

    /// <summary>Groups buildings and bridges into city tiles (centroid / midpoint) inside the region.</summary>
    public static Dictionary<TileId, CityTile> Tiles(IEnumerable<BakedBuilding> buildings, IEnumerable<(CityBridge Bridge, (double Lat, double Lon)[] Points)> bridges,
        double south, double west, double north, double east)
    {
        var byTile = new Dictionary<TileId, (List<BakedBuilding> B, List<(CityBridge, (double, double)[])> R)>();
        (List<BakedBuilding>, List<(CityBridge, (double, double)[])>) Get(TileId id)
        {
            if (!byTile.TryGetValue(id, out var v))
                byTile[id] = v = ([], []);
            return v;
        }
        static bool Inside(double lat, double lon, double s, double w, double n, double e) => lat >= s && lat < n && lon >= w && lon < e;
        foreach (var b in buildings)
        {
            if (Inside(b.CentroidLat, b.CentroidLon, south, west, north, east))
                Get(TileId.FromDegrees(CityTiles.Level, b.CentroidLat, b.CentroidLon)).Item1.Add(b);
        }
        foreach (var (bridge, points) in bridges)
        {
            var mid = points[points.Length / 2];
            if (Inside(mid.Lat, mid.Lon, south, west, north, east))
                Get(TileId.FromDegrees(CityTiles.Level, mid.Lat, mid.Lon)).Item2.Add((bridge, points));
        }
        var tiles = new Dictionary<TileId, CityTile>();
        foreach (var (id, (bs, rs)) in byTile)
            tiles[id] = Build(id, bs, rs);
        return tiles;
    }

    /// <summary>Assembles one tile's arrays.</summary>
    public static CityTile Build(TileId id, IReadOnlyList<BakedBuilding> buildings, IReadOnlyList<(CityBridge Bridge, (double Lat, double Lon)[] Points)> bridges)
    {
        ArgumentNullException.ThrowIfNull(buildings);
        ArgumentNullException.ThrowIfNull(bridges);
        var records = new CityBuilding[buildings.Count];
        var ringStarts = new List<int> { 0 };
        var lats = new List<double>();
        var lons = new List<double>();
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            var r = b.Record;
            r.FirstRing = ringStarts.Count - 1;
            r.RingCount = b.Rings.Count;
            foreach (var ring in b.Rings)
            {
                // Rings are stored open (OSM repeats the first node at the end).
                int count = ring.Length > 1 && ring[0] == ring[^1] ? ring.Length - 1 : ring.Length;
                for (int k = 0; k < count; k++)
                {
                    lats.Add(ring[k].Lat);
                    lons.Add(ring[k].Lon);
                }
                ringStarts.Add(lats.Count);
            }
            records[i] = r;
        }
        var bridgeRecords = new CityBridge[bridges.Count];
        for (int i = 0; i < bridges.Count; i++)
        {
            var (br, pts) = bridges[i];
            br.FirstPoint = lats.Count;
            br.PointCount = pts.Length;
            foreach (var p in pts)
            {
                lats.Add(p.Lat);
                lons.Add(p.Lon);
            }
            bridgeRecords[i] = br;
        }
        return new CityTile(id, records, [.. ringStarts], [.. lats], [.. lons], bridgeRecords);
    }

    /// <summary>SplitMix64 finaliser: a well-mixed deterministic seed from an id.</summary>
    public static ulong Hash(ulong x)
    {
        x += 0x9E3779B97F4A7C15;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EB;
        return x ^ (x >> 31);
    }
}
