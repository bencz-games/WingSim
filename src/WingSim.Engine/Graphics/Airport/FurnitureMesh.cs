using Microsoft.Xna.Framework;
using WingSim.Engine.Graphics.Models;
using WingSim.World.Airports;

namespace WingSim.Engine.Graphics.Airport;

/// <summary>Materials of the airport furniture (one vertex/index buffer each per airport).</summary>
public enum FurnitureMaterial
{
    /// <summary>Sign faces: the inscription atlas (<see cref="SignAtlas"/>), internally lit at night.</summary>
    SignFace,
    /// <summary>Sign cabinets: dark grey powder-coated aluminium.</summary>
    SignCabinet,
    /// <summary>Galvanised steel: posts, masts, approach light structures, fence rails.</summary>
    Galvanised,
    /// <summary>White-painted antennas (localizer, glide path).</summary>
    WhitePaint,
    /// <summary>Equipment shelters: light glass-fibre panels.</summary>
    Shelter,
    /// <summary>Chain-link fence mesh (alpha-tested, coverage-preserving mips).</summary>
    ChainLink,
    /// <summary>Jet bridge tunnels, rotunda and cab: ribbed light panels with a window band.</summary>
    BridgeBody,
    /// <summary>Jet bridge bogie, tyres and the cab's bellows canopy: dark rubber and paint.</summary>
    BridgeDark,
    /// <summary>The wind cone fabric: five orange and white bands (Annex 14 5.1.1.5).</summary>
    Windsock,
}

/// <summary>How far a part of the furniture is drawn: small items and fine detail go first (a discrete LOD by part).</summary>
public enum FurnitureRange
{
    /// <summary>Sign legs, fence posts: 600 m.</summary>
    SmallDetail,
    /// <summary>Sign faces, fences, windsock masts, approach light structures: 2 km.</summary>
    Small,
    /// <summary>Antenna elements and bracing, jet bridge wheels: 1.5 km.</summary>
    LargeDetail,
    /// <summary>Jet bridges, ILS arrays and masts, shelters: 6 km.</summary>
    Large,
}

/// <summary>A cell's share of a furniture mesh: bounding sphere (plan render axes), draw distance and index range.</summary>
public readonly record struct FurnitureBatch(Vector3 Centre, float Radius, float MaxDistance, int StartIndex, int Triangles);

/// <summary>One airport's furniture meshes per material (batches contiguous in cell order) and the windsock pivots.</summary>
public sealed class FurnitureMeshData
{
    public required LoadedAirport Airport { get; init; }
    public List<(FurnitureMaterial Material, VertexModel[] Vertices, int[] Indices, FurnitureBatch[] Batches)> Meshes { get; } = [];

    /// <summary>Swivel points of the wind cones at the mast tops, plan render axes (east, up, −north), m.</summary>
    public Vector3[] WindsockPivots { get; init; } = [];

    public int Triangles => Meshes.Sum(m => m.Indices.Length / 3);
}

/// <summary>
/// Builds the airport furniture (<see cref="AirportFurniture"/>) as static meshes on the airport's plan axes, merged
/// per material and spatial cell (every sign, post or antenna of a cell is one range of one draw: the cheapest form
/// of instancing for thousands of tiny meshes) with a draw distance per part class (<see cref="FurnitureRange"/>), so
/// the renderer culls by distance and frustum per cell and the fine parts drop out first. Proportions:
/// <list type="bullet">
/// <item>signs (Annex 14 Appendix 4, code 3/4): 0.8 m faces 0.35 m above the ground on frangible legs, 0.4 m
/// inscription cells, a 0.3 m cabinet;</item>
/// <item>windsock masts 6.2 m (the cone, 3.6 m long with a 0.9 m mouth, is drawn per frame by the wind);</item>
/// <item>localizer: 16 log-periodic elements on a beam 1.8 m above the ground across 30 m, with its shelter;
/// glide-path mast: a 15 m triangular lattice with three antennas facing the approach;</item>
/// <item>approach lights: the crossbars and barrettes on poles every ≤ 8 m down to the terrain;</item>
/// <item>fences: 2.4 m chain link on posts every 3 m with a top rail;</item>
/// <item>jet bridges: rotunda (r 2 m) on a column with its floor 4.6 m up, three telescoping tunnels (2.6–2.84 m)
/// sloping to a 3.3 m sill at the cab (3.4 × 3.5 × 3 m, bellows canopy), the drive bogie with two lift columns and
/// a pair of wheels 72 % of the way out.</item>
/// </list>
/// </summary>
public static class FurnitureMesh
{
    public const float SmallCell = 400, LargeCell = 1500;

