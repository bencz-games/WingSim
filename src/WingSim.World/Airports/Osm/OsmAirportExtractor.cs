using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.World.Airports.Geometry;

namespace WingSim.World.Airports.Osm;

/// <summary>A runway as mapped in OSM: every centre-line point of its ways, its tagged width and surface, displaced-threshold segments.</summary>
/// <param name="Ref">Designation pair ("10L/28R").</param>
/// <param name="Points">Plan points of all centre-line ways with this reference (displaced segments included).</param>
/// <param name="Width">Tagged width, m (NaN when untagged).</param>
/// <param name="Surface">Tagged surface.</param>
/// <param name="DisplacedSegments">Centre-line segments tagged <c>runway=displaced_threshold</c>.</param>
public sealed record OsmRunway(string Ref, PlanPoint[] Points, double Width, PavementMaterial? Surface, PlanPoint[][] DisplacedSegments);

/// <summary>What OSM says about one aerodrome, on its plan.</summary>
public sealed class OsmAirportData
{
    public required AirportFeatures Features { get; init; }
    public required IReadOnlyList<OsmRunway> Runways { get; init; }
}

/// <summary>
/// Turns an Overpass extract into <see cref="AirportFeatures"/> on an aerodrome's plan: taxiway and
/// taxilane centre lines with widths (<c>width=*</c> or the code-letter default), apron polygons
/// (closed ways and multipolygons), holding positions, stands (parking positions and gates, nose-in
/// headings), extruded buildings (heights from <c>height</c>, <c>building:levels</c>, or per-kind defaults),
/// jet bridges and the aerodrome boundary; plus the OSM runway centre lines used to refine OurAirports'
/// runway ends.
/// </summary>
public static class OsmAirportExtractor
{
    /// <summary>Default storey height for <c>building:levels</c>, m.</summary>
    public const double LevelHeight = 3.2;

