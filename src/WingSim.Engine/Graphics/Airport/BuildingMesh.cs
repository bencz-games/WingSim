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
    /// <summary>
    /// Flat roofs of every class: gravel, membrane or concrete decks, rough and light grey. Separate from the
    /// walls because a roof is seen edge-on from the ground: with the walls' smoother finishes its Fresnel
    /// reflection of the bright horizon sky drew a 1–2 px white line on top of every building.
    /// </summary>
    Roof,
}

/// <summary>
/// Extrudes OSM building footprints into prisms (walls with outward normals, a flat roof triangulated with
/// its holes' outer ring), on the airport's plan axes: the base sits on the flattened terrain at the
/// footprint's centroid, bent with the Earth's curvature like the pavement. Triangles are counter-clockwise
/// seen from outside (the Flat technique of Model.fx shades both faces, flipping the normal behind).
/// </summary>
public static class BuildingMesh
{
    public static List<(BuildingMaterial Material, VertexPositionNormalPacked[] Vertices, int[] Indices)> Build(LoadedAirport airport)
    {
        var layout = airport.Layout;
        var groups = new Dictionary<BuildingMaterial, (List<VertexPositionNormalPacked> V, List<int> I)>();
        foreach (var b in layout.Features.Buildings)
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
            if (!groups.TryGetValue(BuildingMaterial.Roof, out var roof))
                groups[BuildingMaterial.Roof] = roof = ([], []);
            Extrude(g.V, g.I, roof.V, roof.I, ring, y0, y1, b.MinHeight > 0);
        }
        return groups.Where(kv => kv.Value.I.Count > 0).Select(kv => (kv.Key, kv.Value.V.ToArray(), kv.Value.I.ToArray())).ToList();
    }

    public static BuildingMaterial MaterialOf(BuildingKind kind) => kind switch
    {
        BuildingKind.Terminal => BuildingMaterial.Terminal,
        BuildingKind.Hangar => BuildingMaterial.Hangar,
        BuildingKind.ControlTower or BuildingKind.Parking => BuildingMaterial.Concrete,
        BuildingKind.Residential => BuildingMaterial.Residential,
        BuildingKind.JetBridge => BuildingMaterial.JetBridge,
        _ => BuildingMaterial.Industrial,
    };

    /// <summary>Walls (and the floor of raised parts) into <paramref name="v"/>/<paramref name="idx"/>, the roof into <paramref name="rv"/>/<paramref name="ridx"/>.</summary>
    private static void Extrude(List<VertexPositionNormalPacked> v, List<int> idx, List<VertexPositionNormalPacked> rv, List<int> ridx,
                                PlanPoint[] ring, float y0, float y1, bool floor)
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
        int r = rv.Count;
        foreach (var p in pv)
            rv.Add(new VertexPositionNormalPacked(new Vector3((float)p.East, y1, (float)-p.North), Vector3.UnitY));
        for (int i = 0; i < tri.Length; i += 3)
            ridx.AddRange([r + tri[i], r + tri[i + 1], r + tri[i + 2]]);
        if (!floor)
            return;
        int f = v.Count;
        foreach (var p in pv)
            v.Add(new VertexPositionNormalPacked(new Vector3((float)p.East, y0, (float)-p.North), -Vector3.UnitY));
        for (int i = 0; i < tri.Length; i += 3)
            idx.AddRange([f + tri[i], f + tri[i + 2], f + tri[i + 1]]);
    }
}