    public static float MaxDistance(FurnitureRange range) => range switch
    {
        FurnitureRange.SmallDetail => 600,
        FurnitureRange.Small => 2000,
        FurnitureRange.LargeDetail => 1500,
        _ => 6000,
    };

    /// <summary>Wind cone: length, mouth and tail radii, m.</summary>
    public const float WindsockLength = 3.6f, WindsockMouth = 0.45f, WindsockTail = 0.22f, WindsockMast = 6.2f;

    /// <summary>
    /// Builds the furniture of an airport. <paramref name="terrainHeight"/>: natural terrain height (ellipsoidal, m)
    /// at a latitude/longitude in degrees, null where nothing is loaded (the field elevation is used there); items
    /// inside the flattened ring stand on the airport's surface.
    /// </summary>
    public static FurnitureMeshData Build(LoadedAirport airport, Func<double, double, double?>? terrainHeight)
    {
        ArgumentNullException.ThrowIfNull(airport);
        var layout = airport.Layout;
        var furniture = airport.Furniture;
        double field = layout.FieldElevation;
        float Ground(PlanPoint p)
        {
            double natural = field;
            if (terrainHeight is not null)
            {
                var g = layout.PlanToGeodetic(p);
                natural = terrainHeight(g.LatitudeDegrees, g.LongitudeDegrees) ?? field;
            }
            double h = airport.TryFlatten(p, natural, out double flat) ? flat : natural;
            return (float)(h - field - layout.Curvature.Drop(p.East, p.North));
        }

        var b = new Builder();
        Signs(b, furniture, Ground);
        var pivots = new List<Vector3>();
        foreach (var p in furniture.Windsocks)
        {
            float g = Ground(p);
            b.Use(FurnitureMaterial.Galvanised, FurnitureRange.Small, p);
            b.Cylinder(V(p, g - 0.3f), V(p, g + WindsockMast + 0.1f), 0.09f, 0.06f, 8, false, true);
            b.Use(FurnitureMaterial.WhitePaint, FurnitureRange.Small, p);
            b.Box(V(p, g + 0.05f), Vector3.UnitX * 0.4f, Vector3.UnitY * 0.2f, Vector3.UnitZ * 0.4f); // footing
            pivots.Add(V(p, g + WindsockMast));
        }
        Localizers(b, furniture, Ground);
        GlideSlopes(b, furniture, Ground);
        ApproachStructures(b, furniture, layout, Ground);
        Fences(b, furniture, Ground);
        JetBridges(b, furniture, Ground);
        return b.Finish(airport, [.. pivots]);
    }

    /// <summary>Plan point and height → plan render axes (east, up, −north).</summary>
    private static Vector3 V(PlanPoint p, float y) => new((float)p.East, y, (float)-p.North);

    /// <summary>Horizontal plan direction → plan render axes.</summary>
    private static Vector3 D(PlanPoint d) => new((float)d.East, 0, (float)-d.North);

    // ---- Signs -----------------------------------------------------------------------------------------------

    /// <summary>Face bottom above the ground and face height, m.</summary>
    public const float SignBase = 0.35f, SignFaceHeight = (float)SignAtlas.FaceHeight;

    /// <summary>Width of a sign panel, m: its inscription cells and the two half-cell ends.</summary>
    public static double PanelWidth(SignPanel panel) => SignAtlas.CellMetres * (panel?.Text.Length ?? 0) + SignAtlas.CellMetres;