    /// <param name="osm">The extract.</param>
    /// <param name="frame">The aerodrome's plan frame.</param>
    /// <param name="taxiwayWidth">Width of untagged taxiways (code letter default), m.</param>
    /// <param name="buildingRadius">Buildings farther than this from the plan origin are dropped, m.</param>
    /// <param name="maxBuildings">At most this many buildings (the nearest).</param>
    public static OsmAirportData Extract(OsmData osm, LocalTangentFrame frame, double taxiwayWidth, double buildingRadius = 6000, int maxBuildings = 25_000)
    {
        var plan = new Dictionary<long, PlanPoint>(osm.NodePositions.Count);
        foreach (var (id, (lat, lon)) in osm.NodePositions)
            plan[id] = PlanPoint.FromGeodetic(frame, GeodeticPosition.FromDegrees(lat, lon, frame.Origin.Height));
        PlanPoint[] Points(long[] nodes)
        {
            var list = new List<PlanPoint>(nodes.Length);
            foreach (long n in nodes)
            {
                if (plan.TryGetValue(n, out var p))
                    list.Add(p);
            }
            return [.. list];
        }
        var ways = osm.WaysById();

        // ---- Runways ----
        var runwayGroups = new Dictionary<string, (List<PlanPoint> Points, double Width, PavementMaterial? Surface, List<PlanPoint[]> Displaced)>();
        foreach (var w in osm.Ways)
        {
            if (w.Tag("aeroway") != "runway" || w.IsClosed || w.Tag("area") == "yes")
                continue;
            var key = NormaliseRef(w.Tag("ref") ?? "");
            var pts = Points(w.Nodes);
            if (pts.Length < 2)
                continue;
            if (!runwayGroups.TryGetValue(key, out var g))
                runwayGroups[key] = g = ([], double.NaN, null, []);
            g.Points.AddRange(pts);
            double width = ParseLength(w.Tag("width"));
            var surface = PavementMaterials.FromOsm(w.Tag("surface"));
            if (w.Tag("runway") == "displaced_threshold")
                g.Displaced.Add(pts);
            runwayGroups[key] = (g.Points, double.IsNaN(g.Width) ? width : g.Width, g.Surface ?? surface, g.Displaced);
        }
        var runways = runwayGroups.Select(kv => new OsmRunway(kv.Key, [.. kv.Value.Points], kv.Value.Width, kv.Value.Surface, [.. kv.Value.Displaced])).ToList();

        // ---- Aprons (closed ways, multipolygons, taxiway areas) ----
        var aprons = new List<ApronArea>();
        foreach (var w in osm.Ways)
        {
            string? a = w.Tag("aeroway");
            bool area = a == "apron" || (a is "taxiway" or "taxilane" && w.Tag("area") == "yes");
            if (!area || !w.IsClosed)
                continue;
            var ring = Polygons.Clean(Points(w.Nodes));
            if (ring.Length >= 3)
                aprons.Add(new ApronArea(ring, [], PavementMaterials.FromOsm(w.Tag("surface")) ?? (a == "apron" ? PavementMaterial.Concrete : PavementMaterial.Asphalt), w.Tag("name") ?? w.Tag("ref") ?? ""));
        }
        foreach (var r in osm.Relations)
        {
            if (r.Tag("aeroway") != "apron")
                continue;
            var (outer, inner) = OsmData.Rings(r, ways);
            var holes = inner.Select(i => Polygons.Clean(Points(i))).Where(h => h.Length >= 3).ToArray();
            foreach (var o in outer)
            {
                var ring = Polygons.Clean(Points(o));
                if (ring.Length < 3)
                    continue;
                var mine = holes.Where(h => Polygons.Contains(ring, h[0])).ToArray();
                aprons.Add(new ApronArea(ring, mine, PavementMaterials.FromOsm(r.Tag("surface")) ?? PavementMaterial.Concrete, r.Tag("name") ?? ""));
            }
        }

        // ---- Taxiways, taxilanes, stand lead-in lines ----
        // Some airports (SBGR) map their stands as taxilanes carrying the stand's reference, with the passenger gate
        // (aeroway=gate) of the same reference at the pier: such a taxilane is the stand's lead-in line.
        var gateRefs = new HashSet<string>(osm.Nodes.Where(n => n.Tags.GetValueOrDefault("aeroway") == "gate")
            .SelectMany(n => (n.Tags.GetValueOrDefault("ref") ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)),
            StringComparer.OrdinalIgnoreCase);
        var taxiways = new List<TaxiwayPath>();
        foreach (var w in osm.Ways)
        {
            string? a = w.Tag("aeroway");
            if (a is not ("taxiway" or "taxilane" or "parking_position") || w.IsClosed && w.Tag("area") == "yes")
                continue;
            var pts = Points(w.Nodes);
            if (pts.Length < 2)
                continue;
            var kind = a switch
            {
                "taxilane" when w.Tag("ref") is { } r && gateRefs.Contains(r) => TaxiwayPathKind.LeadIn,
                "taxilane" => TaxiwayPathKind.Taxilane,
                "parking_position" => TaxiwayPathKind.LeadIn,
                _ => TaxiwayPathKind.Taxiway,
            };
            double width = ParseLength(w.Tag("width"));
            if (double.IsNaN(width) || width < 3 || width > 80)
                width = kind == TaxiwayPathKind.Taxiway ? taxiwayWidth : 1;
            var material = PavementMaterials.FromOsm(w.Tag("surface")) ?? PavementMaterial.Asphalt;
            taxiways.Add(new TaxiwayPath(w.Tag("ref") ?? w.Tag("name") ?? "", pts, width, kind, material)
            {
                NodeIds = w.Nodes.Where(plan.ContainsKey).ToArray(),
            });
        }

        // ---- Buildings (and jet bridges) ----
        var buildings = new List<(double Distance, AirportBuilding Building)>();
        void AddBuilding(PlanPoint[] ring, IReadOnlyDictionary<string, string> tags)
        {
            ring = Polygons.Clean(ring);
            if (ring.Length < 3 || Math.Abs(Polygons.SignedArea(ring)) < 4)
                return;
            var centre = Centroid(ring);
            double dist = centre.Length;
            if (dist > buildingRadius)
                return;
            var kind = BuildingKindOf(tags);
            var (min, height) = Heights(tags, kind, Math.Abs(Polygons.SignedArea(ring)));
            buildings.Add((dist, new AirportBuilding(ring, min, height, kind, tags.GetValueOrDefault("name") ?? "")
            {
                Colour = tags.GetValueOrDefault("roof:colour") ?? tags.GetValueOrDefault("building:colour"),
            }));
        }
        foreach (var w in osm.Ways)
        {
            if (w.Tags.ContainsKey("building") && w.IsClosed)
                AddBuilding(Points(w.Nodes), w.Tags);

        }
        foreach (var r in osm.Relations)
        {
            if (!r.Tags.ContainsKey("building"))
                continue;
            var (outer, _) = OsmData.Rings(r, ways);
            foreach (var o in outer)
                AddBuilding(Points(o), r.Tags);
        }
        var buildingList = buildings.OrderBy(b => b.Distance).Take(maxBuildings).Select(b => b.Building).ToList();

        // ---- Holding positions ----
        var holding = new List<HoldingPoint>();
        foreach (var n in osm.Nodes)
        {
            if (n.Tags.GetValueOrDefault("aeroway") == "holding_position" && plan.TryGetValue(n.Id, out var p))
                holding.Add(new HoldingPoint(p, n.Tags.GetValueOrDefault("holding_position:type") ?? "runway"));
        }
        foreach (var w in osm.Ways)
        {
            if (w.Tag("aeroway") != "holding_position")
                continue;
            var pts = Points(w.Nodes);
            if (pts.Length >= 2)
                holding.Add(new HoldingPoint((pts[0] + pts[^1]) * 0.5, w.Tag("holding_position:type") ?? "runway"));
        }

        // ---- Stands ----
        var lanes = taxiways.Where(t => t.Kind != TaxiwayPathKind.LeadIn).ToList();
        var stands = new List<Stand>();
        foreach (var t in taxiways.Where(t => t.Kind == TaxiwayPathKind.LeadIn))
        {
            // The stop end of a lead-in line is the one away from the taxi lanes.
            double d0 = NearestLane(lanes, t.Points[0]), d1 = NearestLane(lanes, t.Points[^1]);
            var (stop, before) = d1 >= d0 ? (t.Points[^1], t.Points[^2]) : (t.Points[0], t.Points[1]);
            stands.Add(new Stand(t.Name, stop, PlanPoint.Heading(before, stop), StandKind.ParkingPosition));
        }
        var standNodes = osm.Nodes.Where(n => n.Tags.GetValueOrDefault("aeroway") == "parking_position" && plan.ContainsKey(n.Id)).ToList();
        foreach (var n in standNodes)
        {
            var p = plan[n.Id];
            string name = n.Tags.GetValueOrDefault("ref") ?? n.Tags.GetValueOrDefault("name") ?? "";
            stands.Add(new Stand(name, p, NoseInHeading(p, buildingList, lanes), StandKind.ParkingPosition));
        }
        foreach (var n in osm.Nodes.Where(n => n.Tags.GetValueOrDefault("aeroway") == "gate" && plan.ContainsKey(n.Id)))
        {
            string name = n.Tags.GetValueOrDefault("ref") ?? n.Tags.GetValueOrDefault("name") ?? "";
            if (name.Length == 0)
                continue;
            // A gate is the passenger door: the aircraft parks at the nearest parking position.
            var p = plan[n.Id];
            var nearest = stands.Where(s => s.Kind == StandKind.ParkingPosition).OrderBy(s => PlanPoint.Distance(s.Position, p)).FirstOrDefault();
            if (nearest.Ref is not null && PlanPoint.Distance(nearest.Position, p) < 90)
                stands.Add(new Stand(name, nearest.Position, nearest.Heading, StandKind.Gate));
        }

        // ---- Furniture: signs, windsocks, jet bridges, service roads, fences ----
        var signs = new List<OsmSign>();
        var windsocks = new List<PlanPoint>();
        foreach (var n in osm.Nodes)
        {
            if (!plan.TryGetValue(n.Id, out var p))
                continue;
            string? a = n.Tags.GetValueOrDefault("aeroway");
            if (a == "windsock")
                windsocks.Add(p);
            else if (a == "sign" && (n.Tags.GetValueOrDefault("ref") ?? n.Tags.GetValueOrDefault("name")) is { Length: > 0 } text)
            {
                double facing = double.TryParse(n.Tags.GetValueOrDefault("direction"), NumberStyles.Float, CultureInfo.InvariantCulture, out double deg)
                    ? deg * Math.PI / 180 : double.NaN;
                signs.Add(new OsmSign(p, facing, text.Trim()));
            }
        }
        // Apron light masts: lamp posts and masts tagged for lighting, standing on an apron.
        var lightMasts = new List<PlanPoint>();
        foreach (var n in osm.Nodes)
        {
            if (!plan.TryGetValue(n.Id, out var p))
                continue;
            bool lamp = n.Tags.GetValueOrDefault("highway") == "street_lamp"
                        || n.Tags.GetValueOrDefault("man_made") == "mast"
                           && (n.Tags.GetValueOrDefault("tower:type") ?? n.Tags.GetValueOrDefault("mast:type")) == "lighting";
            if (lamp && aprons.Any(a => Polygons.Contains(a.Outer, a.Holes, p)))
                lightMasts.Add(p);
        }
        var jetBridges = new List<PlanPoint[]>();
        var roads = new List<ServiceRoad>();
        var fences = new List<PlanPoint[]>();
        foreach (var w in osm.Ways)
        {
            if (w.Tag("aeroway") == "jet_bridge")
            {
                var pts = Points(w.Nodes);
                if (w.IsClosed && pts.Length >= 4)
                    pts = Centreline(pts);
                if (pts.Length >= 2)
                {
                    // Terminal end first: the end nearer a building.
                    if (NearestBuilding(buildingList, pts[^1]) < NearestBuilding(buildingList, pts[0]))
                        Array.Reverse(pts);
                    jetBridges.Add(pts);
                }
            }
            else if (w.Tag("highway") == "service" && !w.IsClosed)
            {
                var pts = Points(w.Nodes);
                double width = ParseLength(w.Tag("width"));
                if (pts.Length >= 2)
                    roads.Add(new ServiceRoad(pts, double.IsNaN(width) ? 6 : Math.Clamp(width, 3, 15)));
            }
            else if (w.Tag("barrier") == "fence")
            {
                var pts = Points(w.Nodes);
                if (pts.Length >= 2)
                    fences.Add(pts);
            }
        }

        // ---- Aerodrome boundary ----
        var boundary = new List<PlanPoint[]>();
        foreach (var w in osm.Ways)
        {
            if (w.Tag("aeroway") == "aerodrome" && w.IsClosed)
                boundary.Add(Polygons.Clean(Points(w.Nodes)));
        }
        foreach (var r in osm.Relations)
        {
            if (r.Tag("aeroway") != "aerodrome")
                continue;
            foreach (var o in OsmData.Rings(r, ways).Outer)
                boundary.Add(Polygons.Clean(Points(o)));
        }

        return new OsmAirportData
        {
            Runways = runways,
            Features = new AirportFeatures
            {
                Taxiways = taxiways,
                Aprons = aprons,
                Stands = stands,
                HoldingPoints = holding,
                Buildings = buildingList,
                Boundary = boundary.Where(b => b.Length >= 3).ToList(),
                Signs = signs,
                Windsocks = windsocks,
                JetBridges = jetBridges,
                ServiceRoads = roads,
                Fences = fences,
                LightMasts = lightMasts,
            },
        };
    }

