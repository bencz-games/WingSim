using System.Globalization;
using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics.Models;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>Materials of extruded buildings (one draw per material and airport): facade classes and roof colours.</summary>
public enum BuildingMaterial
{
    /// <summary>Terminal facade: storey-high glass bands between light spandrel panels, lit interiors at night.</summary>
    Terminal,
    /// <summary>Hangar: corrugated metal cladding, light grey.</summary>
    Hangar,
    /// <summary>Control tower, parking structures: concrete panels.</summary>
    Concrete,
    /// <summary>Houses and apartment blocks: plaster with windows.</summary>
    Residential,
    /// <summary>Warehouses, sheds, other buildings: metal-sheet panels with a band of high windows.</summary>
    Industrial,
    /// <summary>Jet bridges and floodlight masts: painted or galvanised metal.</summary>
    JetBridge,

    /// <summary>Flat roofs: light grey membrane or gravel.</summary>
    RoofLight,
    /// <summary>Dark roofs: bitumen, dark sheet.</summary>
    RoofDark,
    /// <summary>White (reflective) membrane, typical of large terminals.</summary>
    RoofWhite,
    /// <summary>Ceramic tiles.</summary>
    RoofTerracotta,
    /// <summary>Green-painted sheet or green roof.</summary>
    RoofGreen,
    /// <summary>Blue-painted sheet.</summary>
    RoofBlue,
    /// <summary>Bare or light-painted metal sheet (hangars, warehouses).</summary>
    RoofMetal,
}

/// <summary>
/// Extrudes OSM building footprints into prisms (walls with outward normals, a flat roof triangulated with
/// its holes' outer ring), on the airport's plan axes: the base sits on the flattened terrain at the
/// footprint's centroid, bent with the Earth's curvature like the pavement. Triangles are counter-clockwise
/// seen from outside. Walls carry facade coordinates in metres (u along the perimeter, v = −height above the
/// ground) and a tangent frame, so the class textures (<see cref="BuildingMaterials"/>) wrap round the corners
/// with their storeys level; roofs take the OSM <c>roof:colour</c> (nearest of the roof palette) or the
/// class's usual roof.
/// </summary>
public static class BuildingMesh
{
    /// <summary>
    /// Floodlight masts as extrusions: a 0.8 m galvanised pole, a service platform at the top and the ring of
    /// rectangular projectors (0.6 m wide, 0.55 m tall) on it, facing outwards where their lights are.
    /// </summary>
    private static IEnumerable<AirportBuilding> MastGeometry(ApronFloodlighting floodlighting)
    {
        foreach (var m in floodlighting.Masts)
        {
            yield return new AirportBuilding(Square(m.Position, 0.4), 0, m.Height, BuildingKind.Mast, "");
            yield return new AirportBuilding(Square(m.Position, 1.0), m.Height - 0.45, m.Height - 0.3, BuildingKind.Mast, "");
            for (int k = 0; k < ApronFloodlighting.ProjectorsPerMast; k++)
            {
                double azimuth = 2 * Math.PI * (k + 0.5) / ApronFloodlighting.ProjectorsPerMast;
                var radial = PlanPoint.FromHeading(azimuth);
                var across = PlanPoint.RightOf(azimuth);
                var c = m.Position + radial * (ApronFloodlighting.HeadRadius - 0.12);
                PlanPoint[] box = [c - across * 0.3 - radial * 0.12, c + across * 0.3 - radial * 0.12, c + across * 0.3 + radial * 0.12, c - across * 0.3 + radial * 0.12];
                yield return new AirportBuilding(box, m.Height - 0.3, m.Height + 0.25, BuildingKind.Mast, "");
            }
        }

        static PlanPoint[] Square(PlanPoint c, double h) =>
            [new(c.East - h, c.North - h), new(c.East + h, c.North - h), new(c.East + h, c.North + h), new(c.East - h, c.North + h)];
    }