    private static void Signs(Builder b, AirportFurniture furniture, Func<PlanPoint, float> ground)
    {
        foreach (var s in furniture.Signs)
        {
            var n = PlanPoint.FromHeading(s.Facing);          // the face's normal, towards the readers
            var right = PlanPoint.RightOf(s.Facing + Math.PI); // the readers' right
            double width = s.Panels.Sum(PanelWidth);
            float g = ground(s.Position);
            float y0 = g + SignBase, y1 = y0 + SignFaceHeight;
            var start = s.Position - right * (width * 0.5);
            var normal = D(n);
            b.Use(FurnitureMaterial.SignFace, FurnitureRange.Small, s.Position);
            double x = 0;
            foreach (var panel in s.Panels)
            {
                int row = (int)panel.Kind;
                void Cell(double w, Vector4 uv)
                {
                    var p0 = start + right * x;
                    var p1 = start + right * (x + w);
                    b.Quad(V(p0, y0), V(p1, y0), V(p1, y1), V(p0, y1), normal,
                        new Vector2(uv.X, uv.W), new Vector2(uv.Z, uv.W), new Vector2(uv.Z, uv.Y), new Vector2(uv.X, uv.Y));
                    x += w;
                }
                Cell(SignAtlas.CellMetres * 0.5, SignAtlas.Uv(row, SignAtlas.EndLeft, SignAtlas.Half.Left));
                foreach (char c in panel.Text)
                    Cell(SignAtlas.CellMetres, SignAtlas.Uv(row, SignAtlas.CellOf(c), SignAtlas.Half.None));
                Cell(SignAtlas.CellMetres * 0.5, SignAtlas.Uv(row, SignAtlas.EndRight, SignAtlas.Half.Right));
            }

            // The cabinet behind the faces (its front 1 cm behind them, 3 cm of frame round them).
            b.Use(FurnitureMaterial.SignCabinet, FurnitureRange.Small, s.Position);
            var centre = s.Position - n * 0.16;
            b.Box(V(centre, (y0 + y1) * 0.5f), D(right) * (float)(width * 0.5 + 0.03), Vector3.UnitY * (SignFaceHeight * 0.5f + 0.03f), normal * 0.15f);

            // Frangible legs, one per ≤ 1.5 m.
            b.Use(FurnitureMaterial.Galvanised, FurnitureRange.SmallDetail, s.Position);
            int legs = Math.Max(2, (int)Math.Ceiling(width / 1.5) + 1);
            for (int k = 0; k < legs; k++)
            {
                var at = start + right * (width * (k + 0.5) / legs) - n * 0.16;
                float h = (y0 - 0.03f - (g - 0.3f)) * 0.5f;
                b.Box(V(at, g - 0.3f + h), Vector3.UnitX * 0.03f, Vector3.UnitY * h, Vector3.UnitZ * 0.03f);
            }
        }
    }

    // ---- ILS ---------------------------------------------------------------------------------------------------

    private static void Localizers(Builder b, AirportFurniture furniture, Func<PlanPoint, float> ground)
    {
        const int elements = 16;
        const float beam = 1.8f, boom = 2.4f;
        foreach (var l in furniture.Localizers)
        {
            float g = ground(l.Centre);
            var toRunway = PlanPoint.FromHeading(l.Heading + Math.PI);
            var across = PlanPoint.RightOf(l.Heading);
            double half = l.Width * 0.5;
            b.Use(FurnitureMaterial.WhitePaint, FurnitureRange.Large, l.Centre);
            b.Beam(V(l.Centre - across * half, g + beam), V(l.Centre + across * half, g + beam), 0.08f, 0.08f);
            for (int i = 0; i < elements; i++)
            {
                var e = l.Centre + across * (-half + i * l.Width / (elements - 1));
                b.Use(FurnitureMaterial.WhitePaint, FurnitureRange.Large, l.Centre);
                b.Beam(V(e, g + beam), V(e, g + boom), 0.03f, 0.03f);
                b.Beam(V(e - toRunway * 0.3, g + boom), V(e + toRunway * 1.5, g + boom), 0.035f, 0.035f);
                b.Use(FurnitureMaterial.WhitePaint, FurnitureRange.LargeDetail, l.Centre);
                for (int k = 0; k < 4; k++)
                {
                    var at = e + toRunway * (-0.1 + 0.45 * k);
                    double len = 1.5 - 0.3 * k;
                    b.Beam(V(at - across * (len * 0.5), g + boom), V(at + across * (len * 0.5), g + boom), 0.012f, 0.012f);
                }
                if (i % 2 == 0 || i == elements - 1)
                {
                    b.Use(FurnitureMaterial.Galvanised, FurnitureRange.LargeDetail, l.Centre);
                    b.Beam(V(e, g - 0.3f), V(e, g + beam), 0.04f, 0.04f);
                }
            }
            var hut = l.Centre + across * (half + 12) - toRunway * 5;
            Shelter(b, hut, l.Heading, ground(hut), 2.0f, 1.5f);
        }
    }