    /// <summary>Distance from a point to the nearest building footprint edge, m (∞ without buildings).</summary>
    private static double NearestBuilding(IReadOnlyList<AirportBuilding> buildings, PlanPoint p)
    {
        double best = double.PositiveInfinity;
        foreach (var b in buildings)
        {
            if (b.Kind == BuildingKind.JetBridge || b.Footprint.Length < 3)
                continue;
            best = Math.Min(best, Polygons.Contains(b.Footprint, p) ? 0 : Polygons.DistanceToEdges(b.Footprint, p));
        }
        return best;
    }

    /// <summary>Centre line of a jet bridge mapped as an outline: the line through the midpoints of its two short ends.</summary>
    private static PlanPoint[] Centreline(PlanPoint[] ring)
    {
        var r = ring[0] == ring[^1] ? ring[..^1] : ring;
        if (r.Length < 4)
            return [];
        // The two shortest edges are the ends.
        var edges = Enumerable.Range(0, r.Length).Select(i => (i, len: PlanPoint.Distance(r[i], r[(i + 1) % r.Length]))).OrderBy(e => e.len).Take(2).ToArray();
        PlanPoint Mid(int i) => (r[i] + r[(i + 1) % r.Length]) * 0.5;
        return [Mid(edges[0].i), Mid(edges[1].i)];
    }