    public static List<(BuildingMaterial Material, VertexModel[] Vertices, int[] Indices)> Build(LoadedAirport airport)
    {
        ArgumentNullException.ThrowIfNull(airport);
        var layout = airport.Layout;
        var groups = new Dictionary<BuildingMaterial, (List<VertexModel> V, List<int> I)>();
        (List<VertexModel> V, List<int> I) Group(BuildingMaterial m)
        {
            if (!groups.TryGetValue(m, out var g))
                groups[m] = g = ([], []);
            return g;
        }
        foreach (var b in layout.Features.Buildings.Concat(MastGeometry(layout.Floodlighting)))
        {
            var ring = b.Footprint;
            if (ring.Length < 3)
                continue;
            if (Polygons.SignedArea(ring) < 0)
                ring = [.. ring.Reverse()];
            double ce = 0, cn = 0;
            foreach (var p in ring)
            {
                ce += p.East;
                cn += p.North;
            }
            var centroid = new PlanPoint(ce / ring.Length, cn / ring.Length);
            double field = layout.FieldElevation;
            double ground = airport.TryFlatten(centroid, field, out double h) ? h - field : 0;
            float baseY = (float)(ground - layout.Curvature.Drop(centroid.East, centroid.North));
            float y0 = (float)(baseY + b.MinHeight - (b.MinHeight <= 0 ? 0.5 : 0)); // sink a little into sloping ground
            float y1 = (float)(baseY + b.Height);
            var wall = MaterialOf(b.Kind);
            var roof = wall == BuildingMaterial.JetBridge ? wall : RoofOf(b);
            var w = Group(wall);
            Walls(w.V, w.I, ring, y0, y1, baseY);
            var r = Group(roof);
            Roof(r.V, r.I, ring, y0, y1, b.MinHeight > 0);
        }
        return groups.Where(kv => kv.Value.I.Count > 0).Select(kv => (kv.Key, kv.Value.V.ToArray(), kv.Value.I.ToArray())).ToList();
    }

    public static BuildingMaterial MaterialOf(BuildingKind kind) => kind switch
    {
        BuildingKind.Terminal => BuildingMaterial.Terminal,
        BuildingKind.Hangar => BuildingMaterial.Hangar,
        BuildingKind.ControlTower or BuildingKind.Parking => BuildingMaterial.Concrete,
        BuildingKind.Residential => BuildingMaterial.Residential,
        BuildingKind.JetBridge or BuildingKind.Mast => BuildingMaterial.JetBridge,
        _ => BuildingMaterial.Industrial,
    };

    /// <summary>Roof material: the tagged colour's nearest palette entry, else the class's usual roof.</summary>
    public static BuildingMaterial RoofOf(AirportBuilding building)
    {
        ArgumentNullException.ThrowIfNull(building);
        if (building.Colour is { } tag && ParseColour(tag) is { } rgb)
        {
            var best = BuildingMaterial.RoofLight;
            double bestD = double.MaxValue;
            foreach (var (m, c) in RoofPalette)
            {
                double d = (c.X - rgb.X) * (c.X - rgb.X) + (c.Y - rgb.Y) * (c.Y - rgb.Y) + (c.Z - rgb.Z) * (c.Z - rgb.Z);
                if (d < bestD)
                {
                    bestD = d;
                    best = m;
                }
            }
            return best;
        }
        return building.Kind switch
        {
            BuildingKind.Terminal => BuildingMaterial.RoofWhite,
            BuildingKind.Hangar or BuildingKind.Industrial => BuildingMaterial.RoofMetal,
            BuildingKind.Residential => BuildingMaterial.RoofTerracotta,
            BuildingKind.ControlTower or BuildingKind.Parking => BuildingMaterial.RoofDark,
            _ => BuildingMaterial.RoofLight,
        };
    }

    /// <summary>sRGB (0–1) of the roof palette entries, for matching tagged colours.</summary>
    private static readonly (BuildingMaterial, Vector3)[] RoofPalette =
    [
        (BuildingMaterial.RoofLight, new Vector3(0.62f, 0.62f, 0.60f)),
        (BuildingMaterial.RoofDark, new Vector3(0.22f, 0.22f, 0.23f)),
        (BuildingMaterial.RoofWhite, new Vector3(0.92f, 0.92f, 0.90f)),
        (BuildingMaterial.RoofTerracotta, new Vector3(0.70f, 0.35f, 0.22f)),
        (BuildingMaterial.RoofGreen, new Vector3(0.30f, 0.45f, 0.30f)),
        (BuildingMaterial.RoofBlue, new Vector3(0.25f, 0.35f, 0.55f)),
        (BuildingMaterial.RoofMetal, new Vector3(0.72f, 0.74f, 0.76f)),
    ];