    private static void GlideSlopes(Builder b, AirportFurniture furniture, Func<PlanPoint, float> ground)
    {
        const float height = 15;
        foreach (var m in furniture.GlideSlopes)
        {
            float g = ground(m.Position);
            var face = PlanPoint.FromHeading(m.Facing);
            var side = PlanPoint.RightOf(m.Facing);
            PlanPoint[] legs = [m.Position + face * 0.35, m.Position - face * 0.2 + side * 0.35, m.Position - face * 0.2 - side * 0.35];
            b.Use(FurnitureMaterial.Galvanised, FurnitureRange.Large, m.Position);
            foreach (var leg in legs)
                b.Beam(V(leg, g - 0.3f), V(leg, g + height), 0.05f, 0.05f);
            b.Use(FurnitureMaterial.Galvanised, FurnitureRange.LargeDetail, m.Position);
            for (float y = 1.5f; y < height; y += 1.5f)
            {
                for (int k = 0; k < 3; k++)
                {
                    var a = legs[k];
                    var c = legs[(k + 1) % 3];
                    b.Beam(V(a, g + y), V(c, g + y), 0.02f, 0.02f);
                    b.Beam(V(a, g + y - 1.5f), V(c, g + y), 0.015f, 0.015f);
                }
            }
            b.Use(FurnitureMaterial.WhitePaint, FurnitureRange.Large, m.Position);
            foreach (float y in (ReadOnlySpan<float>)[4.5f, 9f, 13.5f])
            {
                var at = m.Position + face * 0.75;
                b.Box(V(at, g + y), D(side) * 0.6f, Vector3.UnitY * 0.3f, D(face) * 0.15f);
                b.Beam(V(m.Position + face * 0.35, g + y), V(at, g + y), 0.03f, 0.03f);
            }
            var hut = m.Position + side * 5;
            Shelter(b, hut, m.Facing, ground(hut), 1.5f, 1.2f);
        }
    }

    /// <summary>An equipment shelter: a box 2.6 m tall with a slightly wider roof slab.</summary>
    private static void Shelter(Builder b, PlanPoint at, double heading, float g, float halfLength, float halfWidth)
    {
        var along = D(PlanPoint.FromHeading(heading));
        var across = D(PlanPoint.RightOf(heading));
        b.Use(FurnitureMaterial.Shelter, FurnitureRange.Large, at);
        b.Box(V(at, g + 1.1f), across * halfLength, Vector3.UnitY * 1.4f, along * halfWidth);
        b.Box(V(at, g + 2.55f), across * (halfLength + 0.1f), Vector3.UnitY * 0.08f, along * (halfWidth + 0.1f));
    }

    // ---- Approach light structures -----------------------------------------------------------------------------

    /// <summary>Poles at most this far apart under a crossbar, m.</summary>
    public const double ApproachPoleSpacing = 8;

    private static void ApproachStructures(Builder b, AirportFurniture furniture, AirportLayout layout, Func<PlanPoint, float> ground)
    {
        float Lamp(PlanPoint p, double height) => (float)(layout.HeightOffset(p) - layout.Curvature.Drop(p.East, p.North) + height);
        foreach (var bar in furniture.ApproachBars)
        {
            if (bar.Height < 0.25)
                continue; // inset lamps
            float y = 0.5f * (Lamp(bar.A, bar.Height) + Lamp(bar.B, bar.Height)) - 0.15f;
            double length = PlanPoint.Distance(bar.A, bar.B);
            b.Use(FurnitureMaterial.Galvanised, FurnitureRange.Small, bar.A);
            if (length > 0.5)
                b.Beam(V(bar.A, y), V(bar.B, y), 0.05f, 0.06f);
            int poles = Math.Max(1, (int)Math.Ceiling(length / ApproachPoleSpacing));
            for (int k = 0; k < poles; k++)
            {
                var at = poles == 1 ? (bar.A + bar.B) * 0.5 : bar.A + (bar.B - bar.A) * ((double)k / (poles - 1));
                float g = ground(at);
                if (y - g > 0.3f)
                    b.Beam(V(at, g - 0.3f), V(at, y + 0.05f), 0.07f, 0.07f);
            }
        }
    }

    // ---- Fences --------------------------------------------------------------------------------------------------

    /// <summary>Fence height and post spacing, m.</summary>
    public const float FenceHeight = 2.4f, FencePostSpacing = 3;