    /// <summary>"10l / 28r" → "10L/28R"; single designators sorted so both halves of a pair match.</summary>
    public static string NormaliseRef(string r)
    {
        var parts = r.ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal).Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Database.AirportDatabaseBuilder.NormaliseIdent).ToArray();
        return string.Join('/', parts);
    }

    /// <summary>Length from an OSM value ("23", "23 m", "75'", "75 ft", "23,5"), m; NaN when unparsable.</summary>
    public static double ParseLength(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return double.NaN;
        var s = value.Trim().Replace(',', '.').ToUpperInvariant();
        double factor = 1;
        if (s.EndsWith("FT", StringComparison.Ordinal) || s.EndsWith('\''))
        {
            factor = 0.3048;
            s = s.TrimEnd('F', 'T', '\'', ' ');
        }
        else if (s.EndsWith('M'))
        {
            s = s.TrimEnd('M', ' ');
        }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v * factor : double.NaN;
    }

    public static BuildingKind BuildingKindOf(IReadOnlyDictionary<string, string> tags)
    {
        string b = tags.GetValueOrDefault("building") ?? "";
        string a = tags.GetValueOrDefault("aeroway") ?? "";
        if (a == "jet_bridge") return BuildingKind.JetBridge;
        if (a == "terminal" || b == "terminal" || b == "transportation" && tags.ContainsKey("aeroway")) return BuildingKind.Terminal;
        if (a == "hangar" || b == "hangar") return BuildingKind.Hangar;
        if (a is "control_tower" or "tower" || b is "control_tower" || tags.GetValueOrDefault("man_made") == "tower") return BuildingKind.ControlTower;
        if (b is "roof" or "carport") return BuildingKind.Roof;
        if (b is "parking") return BuildingKind.Parking;
        if (b is "industrial" or "warehouse" or "factory" or "storage_tank" or "service") return BuildingKind.Industrial;
        if (b is "apartments" or "residential" or "house" or "detached" or "semidetached_house" or "terrace" or "dormitory") return BuildingKind.Residential;
        return BuildingKind.Generic;
    }

    /// <summary>Base and top heights above the ground from the tags, else per-kind defaults.</summary>
    public static (double Min, double Height) Heights(IReadOnlyDictionary<string, string> tags, BuildingKind kind, double area)
    {
        double height = ParseLength(tags.GetValueOrDefault("height"));
        double min = ParseLength(tags.GetValueOrDefault("min_height"));
        double levels = ParseLength(tags.GetValueOrDefault("building:levels"));
        double minLevel = ParseLength(tags.GetValueOrDefault("building:min_level"));
        if (double.IsNaN(height) && !double.IsNaN(levels))
            height = levels * (kind == BuildingKind.Terminal ? 5.0 : LevelHeight) + (kind == BuildingKind.Residential ? 1.5 : 0);
        if (double.IsNaN(min) && !double.IsNaN(minLevel))
            min = minLevel * LevelHeight;
        if (double.IsNaN(height))
        {
            height = kind switch
            {
                BuildingKind.Terminal => 18,
                BuildingKind.Hangar => area > 5000 ? 24 : 14,
                BuildingKind.ControlTower => area < 400 ? 40 : 15,
                BuildingKind.Industrial => 10,
                BuildingKind.Residential => area > 400 ? 15 : 6,
                BuildingKind.Parking => 12,
                BuildingKind.Roof => 5,
                BuildingKind.JetBridge => 5.5,
                _ => area > 2000 ? 12 : 7,
            };
        }
        if (double.IsNaN(min))
            min = kind switch
            {
                BuildingKind.Roof => Math.Max(0, height - 0.6),
                BuildingKind.JetBridge => 3.0,
                _ => 0,
            };
        return (Math.Clamp(min, 0, Math.Max(0, height - 0.3)), Math.Clamp(height, 1, 600));
    }

    private static PlanPoint Centroid(PlanPoint[] ring)
    {
        double e = 0, n = 0;
        foreach (var p in ring)
        {
            e += p.East;
            n += p.North;
        }
        return new PlanPoint(e / ring.Length, n / ring.Length);
    }

    private static double NearestLane(List<TaxiwayPath> lanes, PlanPoint p)
    {
        double best = double.MaxValue;
        foreach (var l in lanes)
            best = Math.Min(best, Polygons.DistanceToEdges(l.Points, p, closed: false));
        return best;
    }

    /// <summary>Nose-in heading of a stand node: towards the nearest building within 120 m, else away from the nearest taxi lane.</summary>
    private static double NoseInHeading(PlanPoint p, List<AirportBuilding> buildings, List<TaxiwayPath> lanes)
    {
        double best = 120;
        PlanPoint? target = null;
        foreach (var b in buildings)
        {
            if (b.Kind is BuildingKind.JetBridge or BuildingKind.Roof)
                continue;
            var ring = b.Footprint;
            if (PlanPoint.Distance(ring[0], p) > 1500)
                continue;
            for (int i = 0; i < ring.Length; i++)
            {
                var a = ring[i];
                var c = ring[(i + 1) % ring.Length];
                var ab = c - a;
                double len2 = PlanPoint.Dot(ab, ab);
                double h = len2 > 0 ? Math.Clamp(PlanPoint.Dot(p - a, ab) / len2, 0, 1) : 0;
                var q = a + ab * h;
                double d = PlanPoint.Distance(p, q);
                if (d < best)
                {
                    best = d;
                    target = q;
                }
            }
        }
        if (target is { } t)
            return PlanPoint.Heading(p, t);
        double laneBest = 200;
        PlanPoint? from = null;
        foreach (var l in lanes)
        {
            var (q, _) = PavementGeometry.ClosestOnPolyline(l.Points, p);
            double d = PlanPoint.Distance(p, q);
            if (d < laneBest && d > 1)
            {
                laneBest = d;
                from = q;
            }
        }
        return from is { } f ? PlanPoint.Heading(f, p) : 0;
    }
}