    /// <summary>OSM colour value: <c>#rgb</c>, <c>#rrggbb</c> or a common CSS name, as sRGB 0–1; null when unknown.</summary>
    public static Vector3? ParseColour(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var v = value.Trim().ToUpperInvariant();
        if (v.StartsWith('#'))
        {
            var hex = v[1..];
            if (hex.Length == 3)
                hex = string.Concat(hex.Select(c => new string(c, 2)));
            if (hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                return new Vector3(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
            return null;
        }
        return v switch
        {
            "WHITE" => new Vector3(0.95f, 0.95f, 0.95f),
            "SILVER" or "LIGHTGREY" or "LIGHTGRAY" => new Vector3(0.75f, 0.75f, 0.75f),
            "GREY" or "GRAY" => new Vector3(0.5f, 0.5f, 0.5f),
            "DARKGREY" or "DARKGRAY" or "BLACK" or "ANTHRACITE" => new Vector3(0.2f, 0.2f, 0.2f),
            "RED" or "DARKRED" or "MAROON" or "BROWN" or "ORANGE" => new Vector3(0.65f, 0.3f, 0.2f),
            "GREEN" or "DARKGREEN" or "OLIVE" => new Vector3(0.3f, 0.45f, 0.3f),
            "BLUE" or "NAVY" or "TEAL" => new Vector3(0.25f, 0.35f, 0.55f),
            "BEIGE" or "TAN" or "YELLOW" => new Vector3(0.8f, 0.75f, 0.6f),
            _ => null,
        };
    }

    private static void Walls(List<VertexModel> v, List<int> idx, PlanPoint[] ring, float y0, float y1, float ground)
    {
        // One quad per edge with its own outward normal (flat shading). Render axes: x east, z south. u runs
        // along the perimeter in metres, v = −(height above the ground), so storeys line up all round.
        double u = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % ring.Length];
            var d = b - a;
            double len = d.Length;
            if (len < 1e-3)
                continue;
            // Counter-clockwise ring (seen from above): the outward normal is to the right of the edge.
            var n = new Vector3((float)(d.North / len), 0, (float)(d.East / len));
            var t = new Vector3((float)(d.East / len), 0, (float)(-d.North / len));
            // Bitangent (cross(n, t) · w) along increasing texture v, i.e. downwards.
            float sign = Vector3.Dot(Vector3.Cross(n, t), -Vector3.UnitY) >= 0 ? 1 : -1;
            var tangent = new Vector4(t, sign);
            float u0 = (float)u, u1 = (float)(u + len);
            float v0 = ground - y0, v1 = ground - y1;
            int s = v.Count;
            v.Add(new VertexModel(new Vector3((float)a.East, y0, (float)-a.North), n, tangent, new Vector2(u0, v0), Vector2.Zero));
            v.Add(new VertexModel(new Vector3((float)b.East, y0, (float)-b.North), n, tangent, new Vector2(u1, v0), Vector2.Zero));
            v.Add(new VertexModel(new Vector3((float)b.East, y1, (float)-b.North), n, tangent, new Vector2(u1, v1), Vector2.Zero));
            v.Add(new VertexModel(new Vector3((float)a.East, y1, (float)-a.North), n, tangent, new Vector2(u0, v1), Vector2.Zero));
            idx.AddRange([s, s + 1, s + 2, s, s + 2, s + 3]);
            u += len;
        }
    }

    private static void Roof(List<VertexModel> v, List<int> idx, PlanPoint[] ring, float y0, float y1, bool floor)
    {
        // Roof (and floor of raised parts: jet bridges, canopies); uv = plan metres.
        var (pv, tri) = Polygons.Triangulate(ring);
        if (tri.Length == 0)
            return;
        var tangent = new Vector4(1, 0, 0, 1);
        int r = v.Count;
        foreach (var p in pv)
            v.Add(new VertexModel(new Vector3((float)p.East, y1, (float)-p.North), Vector3.UnitY, tangent, new Vector2((float)p.East, (float)-p.North), Vector2.Zero));
        for (int i = 0; i < tri.Length; i += 3)
            idx.AddRange([r + tri[i], r + tri[i + 1], r + tri[i + 2]]);
        if (!floor)
            return;
        int f = v.Count;
        foreach (var p in pv)
            v.Add(new VertexModel(new Vector3((float)p.East, y0, (float)-p.North), -Vector3.UnitY, tangent, new Vector2((float)p.East, (float)-p.North), Vector2.Zero));
        for (int i = 0; i < tri.Length; i += 3)
            idx.AddRange([f + tri[i], f + tri[i + 2], f + tri[i + 1]]);
    }
}