    private static void Fences(Builder b, AirportFurniture furniture, Func<PlanPoint, float> ground)
    {
        foreach (var fence in furniture.Fences)
        {
            if (fence.Length < 2)
                continue;
            var dense = PavementGeometry.Densify(fence, FencePostSpacing);
            var heights = new float[dense.Length];
            for (int i = 0; i < dense.Length; i++)
                heights[i] = ground(dense[i]);
            double u = 0;
            for (int i = 0; i < dense.Length; i++)
            {
                var p = dense[i];
                float g = heights[i];
                b.Use(FurnitureMaterial.Galvanised, FurnitureRange.SmallDetail, p);
                b.Box(V(p, g + (FenceHeight - 0.3f) * 0.5f), Vector3.UnitX * 0.03f, Vector3.UnitY * ((FenceHeight + 0.3f) * 0.5f), Vector3.UnitZ * 0.03f);
                if (i == 0)
                    continue;
                var q = dense[i - 1];
                float h = heights[i - 1];
                double len = PlanPoint.Distance(p, q);
                if (len < 1e-3)
                    continue;
                var d = (p - q) * (1 / len);
                var normal = D(new PlanPoint(d.North, -d.East));
                b.Use(FurnitureMaterial.ChainLink, FurnitureRange.Small, q);
                b.Quad(V(q, h + 0.05f), V(p, g + 0.05f), V(p, g + FenceHeight), V(q, h + FenceHeight), normal,
                    new Vector2((float)u, -0.05f), new Vector2((float)(u + len), -0.05f), new Vector2((float)(u + len), -FenceHeight), new Vector2((float)u, -FenceHeight));
                b.Use(FurnitureMaterial.Galvanised, FurnitureRange.Small, q);
                b.Beam(V(q, h + FenceHeight), V(p, g + FenceHeight), 0.025f, 0.025f);
                u += len;
            }
        }
    }

    // ---- Jet bridges -----------------------------------------------------------------------------------------------

    /// <summary>Jet bridge proportions, m: rotunda radius and floor height, cab sill height, tunnel sizes, cab.</summary>
    public const float RotundaRadius = 2.0f, RotundaFloor = 4.6f, CabFloor = 3.3f, TunnelWidth = 2.6f, TunnelHeight = 2.6f,
        TunnelStep = 0.12f, CabLength = 3.4f, CabWidth = 3.5f, CabHeight = 3.0f, BogieAt = 0.72f;

    private static void JetBridges(Builder b, AirportFurniture furniture, Func<PlanPoint, float> ground)
    {
        foreach (var pts in furniture.JetBridges)
        {
            if (pts.Length < 2)
                continue;
            var r = pts[0];
            var e = pts[^1];
            double length = PlanPoint.Distance(r, e);
            if (length < 8)
                continue;
            var dir = (e - r) * (1 / length);
            double heading = Math.Atan2(dir.East, dir.North);
            var side = PlanPoint.RightOf(heading);
            float gr = ground(r), ge = ground(e);
            float Floor(double s) => (float)(gr + RotundaFloor + (ge + CabFloor - gr - RotundaFloor) * (s / length));
            PlanPoint At(double s) => r + dir * s;

            // Rotunda on its column.
            b.Use(FurnitureMaterial.BridgeBody, FurnitureRange.Large, r);
            b.Cylinder(V(r, gr + RotundaFloor - 0.3f), V(r, gr + RotundaFloor + 3.0f), RotundaRadius, RotundaRadius, 16, true, true);
            b.Use(FurnitureMaterial.Galvanised, FurnitureRange.Large, r);
            b.Cylinder(V(r, gr - 0.3f), V(r, gr + RotundaFloor - 0.3f), 0.45f, 0.45f, 10, false, false);

            // Three telescoping tunnels, widening towards the cab, overlapping by 1 m.
            double s0 = RotundaRadius - 0.4, s1 = length - CabLength + 0.3;
            double part = (s1 - s0) / 3;
            b.Use(FurnitureMaterial.BridgeBody, FurnitureRange.Large, r);
            for (int k = 0; k < 3; k++)
            {
                double a = s0 + k * part - (k > 0 ? 1 : 0), c = s0 + (k + 1) * part;
                float grow = TunnelStep * k;
                Tunnel(b, At(a), At(c), Floor(a), Floor(c), side, (TunnelWidth + grow) * 0.5f, TunnelHeight + grow, (float)a);
            }

            // The cab and its bellows canopy at the door.
            float yc = Floor(length - CabLength * 0.5);
            var cab = At(length - CabLength * 0.5);
            b.Box(V(cab, yc + CabHeight * 0.5f - 0.3f), D(dir) * (CabLength * 0.5f), Vector3.UnitY * (CabHeight * 0.5f), D(side) * (CabWidth * 0.5f));
            b.Use(FurnitureMaterial.BridgeDark, FurnitureRange.Large, r);
            b.Box(V(At(length + 0.25), yc + CabHeight * 0.5f - 0.3f), D(dir) * 0.25f, Vector3.UnitY * (CabHeight * 0.45f), D(side) * (CabWidth * 0.42f));

            // Drive bogie: two lift columns under the outer tunnel, a cross beam, a wheel each side.
            double sb = length * BogieAt;
            var bogie = At(sb);
            float gb = ground(bogie), under = Floor(sb) - 0.3f;
            b.Use(FurnitureMaterial.Galvanised, FurnitureRange.Large, r);
            foreach (int sign in (ReadOnlySpan<int>)[-1, 1])
                b.Beam(V(bogie + side * (sign * 1.1), gb + 0.9f), V(bogie + side * (sign * 1.1), under), 0.16f, 0.16f);
            b.Use(FurnitureMaterial.BridgeDark, FurnitureRange.Large, r);
            b.Box(V(bogie, gb + 0.8f), D(side) * 1.5f, Vector3.UnitY * 0.22f, D(dir) * 0.4f);
            b.Use(FurnitureMaterial.BridgeDark, FurnitureRange.LargeDetail, r);
            foreach (int sign in (ReadOnlySpan<int>)[-1, 1])
            {
                var w = bogie + side * (sign * 1.25);
                b.Cylinder(V(w - side * 0.18, gb + 0.45f), V(w + side * 0.18, gb + 0.45f), 0.45f, 0.45f, 12, true, true);
            }
        }
    }

