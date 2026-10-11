using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics.Models;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>Material classes of extruded buildings (one draw per class and airport).</summary>
public enum BuildingMaterial
{
    /// <summary>Terminal: glass and light panels, faint interior light at night.</summary>
    Terminal,
    /// <summary>Hangar: corrugated metal, light grey.</summary>
    Hangar,
    /// <summary>Control tower, parking structures, concrete.</summary>
    Concrete,
    /// <summary>Houses and apartment blocks: plaster and tiles.</summary>
    Residential,
    /// <summary>Warehouses, sheds, other buildings.</summary>
    Industrial,
    /// <summary>Jet bridges: painted metal.</summary>
    JetBridge,
}

/// <summary>
/// Extrudes OSM building footprints into prisms (walls with outward normals, a flat roof triangulated with
/// its holes' outer ring), on the airport's plan axes: the base sits on the flattened terrain at the
/// footprint's centroid, bent with the Earth's curvature like the pavement. Triangles are counter-clockwise
/// seen from outside (the Flat technique of Model.fx shades both faces, flipping the normal behind).
/// </summary>
public static class BuildingMesh
{
    /// <summary>Floodlight masts as extrusions: a 0.8 m galvanised pole and a 2.6 m lamp-ring head at the top.</summary>
    private static IEnumerable<AirportBuilding> MastGeometry(ApronFloodlighting floodlighting)
    {
        foreach (var m in floodlighting.Masts)
        {
            yield return new AirportBuilding(Square(m.Position, 0.4), 0, m.Height, BuildingKind.Mast, "");
            yield return new AirportBuilding(Square(m.Position, 1.3), m.Height - 0.6, m.Height + 0.4, BuildingKind.Mast, "");
        }

        static PlanPoint[] Square(PlanPoint c, double h) =>
            [new(c.East - h, c.North - h), new(c.East + h, c.North - h), new(c.East + h, c.North + h), new(c.East - h, c.North + h)];
    }

    public static List<(BuildingMaterial Material, VertexPositionNormalPacked[] Vertices, int[] Indices)> Build(LoadedAirport airport)
    {
        var layout = airport.Layout;
        var groups = new Dictionary<BuildingMaterial, (List<VertexPositionNormalPacked> V, List<int> I)>();
        foreach (var b in layout.Features.Buildings.Concat(MastGeometry(layout.Floodlighting)))
        {
            var material = MaterialOf(b.Kind);
            if (!groups.TryGetValue(material, out var g))
                groups[material] = g = ([], []);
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
            double baseY = ground - layout.Curvature.Drop(centroid.East, centroid.North);
            float y0 = (float)(baseY + b.MinHeight - (b.MinHeight <= 0 ? 0.5 : 0)); // sink a little into sloping ground
            float y1 = (float)(baseY + b.Height);
            Extrude(g.V, g.I, ring, y0, y1, b.MinHeight > 0);
        }
        return groups.Select(kv => (kv.Key, kv.Value.V.ToArray(), kv.Value.I.ToArray())).ToList();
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

    private static void Extrude(List<VertexPositionNormalPacked> v, List<int> idx, PlanPoint[] ring, float y0, float y1, bool floor)
    {
        // Walls: one quad per edge with its own outward normal (flat shading). Render axes: x east, z south.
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
            int s = v.Count;
            v.Add(new VertexPositionNormalPacked(new Vector3((float)a.East, y0, (float)-a.North), n));
            v.Add(new VertexPositionNormalPacked(new Vector3((float)b.East, y0, (float)-b.North), n));
            v.Add(new VertexPositionNormalPacked(new Vector3((float)b.East, y1, (float)-b.North), n));
            v.Add(new VertexPositionNormalPacked(new Vector3((float)a.East, y1, (float)-a.North), n));
            idx.AddRange([s, s + 1, s + 2, s, s + 2, s + 3]);
        }
        // Roof (and floor of raised parts: jet bridges, canopies).
        var (pv, tri) = Polygons.Triangulate(ring);
        if (tri.Length == 0)
            return;
        int r = v.Count;
        foreach (var p in pv)
            v.Add(new VertexPositionNormalPacked(new Vector3((float)p.East, y1, (float)-p.North), Vector3.UnitY));
        for (int i = 0; i < tri.Length; i += 3)
            idx.AddRange([r + tri[i], r + tri[i + 1], r + tri[i + 2]]);
        if (!floor)
            return;
        int f = v.Count;
        foreach (var p in pv)
            v.Add(new VertexPositionNormalPacked(new Vector3((float)p.East, y0, (float)-p.North), -Vector3.UnitY));
        for (int i = 0; i < tri.Length; i += 3)
            idx.AddRange([f + tri[i], f + tri[i + 2], f + tri[i + 1]]);
    }
}