    /// <summary>
    /// A box-section tunnel between two plan points with sloping floor heights: walls carry facade coordinates
    /// (u = metres from the rotunda, v = −height above the floor) for the window band, roof and floor a plain stripe.
    /// </summary>
    private static void Tunnel(Builder b, PlanPoint a, PlanPoint c, float floorA, float floorC, PlanPoint side, float halfWidth, float height, float u0)
    {
        float u1 = u0 + (float)PlanPoint.Distance(a, c);
        var s = D(side) * halfWidth;
        var pa = V(a, 0);
        var pc = V(c, 0);
        Vector3 P(Vector3 p, float floor, float sign, float h) => p + s * sign + Vector3.UnitY * (floor - 0.3f + h);
        float H = height + 0.3f; // structure under the floor
        var up = Vector3.UnitY;
        var sideN = Vector3.Normalize(s);
        // Right and left walls.
        foreach (float sign in (ReadOnlySpan<float>)[1, -1])
        {
            b.Quad(P(pa, floorA, sign, 0), P(pc, floorC, sign, 0), P(pc, floorC, sign, H), P(pa, floorA, sign, H), sideN * sign,
                new Vector2(u0, 0.3f), new Vector2(u1, 0.3f), new Vector2(u1, -height), new Vector2(u0, -height));
        }
        b.Quad(P(pa, floorA, -1, H), P(pc, floorC, -1, H), P(pc, floorC, 1, H), P(pa, floorA, 1, H), up,
            new Vector2(u0, -0.4f), new Vector2(u1, -0.4f), new Vector2(u1, -0.45f), new Vector2(u0, -0.45f));
        b.Quad(P(pa, floorA, -1, 0), P(pc, floorC, -1, 0), P(pc, floorC, 1, 0), P(pa, floorA, 1, 0), -up,
            new Vector2(u0, -0.4f), new Vector2(u1, -0.4f), new Vector2(u1, -0.45f), new Vector2(u0, -0.45f));
    }

    // ---- The wind cone ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The wind cone in its own frame: x from the mouth (at the origin, on the swivel) to the tail, y up; u along it
    /// (0–1, the band texture), v round it. Drawn double-sided (its inside shows through the mouth).
    /// </summary>
    public static (VertexModel[] Vertices, int[] Indices) WindsockCone()
    {
        const int sides = 14, rings = 6;
        var v = new List<VertexModel>();
        var idx = new List<int>();
        for (int i = 0; i <= rings; i++)
        {
            float t = (float)i / rings;
            float x = t * WindsockLength, r = WindsockMouth + (WindsockTail - WindsockMouth) * t;
            float slope = (WindsockMouth - WindsockTail) / WindsockLength;
            for (int k = 0; k <= sides; k++)
            {
                double a = 2 * Math.PI * k / sides;
                var radial = new Vector3(0, (float)Math.Cos(a), (float)Math.Sin(a));
                var n = Vector3.Normalize(radial + Vector3.UnitX * slope);
                v.Add(new VertexModel(new Vector3(x, 0, 0) + radial * r, n, new Vector4(1, 0, 0, 1), new Vector2(t, (float)k / sides), Vector2.Zero));
            }
        }
        for (int i = 0; i < rings; i++)
        {
            for (int k = 0; k < sides; k++)
            {
                int a = i * (sides + 1) + k, c = a + sides + 1;
                idx.AddRange([a, c, a + 1, a + 1, c, c + 1]);
            }
        }
        return ([.. v], [.. idx]);
    }

    // ---- Mesh assembly ------------------------------------------------------------------------------------------------

    private sealed class Bucket
    {
        public readonly List<VertexModel> Vertices = [];
        public readonly List<int> Indices = [];
        public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
    }

    /// <summary>Accumulates triangles into (material, range, cell) buckets; front faces counter-clockwise seen from outside.</summary>
    private sealed class Builder
    {
        private readonly Dictionary<(FurnitureMaterial Material, FurnitureRange Range, int X, int Z), Bucket> _buckets = [];
        private Bucket _bucket = new();

        public void Use(FurnitureMaterial material, FurnitureRange range, PlanPoint anchor)
        {
            float cell = range is FurnitureRange.Small or FurnitureRange.SmallDetail ? SmallCell : LargeCell;
            var key = (material, range, (int)Math.Floor(anchor.East / cell), (int)Math.Floor(-anchor.North / cell));
            if (!_buckets.TryGetValue(key, out var bucket))
                _buckets[key] = bucket = new Bucket();
            _bucket = bucket;
        }

        private int Vertex(Vector3 p, Vector3 n, Vector3 tangent, Vector2 uv)
        {
            var b = _bucket;
            b.Vertices.Add(new VertexModel(p, n, new Vector4(tangent, 1), uv, Vector2.Zero));
            b.Min = Vector3.Min(b.Min, p);
            b.Max = Vector3.Max(b.Max, p);
            return b.Vertices.Count - 1;
        }

        /// <summary>A quad a-b-c-d (in order round it) facing <paramref name="normal"/>.</summary>
        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, Vector2 ta, Vector2 tb, Vector2 tc, Vector2 td)
        {
            var edge = b - a;
            var tangent = edge.LengthSquared() > 1e-12f ? Vector3.Normalize(edge) : Vector3.UnitX;
            int i0 = Vertex(a, normal, tangent, ta), i1 = Vertex(b, normal, tangent, tb), i2 = Vertex(c, normal, tangent, tc), i3 = Vertex(d, normal, tangent, td);
            var list = _bucket.Indices;
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) >= 0)
                list.AddRange([i0, i1, i2, i0, i2, i3]);
            else
                list.AddRange([i0, i2, i1, i0, i3, i2]);
        }

        /// <summary>A box from its centre and three orthogonal half-axis vectors; faces mapped in metres.</summary>
        public void Box(Vector3 centre, Vector3 ex, Vector3 ey, Vector3 ez)
        {
            ReadOnlySpan<(Vector3 N, Vector3 P, Vector3 Q)> faces =
            [
                (ex, ez, ey), (-ex, ez, ey), (ez, ex, ey), (-ez, ex, ey), (ey, ex, ez), (-ey, ex, ez),
            ];
            foreach (var (n, p, q) in faces)
            {
                var c = centre + n;
                float lp = p.Length() * 2, lq = q.Length() * 2;
                Face(c - p - q, c + p - q, c + p + q, c - p + q, Vector3.Normalize(n), lp, lq);
            }

            void Face(Vector3 a0, Vector3 a1, Vector3 a2, Vector3 a3, Vector3 n, float lp, float lq) =>
                Quad(a0, a1, a2, a3, n, new Vector2(0, 0), new Vector2(lp, 0), new Vector2(lp, -lq), new Vector2(0, -lq));
        }

        /// <summary>A box-section member between two points (its sides square to the vertical where it can be).</summary>
        public void Beam(Vector3 a, Vector3 c, float halfWidth, float halfHeight)
        {
            var axis = c - a;
            float len = axis.Length();
            if (len < 1e-4f)
                return;
            var dir = axis / len;
            var side = Vector3.Cross(dir, Vector3.UnitY);
            if (side.LengthSquared() < 1e-6f)
                side = Vector3.UnitX;
            side = Vector3.Normalize(side);
            var up = Vector3.Cross(side, dir);
            Box((a + c) * 0.5f, dir * (len * 0.5f), up * halfHeight, side * halfWidth);
        }

        /// <summary>A (truncated) cylinder from <paramref name="a"/> to <paramref name="c"/>, optionally capped.</summary>
        public void Cylinder(Vector3 a, Vector3 c, float ra, float rc, int sides, bool capA, bool capC)
        {
            var axis = c - a;
            float len = axis.Length();
            if (len < 1e-4f)
                return;
            var dir = axis / len;
            var u = Vector3.Cross(dir, Math.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            u = Vector3.Normalize(u);
            var w = Vector3.Cross(dir, u);
            float slope = (ra - rc) / len;
            float circumference = (float)(2 * Math.PI * Math.Max(ra, rc));
            for (int k = 0; k < sides; k++)
            {
                double a0 = 2 * Math.PI * k / sides, a1 = 2 * Math.PI * (k + 1) / sides, am = 0.5 * (a0 + a1);
                var r0 = u * (float)Math.Cos(a0) + w * (float)Math.Sin(a0);
                var r1 = u * (float)Math.Cos(a1) + w * (float)Math.Sin(a1);
                var rm = Vector3.Normalize(u * (float)Math.Cos(am) + w * (float)Math.Sin(am));
                var n = Vector3.Normalize(rm + dir * slope);
                float s0 = circumference * k / sides, s1 = circumference * (k + 1) / sides;
                Quad(a + r0 * ra, a + r1 * ra, c + r1 * rc, c + r0 * rc, n,
                    new Vector2(s0, 0), new Vector2(s1, 0), new Vector2(s1, -len), new Vector2(s0, -len));
            }
            if (capA)
                Cap(a, -dir, ra);
            if (capC)
                Cap(c, dir, rc);

            void Cap(Vector3 centre, Vector3 n, float r)
            {
                int ic = Vertex(centre, n, u, Vector2.Zero);
                int first = -1, previous = -1;
                for (int k = 0; k <= sides; k++)
                {
                    double ang = 2 * Math.PI * k / sides;
                    var p = centre + (u * (float)Math.Cos(ang) + w * (float)Math.Sin(ang)) * r;
                    int i = k == sides ? first : Vertex(p, n, u, new Vector2(p.X - centre.X, p.Z - centre.Z));
                    if (k == 0)
                        first = i;
                    else
                    {
                        var pa = _bucket.Vertices[previous].Position;
                        var pb = _bucket.Vertices[i].Position;
                        if (Vector3.Dot(Vector3.Cross(pa - centre, pb - centre), n) >= 0)
                            _bucket.Indices.AddRange([ic, previous, i]);
                        else
                            _bucket.Indices.AddRange([ic, i, previous]);
                    }
                    previous = i;
                }
            }
        }

        /// <summary>Concatenates the buckets per material in cell order (rows of cells, then range).</summary>
        public FurnitureMeshData Finish(LoadedAirport airport, Vector3[] pivots)
        {
            var data = new FurnitureMeshData { Airport = airport, WindsockPivots = pivots };
            foreach (var group in _buckets.Where(kv => kv.Value.Indices.Count > 0).GroupBy(kv => kv.Key.Material).OrderBy(g => g.Key))
            {
                var vertices = new List<VertexModel>();
                var indices = new List<int>();
                var batches = new List<FurnitureBatch>();
                foreach (var (key, bucket) in group.OrderBy(kv => kv.Key.Z).ThenBy(kv => kv.Key.X).ThenBy(kv => kv.Key.Range))
                {
                    int baseVertex = vertices.Count, start = indices.Count;
                    vertices.AddRange(bucket.Vertices);
                    foreach (int i in bucket.Indices)
                        indices.Add(i + baseVertex);
                    batches.Add(new FurnitureBatch((bucket.Min + bucket.Max) * 0.5f, (bucket.Max - bucket.Min).Length() * 0.5f,
                        MaxDistance(key.Range), start, bucket.Indices.Count / 3));
                }
                data.Meshes.Add((group.Key, [.. vertices], [.. indices], [.. batches]));
            }
            return data;
        }
    }
}
