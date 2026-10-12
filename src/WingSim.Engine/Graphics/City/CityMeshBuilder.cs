using Microsoft.Xna.Framework;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.World.Airports;
using WingSim.World.Airports.Geometry;
using WingSim.World.City;
using WingSim.World.Terrain;

namespace WingSim.Engine.Graphics.City;

/// <summary>The terrain the buildings stand on: ellipsoidal height (m) and water at a point, as the renderer draws it.</summary>
public interface ICityGround
{
    bool TrySample(double latitudeDeg, double longitudeDeg, out double height, out bool water);
}

/// <summary>Bounds of one cell of a tile's mesh in the tile frame: box (for distances) and its bounding sphere (for culling).</summary>
public readonly record struct CityCellBounds(Vector3 Min, Vector3 Max, bool Empty)
{
    public Vector3 Centre => (Min + Max) * 0.5f;
    public float Radius => (Max - Min).Length() * 0.5f;

    /// <summary>Distance from a tile-frame point to the box, m (0 inside).</summary>
    public double Distance(double x, double y, double z)
    {
        double dx = Math.Max(Math.Max(Min.X - x, x - Max.X), 0);
        double dy = Math.Max(Math.Max(Min.Y - y, y - Max.Y), 0);
        double dz = Math.Max(Math.Max(Min.Z - z, z - Max.Z), 0);
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

/// <summary>Vertices and indices of one level of a tile's mesh (one vertex and index buffer on the GPU).</summary>
public sealed record CityMeshPart(CityVertex[] Vertices, int[] Indices)
{
    public long Bytes => (long)Vertices.Length * CityVertex.SizeInBytes + 4L * Indices.Length;
}

/// <summary>
/// A city tile's mesh, ready for upload: the levels of detail that were asked for, one part each, split into
/// <see cref="CityMeshBuilder.CellCount"/> cells (4 × 4 across the tile) so the renderer culls and picks the level per
/// cell with one draw call per contiguous run. The renderer asks for the near level only close to the camera and the
/// mid level within its reach: they are the large parts.
/// </summary>
public sealed class CityMeshData
{
    public required TileId Id { get; init; }
    public required LocalTangentFrame Frame { get; init; }

    /// <summary>Parts by level (near, mid, far); null where that level was not built.</summary>
    public required CityMeshPart?[] Parts { get; init; }

    /// <summary>Height of the packed positions' origin above the tile frame origin, m (CityVertex positions are relative to it).</summary>
    public required float BaseHeight { get; init; }

    /// <summary>Index range of (level, cell) at [level · CellCount + cell] inside its part: first index, triangle count.</summary>
    public required (int Start, int Triangles)[] Ranges { get; init; }

    /// <summary>Bounds of each cell over the levels built (tile frame).</summary>
    public required CityCellBounds[] Cells { get; init; }

    /// <summary>Terrain cache generation the base heights were sampled at.</summary>
    public int TerrainGeneration { get; init; }

    /// <summary>Tile-frame position of a packed vertex.</summary>
    public Vector3 Position(in CityVertex v) => v.Local + new Vector3(0, BaseHeight, 0);

    public int Triangles(int level)
    {
        int sum = 0;
        for (int c = 0; c < CityMeshBuilder.CellCount; c++)
            sum += Ranges[level * CityMeshBuilder.CellCount + c].Triangles;
        return sum;
    }
}

/// <summary>
/// Builds the meshes of a city tile (docs/WORLD_DATA.md §9.4), on a worker thread:
/// <list type="bullet">
/// <item><b>Near</b> (level 0): every building as an extruded prism of its footprint (holes included) with outward
/// facade normals, sunk 0.5 m below the lowest terrain point under its outline (so it never floats on a slope), its top
/// <c>height</c> metres above the mean ground; pitched roofs (gabled, hipped, pyramidal, skillion, dome) on nearly
/// rectangular or convex footprints, flat roofs triangulated otherwise; bridges as decks with parapets and piers.</item>
/// <item><b>Mid</b> (level 1): one simplified prism per building (oriented box below 600 m², else the outline
/// simplified to 3 m), flat roof at mid-roof height, no holes or piers.</item>
/// <item><b>Far blocks</b> (level 2): the low-rise fabric merged into one box per 50 m cell (area-weighted height, the
/// cell's built area). Drawn only to a few kilometres: beyond, a 15 m block is under two pixels tall.</item>
/// <item><b>Skyline</b> (level 3): towers over 60 m, buildings over 4 000 m² and landmarks as oriented boxes, and long
/// bridge decks, out to the far range.</item>
/// </list>
/// Triangles are counter-clockwise seen from outside (the renderer culls clockwise ones). Positions are in the tile
/// frame (east, up, south about the tile centre on the ellipsoid), with the Earth's curvature applied.
/// </summary>
public static class CityMeshBuilder
{
    public const int CellsPerSide = 4;
    public const int CellCount = CellsPerSide * CellsPerSide;
    /// <summary>Near, mid, far blocks (merged low-rise) and skyline (towers, large buildings, landmarks, long bridges).</summary>
    public const int LevelCount = 4;

    /// <summary>The far blocks (level 2).</summary>
    public const int FarBlocks = 2;

    /// <summary>The skyline (level 3): drawn to the far range, while the low blocks stop at <c>CityLodRanges.FarBlocks</c>.</summary>
    public const int Skyline = 3;

    /// <summary>Outline simplification of the near level, m.</summary>
    public const double NearTolerance = 0.25;

    /// <summary>Outline simplification of the mid level (footprints of 600 m² and more; smaller ones are oriented boxes), m.</summary>
    public const double MidTolerance = 3;

    /// <summary>Wall depth below the lowest ground point of the footprint, m.</summary>
    public const double Sink = 0.5;

    /// <summary>Far level: side of the merging cells, m.</summary>
    public const double FarCell = 50;

    /// <summary>Buildings kept individually at the far level: taller than this, m (the skyline)…</summary>
    public const float FarTallHeight = 60;

    /// <summary>…or larger than this, m².</summary>
    public const double FarLargeArea = 4000;

    private sealed class Batch
    {
        public readonly List<CityBuildVertex> Vertices = [];
        public readonly List<int> Indices = [];
    }

    /// <summary>Per-building values shared by the levels.</summary>
    private struct Placed
    {
        public PlanPoint[] Outer;
        public List<PlanPoint[]> Holes;
        public double GroundMin, GroundMean;
        public double Bottom, Top, Eave;
        public double Area;
        public PlanPoint Centroid;
        public Color Wall, Roof, Building;
        public byte StyleByte;
        public int Cell;
    }

    /// <summary>Builds the levels in <paramref name="levels"/> (bit 0 near, 1 mid; the far blocks and skyline, bits 2 and 3, are always built).</summary>
    public static CityMeshData Build(CityTile tile, ICityGround ground, int terrainGeneration = 0, ICityExclusion? exclusion = null, int levels = 15)
    {
        levels |= 12;
        ArgumentNullException.ThrowIfNull(tile);
        ArgumentNullException.ThrowIfNull(ground);
        var id = tile.Id;
        var frame = new LocalTangentFrame(GeodeticPosition.FromDegrees(id.CentreLatitude, id.CentreLongitude, 0));
        var curvature = GroundCurvature.At(id.CentreLatitude * Math.PI / 180);
        var batches = new Batch[LevelCount * CellCount];
        for (int i = 0; i < batches.Length; i++)
            batches[i] = new Batch();
        var ctx = new Context(frame, curvature);

        // Far level accumulators: 50 m cells of low-rise buildings.
        var far = new Dictionary<(int, int), FarCellSum>();

        var placed = new List<Placed>(tile.Buildings.Length);
        for (int b = 0; b < tile.Buildings.Length; b++)
        {
            ref readonly var building = ref tile.Buildings[b];
            if (exclusion is not null && (building.Flags & BuildingTraits.Synthetic) == 0)
            {
                var (bs, bw, bn, be) = tile.Bounds[b];
                if (exclusion.Excludes(0.5 * (bs + bn), 0.5 * (bw + be)))
                    continue;
            }
            if (!Place(tile, building, ground, ctx, out var p))
                continue;
            if ((levels & 1) != 0)
                Near(batches[p.Cell], building, p, ctx);
            if ((levels & 2) != 0)
                Mid(batches[CellCount + p.Cell], building, p, ctx);
            if (building.Height > FarTallHeight || p.Area > FarLargeArea || (building.Flags & BuildingTraits.Landmark) != 0)
                Box(batches[Skyline * CellCount + p.Cell], p, p.Bottom, building.Height > FarTallHeight ? p.Top - 0.5 * (p.Top - p.Eave) : p.Eave + 0.5 * (p.Top - p.Eave), ctx, simplifyArea: double.MaxValue);
            else
            {
                var key = ((int)Math.Floor(p.Centroid.East / FarCell), (int)Math.Floor(p.Centroid.North / FarCell));
                far.TryGetValue(key, out var sum);
                sum.Add(p, 0.5 * (p.Eave + p.Top));
                far[key] = sum;
            }
            placed.Add(p);
        }
        foreach (var ((cx, cy), sum) in far)
            sum.Emit(batches, cx, cy, ctx, tile);

        for (int r = 0; r < tile.Bridges.Length; r++)
            Bridge(tile, tile.Bridges[r], ground, ctx, batches, levels);

        // Concatenate per level, then cell, so a level's cells are contiguous runs; positions relative to the base height.
        var ranges = new (int, int)[batches.Length];
        var min = new Vector3[CellCount];
        var max = new Vector3[CellCount];
        for (int c = 0; c < CellCount; c++)
        {
            min[c] = new Vector3(float.MaxValue);
            max[c] = new Vector3(float.MinValue);
        }
        float low = float.MaxValue;
        foreach (var batch in batches)
        {
            foreach (var v in batch.Vertices)
                low = Math.Min(low, v.Position.Y);
        }
        float baseHeight = low == float.MaxValue ? 0 : MathF.Floor(low);
        CityMeshPart Part(int level)
        {
            int vertexCount = 0, indexCount = 0;
            for (int k = level * CellCount; k < (level + 1) * CellCount; k++)
            {
                vertexCount += batches[k].Vertices.Count;
                indexCount += batches[k].Indices.Count;
            }
            var vertices = new CityVertex[vertexCount];
            var indices = new int[indexCount];
            int v0 = 0, i0 = 0;
            for (int k = level * CellCount; k < (level + 1) * CellCount; k++)
            {
                var batch = batches[k];
                int cell = k % CellCount;
                for (int v = 0; v < batch.Vertices.Count; v++)
                {
                    var vertex = batch.Vertices[v];
                    vertices[v0 + v] = CityVertex.Pack(vertex, baseHeight);
                    min[cell] = Vector3.Min(min[cell], vertex.Position);
                    max[cell] = Vector3.Max(max[cell], vertex.Position);
                }
                for (int i = 0; i < batch.Indices.Count; i++)
                    indices[i0 + i] = batch.Indices[i] + v0;
                ranges[k] = (i0, batch.Indices.Count / 3);
                v0 += batch.Vertices.Count;
                i0 += batch.Indices.Count;
            }
            return new CityMeshPart(vertices, indices);
        }
        var parts = new CityMeshPart?[LevelCount];
        for (int level = 0; level < LevelCount; level++)
        {
            if ((levels & (1 << level)) != 0)
                parts[level] = Part(level);
        }
        var cells = new CityCellBounds[CellCount];
        for (int c = 0; c < CellCount; c++)
        {
            bool empty = min[c].X > max[c].X;
            cells[c] = empty ? new CityCellBounds(Vector3.Zero, Vector3.Zero, true) : new CityCellBounds(min[c], max[c], false);
        }
        return new CityMeshData { Id = id, Frame = frame, Parts = parts, BaseHeight = baseHeight, Ranges = ranges, Cells = cells, TerrainGeneration = terrainGeneration };
    }

    /// <summary>Plan coordinates and curvature of a tile frame.</summary>
    private sealed class Context(LocalTangentFrame frame, GroundCurvature curvature)
    {
        public LocalTangentFrame Frame { get; } = frame;

        public PlanPoint Plan(double lat, double lon)
        {
            var enu = Frame.EcefToLocal(Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(lat, lon, 0)));
            return new PlanPoint(enu.X, enu.Y);
        }

        public (double Lat, double Lon) Geodetic(PlanPoint p)
        {
            var geo = Wgs84.EcefToGeodetic(Frame.LocalToEcef(new Vec3d(p.East, p.North, -curvature.Drop(p.East, p.North))));
            return (geo.Latitude * MathUtil.RadToDeg, geo.Longitude * MathUtil.RadToDeg);
        }

        /// <summary>Tile-frame position of a plan point at an ellipsoidal height.</summary>
        public Vector3 At(PlanPoint p, double height) =>
            new((float)p.East, (float)(height - curvature.Drop(p.East, p.North)), (float)-p.North);
    }

    private static int CellOf(TileId id, double lat, double lon)
    {
        int cx = Math.Clamp((int)Math.Floor((lon - id.West) / id.Span * CellsPerSide), 0, CellsPerSide - 1);
        int cy = Math.Clamp((int)Math.Floor((id.North - lat) / id.Span * CellsPerSide), 0, CellsPerSide - 1);
        return cy * CellsPerSide + cx;
    }

    private static Color Rgb(int rgb, byte a = 255) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, a);

    private static bool Place(CityTile tile, in CityBuilding b, ICityGround ground, Context ctx, out Placed p)
    {
        p = default;
        var (start, end) = tile.Ring(b.FirstRing);
        if (end - start < 3)
            return false;
        var outer = new PlanPoint[end - start];
        double gMin = double.MaxValue, gSum = 0;
        int samples = 0;
        double latSum = 0, lonSum = 0;
        for (int k = start; k < end; k++)
        {
            double lat = tile.Latitudes[k], lon = tile.Longitudes[k];
            outer[k - start] = ctx.Plan(lat, lon);
            latSum += lat;
            lonSum += lon;
            if (ground.TrySample(lat, lon, out double h, out _))
            {
                gMin = Math.Min(gMin, h);
                gSum += h;
                samples++;
            }
        }
        double cLat = latSum / (end - start), cLon = lonSum / (end - start);
        if (ground.TrySample(cLat, cLon, out double hc, out _))
        {
            gMin = Math.Min(gMin, hc);
            gSum += hc;
            samples++;
        }
        if (samples == 0)
            return false;
        // Survey-grade outlines (cadastre imports) carry vertices every few decimetres along straight walls: dropping
        // those within 0.25 m of the outline is invisible and halves the near level of a dense centre.
        outer = FootprintGeometry.Simplify(Polygons.Clean(outer), NearTolerance);
        if (outer.Length < 3)
            return false;
        if (Polygons.SignedArea(outer) < 0)
            Array.Reverse(outer);
        var holes = new List<PlanPoint[]>();
        for (int r = 1; r < b.RingCount; r++)
        {
            var (hs, he) = tile.Ring(b.FirstRing + r);
            var hole = new PlanPoint[he - hs];
            for (int k = hs; k < he; k++)
                hole[k - hs] = ctx.Plan(tile.Latitudes[k], tile.Longitudes[k]);
            hole = FootprintGeometry.Simplify(Polygons.Clean(hole), NearTolerance);
            if (hole.Length < 3)
                continue;
            if (Polygons.SignedArea(hole) > 0)
                Array.Reverse(hole);
            holes.Add(hole);
        }
        double mean = gSum / samples;
        // Landmark models (several boxes centred on one node): every box stands on the ground at the node, so the
        // statue's arms line up with its body on a summit.
        if ((b.Flags & (BuildingTraits.Landmark | BuildingTraits.Part)) == (BuildingTraits.Landmark | BuildingTraits.Part)
            && ground.TrySample(cLat, cLon, out double atNode, out _))
            mean = atNode;
        ulong seed = CityBaker.Hash((ulong)b.OsmId ^ ((ulong)(uint)CityTileCodec.ToFixed(cLat) << 32) ^ (uint)CityTileCodec.ToFixed(cLon));
        double area = FootprintGeometry.Area(outer, holes);
        var (style, shops) = CityPalette.Style(b, seed);
        double storey = b.Levels > 0 ? Math.Clamp((b.Height - b.MinHeight - b.RoofHeight) / b.Levels, 2.6, 6) : BuildingHeights.StoreyHeight(b.Class);
        p = new Placed
        {
            Outer = outer, Holes = holes, GroundMin = gMin, GroundMean = mean,
            Bottom = b.MinHeight > 0 ? mean + b.MinHeight : gMin - Sink,
            Top = mean + b.Height,
            Eave = mean + b.Height - b.RoofHeight,
            Area = area,
            Centroid = FootprintGeometry.Centroid(outer),
            Wall = Rgb(CityPalette.WallColour(b, seed), (byte)((byte)style | (shops ? 8 : 0))),
            Roof = Rgb(CityPalette.RoofColour(b, area, seed)),
            Building = new Color((byte)(seed >> 40), (byte)Math.Clamp(Math.Round(storey * 10), 20, 255), CityPalette.Occupancy(b.Class), (byte)0),
            StyleByte = (byte)style,
            Cell = CellOf(tile.Id, cLat, cLon),
        };
        if (p.Top < p.Bottom + 1)
            p.Top = p.Bottom + 1;
        p.Eave = Math.Clamp(p.Eave, p.Bottom + 0.5, p.Top);
        return true;
    }

    // ---- Near level ---------------------------------------------------------------------------------------

    private static void Near(Batch batch, in CityBuilding b, in Placed p, Context ctx)
    {
        bool pitched = b.Roof != RoofShape.Flat && p.Top - p.Eave > 0.3 && p.Holes.Count == 0;
        bool box = pitched && FootprintGeometry.IsNearlyRectangular(p.Outer);
        bool convex = pitched && !box && FootprintGeometry.IsConvex(p.Outer) && b.Roof is RoofShape.Pyramidal or RoofShape.Dome or RoofShape.Hipped;
        double wallTop = box || convex ? p.Eave : p.Top;
        Walls(batch, p.Outer, p.Bottom, wallTop, p, ctx);
        foreach (var hole in p.Holes)
            Walls(batch, hole, p.Bottom, wallTop, p, ctx);
        if (b.MinHeight > 0)
            Flat(batch, p.Outer, p.Holes, p.Bottom, p, ctx, down: true);
        if (box)
            BoxRoof(batch, b, p, ctx);
        else if (convex && b.Roof == RoofShape.Dome)
            DomeRoof(batch, p, ctx);
        else if (convex)
            ApexRoof(batch, p.Outer, p.Centroid, p.Eave, p.Top, p, ctx);
        else
            Flat(batch, p.Outer, p.Holes, p.Top, p, ctx, down: false);
    }

    private static void Walls(Batch batch, PlanPoint[] ring, double bottom, double top, in Placed p, Context ctx)
    {
        // Ring orientation: outer counter-clockwise, holes clockwise; the outward side is right of each edge.
        double u = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            var a = ring[i];
            var c = ring[(i + 1) % ring.Length];
            var d = c - a;
            double len = d.Length;
            if (len < 0.05)
                continue;
            var normal = CityVertex.PackNormal(new Vector3((float)(d.North / len), 0, (float)(d.East / len)), CitySurface.Wall);
            // u restarts below the wrap at a corner (16-bit facade coordinates; see CityVertex.FacadeWrap).
            double u0 = u % CityVertex.FacadeWrap;
            Quad(batch, ctx.At(a, bottom), ctx.At(c, bottom), ctx.At(c, top), ctx.At(a, top), normal,
                new Vector2((float)u0, (float)(bottom - p.GroundMean)), new Vector2((float)(u0 + len), (float)(top - p.GroundMean)), p.Wall, p.Building);
            u += len;
        }
    }

    /// <summary>A wall quad a0, b0 (bottom), b1, a1 (top), counter-clockwise from outside; facade uv from (u0, v0) to (u1, v1).</summary>
    private static void Quad(Batch batch, Vector3 a0, Vector3 b0, Vector3 b1, Vector3 a1, Color normal, Vector2 uv0, Vector2 uv1, Color albedo, Color building)
    {
        int s = batch.Vertices.Count;
        batch.Vertices.Add(new CityBuildVertex(a0, normal, uv0, albedo, building));
        batch.Vertices.Add(new CityBuildVertex(b0, normal, new Vector2(uv1.X, uv0.Y), albedo, building));
        batch.Vertices.Add(new CityBuildVertex(b1, normal, uv1, albedo, building));
        batch.Vertices.Add(new CityBuildVertex(a1, normal, new Vector2(uv0.X, uv1.Y), albedo, building));
        batch.Indices.Add(s);
        batch.Indices.Add(s + 1);
        batch.Indices.Add(s + 2);
        batch.Indices.Add(s);
        batch.Indices.Add(s + 2);
        batch.Indices.Add(s + 3);
    }

    /// <summary>A flat polygon (roof, or the underside of a raised part when <paramref name="down"/>).</summary>
    private static void Flat(Batch batch, PlanPoint[] outer, IReadOnlyList<PlanPoint[]> holes, double height, in Placed p, Context ctx, bool down)
    {
        var (vertices, triangles) = Polygons.Triangulate(outer, holes);
        if (triangles.Length == 0)
            return;
        var normal = CityVertex.PackNormal(down ? -Vector3.UnitY : Vector3.UnitY, down ? CitySurface.Wall : CitySurface.Roof);
        var albedo = down ? p.Wall : p.Roof;
        int s = batch.Vertices.Count;
        foreach (var v in vertices)
            batch.Vertices.Add(new CityBuildVertex(ctx.At(v, height), normal, new Vector2((float)v.East, (float)-v.North), albedo, p.Building));
        for (int i = 0; i < triangles.Length; i += 3)
        {
            batch.Indices.Add(s + triangles[i]);
            batch.Indices.Add(s + (down ? triangles[i + 2] : triangles[i + 1]));
            batch.Indices.Add(s + (down ? triangles[i + 1] : triangles[i + 2]));
        }
    }

    /// <summary>
    /// A planar triangle with its own face normal (roof facets, gables), turned to face away from <paramref name="inside"/>
    /// (a point inside the building): counter-clockwise from outside whatever order the corners come in.
    /// </summary>
    private static void Triangle(Batch batch, Vector3 a, Vector3 b, Vector3 c, CitySurface surface, Color albedo, Color building, Vector3 inside)
    {
        var n = Vector3.Cross(b - a, c - a);
        if (n.LengthSquared() < 1e-8f)
            return;
        n.Normalize();
        if (Vector3.Dot(n, (a + b + c) / 3 - inside) < 0)
        {
            (b, c) = (c, b);
            n = -n;
        }
        var packed = CityVertex.PackNormal(n, surface);
        int s = batch.Vertices.Count;
        foreach (var v in (ReadOnlySpan<Vector3>)[a, b, c])
            batch.Vertices.Add(new CityBuildVertex(v, packed, new Vector2(v.X, v.Z), albedo, building));
        batch.Indices.Add(s);
        batch.Indices.Add(s + 1);
        batch.Indices.Add(s + 2);
    }

    /// <summary>Gable ends and skillion sides: the wall colour without windows.</summary>
    private static Color Gable(Color wall) => new(wall.R, wall.G, wall.B, (byte)FacadeStyle.Blank);

    /// <summary>Gabled, hipped, pyramidal and skillion roofs on the footprint's oriented box (0.3 m eaves on houses).</summary>
    private static void BoxRoof(Batch batch, in CityBuilding b, in Placed p, Context ctx)
    {
        var box = FootprintGeometry.MinimumBox(p.Outer);
        bool across = (b.Flags & BuildingTraits.RidgeAcross) != 0;
        var r = across ? box.Across : box.Axis;
        var q = across ? box.Axis : box.Across;
        double eaves = b.Class is BuildingClass.House or BuildingClass.Generic && p.Area < 400 ? 0.3 : 0;
        double hr = (across ? box.HalfShort : box.HalfLong) + eaves, hq = (across ? box.HalfLong : box.HalfShort) + eaves;
        var c = box.Centre;
        // Eaves sit slightly below the wall top when they overhang (the slope continued outwards).
        double rise = p.Top - p.Eave;
        double eave = p.Eave - (eaves > 0 && hq > 0 ? rise * eaves / hq : 0);
        Vector3 At(double sr, double sq, double h) => ctx.At(c + r * sr + q * sq, h);
        var inside = ctx.At(c, p.Eave - 0.5 * (p.Eave - p.Bottom));
        var gable = Gable(p.Wall);
        switch (b.Roof)
        {
            case RoofShape.Gabled:
            {
                Vector3 r0 = At(-hr, 0, p.Top), r1 = At(hr, 0, p.Top);
                // Slopes: +q side and −q side.
                RoofQuad(batch, At(-hr, hq, eave), r0, r1, At(hr, hq, eave), p);
                RoofQuad(batch, At(hr, -hq, eave), r1, r0, At(-hr, -hq, eave), p);
                // Gable triangles (walls) at both ends, from the wall top up to the ridge.
                double gr = hr - eaves;
                Triangle(batch, At(gr, -hq + eaves, p.Eave), At(gr, hq - eaves, p.Eave), At(gr, 0, p.Top), CitySurface.Wall, gable, p.Building, inside);
                Triangle(batch, At(-gr, hq - eaves, p.Eave), At(-gr, -hq + eaves, p.Eave), At(-gr, 0, p.Top), CitySurface.Wall, gable, p.Building, inside);
                break;
            }
            case RoofShape.Hipped when hr > hq:
            {
                double ridge = hr - hq;
                Vector3 r0 = At(-ridge, 0, p.Top), r1 = At(ridge, 0, p.Top);
                Vector3 c00 = At(-hr, -hq, eave), c10 = At(hr, -hq, eave), c11 = At(hr, hq, eave), c01 = At(-hr, hq, eave);
                RoofQuad(batch, c01, r0, r1, c11, p);
                RoofQuad(batch, c10, r1, r0, c00, p);
                Triangle(batch, c11, r1, c10, CitySurface.Roof, p.Roof, p.Building, inside);
                Triangle(batch, c00, r0, c01, CitySurface.Roof, p.Roof, p.Building, inside);
                break;
            }
            case RoofShape.Skillion:
            {
                // Low edge on −q, high edge on +q.
                Vector3 l0 = At(-hr, -hq, eave), l1 = At(hr, -hq, eave), h0 = At(-hr, hq, p.Top), h1 = At(hr, hq, p.Top);
                RoofQuad(batch, h0, h1, l1, l0, p);
                double gr = hr - eaves, gq = hq - eaves;
                Triangle(batch, At(gr, -gq, p.Eave), At(gr, gq, p.Eave), At(gr, gq, p.Top), CitySurface.Wall, gable, p.Building, inside);
                Triangle(batch, At(-gr, gq, p.Eave), At(-gr, -gq, p.Eave), At(-gr, gq, p.Top), CitySurface.Wall, gable, p.Building, inside);
                var n = CityVertex.PackNormal(new Vector3((float)q.East, 0, (float)-q.North), CitySurface.Wall);
                var hi0 = At(-gr, gq, p.Eave);
                var hi1 = At(gr, gq, p.Eave);
                // Counter-clockwise from outside (+q): whichever way r runs.
                bool ccw = Vector3.Dot(Vector3.Cross(hi1 - hi0, At(gr, gq, p.Top) - hi0), new Vector3((float)q.East, 0, (float)-q.North)) > 0;
                if (ccw)
                    Quad(batch, hi0, hi1, At(gr, gq, p.Top), At(-gr, gq, p.Top), n, new Vector2(0, (float)(p.Eave - p.GroundMean)), new Vector2((float)(2 * gr), (float)(p.Top - p.GroundMean)), gable, p.Building);
                else
                    Quad(batch, hi1, hi0, At(-gr, gq, p.Top), At(gr, gq, p.Top), n, new Vector2(0, (float)(p.Eave - p.GroundMean)), new Vector2((float)(2 * gr), (float)(p.Top - p.GroundMean)), gable, p.Building);
                break;
            }
            default: // pyramidal, dome on a box, hipped on a square
            {
                Vector3 apex = At(0, 0, p.Top);
                Vector3 c00 = At(-hr, -hq, eave), c10 = At(hr, -hq, eave), c11 = At(hr, hq, eave), c01 = At(-hr, hq, eave);
                Triangle(batch, c00, c10, apex, CitySurface.Roof, p.Roof, p.Building, inside);
                Triangle(batch, c10, c11, apex, CitySurface.Roof, p.Roof, p.Building, inside);
                Triangle(batch, c11, c01, apex, CitySurface.Roof, p.Roof, p.Building, inside);
                Triangle(batch, c01, c00, apex, CitySurface.Roof, p.Roof, p.Building, inside);
                break;
            }
        }
    }

    /// <summary>A roof quad given counter-clockwise from above (two facet triangles sharing the face normal).</summary>
    private static void RoofQuad(Batch batch, Vector3 a, Vector3 b, Vector3 c, Vector3 d, in Placed p)
    {
        var n = Vector3.Cross(b - a, c - a);
        if (n.LengthSquared() < 1e-8f)
            return;
        n.Normalize();
        if (n.Y < 0)
        {
            (b, d) = (d, b);
            n = -n;
        }
        var packed = CityVertex.PackNormal(n, CitySurface.Roof);
        int s = batch.Vertices.Count;
        foreach (var v in (ReadOnlySpan<Vector3>)[a, b, c, d])
            batch.Vertices.Add(new CityBuildVertex(v, packed, new Vector2(v.X, v.Z), p.Roof, p.Building));
        batch.Indices.Add(s);
        batch.Indices.Add(s + 1);
        batch.Indices.Add(s + 2);
        batch.Indices.Add(s);
        batch.Indices.Add(s + 2);
        batch.Indices.Add(s + 3);
    }

    /// <summary>Pyramidal roof over a convex footprint: a facet from every edge to the apex above the centroid.</summary>
    private static void ApexRoof(Batch batch, PlanPoint[] ring, PlanPoint centre, double eave, double top, in Placed p, Context ctx)
    {
        var apex = ctx.At(centre, top);
        var inside = ctx.At(centre, eave - 1);
        for (int i = 0; i < ring.Length; i++)
            Triangle(batch, ctx.At(ring[i], eave), ctx.At(ring[(i + 1) % ring.Length], eave), apex, CitySurface.Roof, p.Roof, p.Building, inside);
    }

    /// <summary>Dome over a convex footprint: four rings on a quarter ellipse, then a fan to the top.</summary>
    private static void DomeRoof(Batch batch, in Placed p, Context ctx)
    {
        const int steps = 4;
        var c = p.Centroid;
        double rise = p.Top - p.Eave;
        PlanPoint Scale(PlanPoint v, double s) => c + (v - c) * s;
        var inside = ctx.At(c, p.Eave - 1);
        for (int k = 0; k < steps; k++)
        {
            double t0 = k * Math.PI / 2 / steps, t1 = (k + 1) * Math.PI / 2 / steps;
            double s0 = Math.Cos(t0), s1 = Math.Cos(t1), h0 = p.Eave + rise * Math.Sin(t0), h1 = p.Eave + rise * Math.Sin(t1);
            for (int i = 0; i < p.Outer.Length; i++)
            {
                var a = p.Outer[i];
                var b = p.Outer[(i + 1) % p.Outer.Length];
                if (k == steps - 1)
                {
                    Triangle(batch, ctx.At(Scale(a, s0), h0), ctx.At(Scale(b, s0), h0), ctx.At(c, p.Top), CitySurface.Roof, p.Roof, p.Building, inside);
                    continue;
                }
                Vector3 a0 = ctx.At(Scale(a, s0), h0), b0 = ctx.At(Scale(b, s0), h0), b1 = ctx.At(Scale(b, s1), h1), a1 = ctx.At(Scale(a, s1), h1);
                Triangle(batch, a0, b0, b1, CitySurface.Roof, p.Roof, p.Building, inside);
                Triangle(batch, a0, b1, a1, CitySurface.Roof, p.Roof, p.Building, inside);
            }
        }
    }

    // ---- Mid and far levels -------------------------------------------------------------------------------

    private static void Mid(Batch batch, in CityBuilding b, in Placed p, Context ctx) =>
        Box(batch, p, p.Bottom, p.Eave + 0.5 * (p.Top - p.Eave), ctx, simplifyArea: 600);

    /// <summary>
    /// One prism: the oriented box of the footprint below <paramref name="simplifyArea"/> m² (and for
    /// <see cref="double.MaxValue"/>), else the outline simplified to 2 m; flat top.
    /// </summary>
    private static void Box(Batch batch, in Placed p, double bottom, double top, Context ctx, double simplifyArea)
    {
        PlanPoint[] ring;
        if (p.Area < simplifyArea || simplifyArea == double.MaxValue)
        {
            var box = FootprintGeometry.MinimumBox(p.Outer);
            var u = box.Axis * box.HalfLong;
            var v = box.Across * box.HalfShort;
            ring = [box.Centre - u - v, box.Centre + u - v, box.Centre + u + v, box.Centre - u + v];
            if (Polygons.SignedArea(ring) < 0)
                Array.Reverse(ring);
        }
        else
            ring = FootprintGeometry.Simplify(p.Outer, MidTolerance);
        Walls(batch, ring, bottom, top, p, ctx);
        Flat(batch, ring, [], top, p, ctx, down: false);
    }

    /// <summary>The low-rise buildings of one 50 m cell, merged.</summary>
    private struct FarCellSum
    {
        public double Area, HeightArea, East, North, Bottom;
        public int Count;
        public double LargestArea;
        public Placed Largest;

        public void Add(in Placed p, double top)
        {
            Area += p.Area;
            HeightArea += (top - p.GroundMean) * p.Area;
            East += p.Centroid.East * p.Area;
            North += p.Centroid.North * p.Area;
            Bottom += p.Bottom * p.Area;
            Count++;
            if (p.Area > LargestArea)
            {
                LargestArea = p.Area;
                Largest = p;
            }
        }

        /// <summary>A square of the cell's built area at the area-weighted centroid and mean height (its largest building's look).</summary>
        public readonly void Emit(Batch[] batches, int cx, int cy, Context ctx, CityTile tile)
        {
            if (Area < 20)
                return;
            var centre = new PlanPoint(East / Area, North / Area);
            double half = 0.5 * Math.Min(Math.Sqrt(Area), FarCell * 0.95);
            double bottom = Bottom / Area;
            double top = bottom + CityMeshBuilder.Sink + HeightArea / Area;
            var p = Largest;
            p.Centroid = centre;
            var (lat, lon) = ctx.Geodetic(centre);
            int cell = CellOf(tile.Id, lat, lon);
            PlanPoint[] ring = [centre + new PlanPoint(-half, -half), centre + new PlanPoint(half, -half), centre + new PlanPoint(half, half), centre + new PlanPoint(-half, half)];
            p.GroundMean = bottom + CityMeshBuilder.Sink;
            Walls(batches[FarBlocks * CellCount + cell], ring, bottom, top, p, ctx);
            Flat(batches[FarBlocks * CellCount + cell], ring, [], top, p, ctx, down: false);
            _ = cx;
            _ = cy;
        }
    }

    // ---- Bridges -----------------------------------------------------------------------------------------

    /// <summary>Spacing of bridge piers, m.</summary>
    public const double PierSpacing = 45;

    /// <summary>Deck thickness, m.</summary>
    public const double DeckThickness = 1.8;

    /// <summary>
    /// Deck height along a bridge (ellipsoidal, m) at its sample points: over water the clearance of the class
    /// (20 m for motorway and trunk bridges, 8 m otherwise: open-water spans clear shipping and tides), over land 6 m;
    /// a running maximum over ±60 m keeps the deck level over narrow valleys and the clearance over channels, then a
    /// ±60 m mean smooths it. Ends that do not continue as another bridge ramp down to the road on the ground over up to
    /// 300 m (a third of the bridge at most): motorway approach grades stay near 5 %.
    /// </summary>
    public static double[] DeckProfile(ReadOnlySpan<double> distance, ReadOnlySpan<double> groundHeight, ReadOnlySpan<bool> water, bool major, bool startOnGround, bool endOnGround)
    {
        int n = distance.Length;
        var target = new double[n];
        for (int i = 0; i < n; i++)
            target[i] = groundHeight[i] + (water[i] ? (major ? 20 : 8) : 6);
        var high = new double[n];
        for (int i = 0; i < n; i++)
        {
            double m = double.MinValue;
            for (int j = 0; j < n; j++)
            {
                if (Math.Abs(distance[j] - distance[i]) <= 60)
                    m = Math.Max(m, target[j]);
            }
            high[i] = m;
        }
        var deck = new double[n];
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            int count = 0;
            for (int j = 0; j < n; j++)
            {
                if (Math.Abs(distance[j] - distance[i]) <= 60)
                {
                    sum += high[j];
                    count++;
                }
            }
            deck[i] = sum / count;
        }
        double length = distance[n - 1];
        double ramp = Math.Min(300, length / 3);
        for (int i = 0; i < n; i++)
        {
            if (startOnGround && distance[i] < ramp)
                deck[i] = Lerp(groundHeight[0] + 0.3, deck[i], Smooth(distance[i] / ramp));
            if (endOnGround && length - distance[i] < ramp)
                deck[i] = Lerp(groundHeight[n - 1] + 0.3, deck[i], Smooth((length - distance[i]) / ramp));
        }
        return deck;

        static double Lerp(double a, double b, double t) => a + (b - a) * t;
        static double Smooth(double t) => t * t * (3 - 2 * t);
    }

    private static void Bridge(CityTile tile, in CityBridge bridge, ICityGround ground, Context ctx, Batch[] batches, int levels)
    {
        if (bridge.PointCount < 2)
            return;
        // Resample the centre line every ≤ 15 m.
        var points = new List<PlanPoint>();
        var geo = new List<(double Lat, double Lon)>();
        for (int k = 0; k < bridge.PointCount; k++)
        {
            int i = bridge.FirstPoint + k;
            var p = ctx.Plan(tile.Latitudes[i], tile.Longitudes[i]);
            if (k > 0)
            {
                var prev = points[^1];
                var prevGeo = geo[^1];
                int steps = (int)Math.Ceiling(PlanPoint.Distance(prev, p) / 15);
                for (int s = 1; s < steps; s++)
                {
                    double t = (double)s / steps;
                    points.Add(prev + (p - prev) * t);
                    geo.Add((prevGeo.Lat + (tile.Latitudes[i] - prevGeo.Lat) * t, prevGeo.Lon + (tile.Longitudes[i] - prevGeo.Lon) * t));
                }
            }
            points.Add(p);
            geo.Add((tile.Latitudes[i], tile.Longitudes[i]));
        }
        int n = points.Count;
        var distance = new double[n];
        var height = new double[n];
        var water = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (i > 0)
                distance[i] = distance[i - 1] + PlanPoint.Distance(points[i - 1], points[i]);
            if (!ground.TrySample(geo[i].Lat, geo[i].Lon, out height[i], out water[i]))
                return;
        }
        if (distance[n - 1] < 3)
            return;
        bool major = bridge.Kind == BridgeKind.Road && bridge.Width >= 8;
        var deck = DeckProfile(distance, height, water, major, (bridge.Continues & 1) == 0 && !water[0], (bridge.Continues & 2) == 0 && !water[n - 1]);

        var mid = geo[n / 2];
        int cell = CellOf(tile.Id, mid.Lat, mid.Lon);
        var concrete = Rgb(CityPalette.BridgeConcrete, (byte)FacadeStyle.Blank);
        var asphalt = Rgb(CityPalette.Asphalt);
        var building = new Color((byte)0, (byte)30, (byte)3, (byte)0);
        double half = 0.5 * bridge.Width;
        for (int level = 0; level < LevelCount; level++)
        {
            // Bridges: near and mid in detail, the skyline carries the long ones (a deck is no low-rise block).
            if (level == FarBlocks || (level == Skyline && distance[n - 1] < 400) || (levels & (1 << level)) == 0)
                continue;
            var batch = batches[level * CellCount + cell];
            for (int i = 0; i + 1 < n; i++)
            {
                var a = points[i];
                var b = points[i + 1];
                var d = b - a;
                double len = d.Length;
                if (len < 0.01)
                    continue;
                var dir = d * (1 / len);
                var right = new PlanPoint(dir.North, -dir.East);
                // Mitre-free joints: each segment is its own box (deck pieces overlap slightly at bends).
                double extend = 0.5;
                var a2 = a - dir * extend;
                var b2 = b + dir * extend;
                double ha = deck[i], hb = deck[i + 1];
                Vector3 aL = ctx.At(a2 - right * half, ha), aR = ctx.At(a2 + right * half, ha), bL = ctx.At(b2 - right * half, hb), bR = ctx.At(b2 + right * half, hb);
                // Top (asphalt): counter-clockwise from above is aR, bR, bL, aL... seen from +y with x east, z south.
                var up = CityVertex.PackNormal(Vector3.UnitY, CitySurface.Deck);
                int s = batch.Vertices.Count;
                foreach (var v in (ReadOnlySpan<Vector3>)[aL, aR, bR, bL])
                    batch.Vertices.Add(new CityBuildVertex(v, up, new Vector2(v.X, v.Z), asphalt, building));
                AddQuadIndices(batch, s, aL, aR, bR, Vector3.UnitY);
                // Sides and underside.
                double bottomA = ha - DeckThickness, bottomB = hb - DeckThickness;
                double parapet = level == 0 && bridge.Kind != BridgeKind.Rail ? 1.0 : 0.0;
                var nR = CityVertex.PackNormal(new Vector3((float)right.East, 0, (float)-right.North), CitySurface.Wall);
                var nL = CityVertex.PackNormal(new Vector3((float)-right.East, 0, (float)right.North), CitySurface.Wall);
                Quad(batch, ctx.At(a2 + right * half, bottomA), ctx.At(b2 + right * half, bottomB), ctx.At(b2 + right * half, hb + parapet), ctx.At(a2 + right * half, ha + parapet), nR,
                    new Vector2((float)distance[i], 0), new Vector2((float)distance[i + 1], (float)(DeckThickness + parapet)), concrete, building);
                Quad(batch, ctx.At(b2 - right * half, bottomB), ctx.At(a2 - right * half, bottomA), ctx.At(a2 - right * half, ha + parapet), ctx.At(b2 - right * half, hb + parapet), nL,
                    new Vector2((float)distance[i + 1], 0), new Vector2((float)distance[i], (float)(DeckThickness + parapet)), concrete, building);
                var downN = CityVertex.PackNormal(-Vector3.UnitY, CitySurface.Wall);
                s = batch.Vertices.Count;
                Vector3 uL = ctx.At(a2 - right * half, bottomA), uR = ctx.At(a2 + right * half, bottomA), vR = ctx.At(b2 + right * half, bottomB), vL = ctx.At(b2 - right * half, bottomB);
                foreach (var v in (ReadOnlySpan<Vector3>)[uL, uR, vR, vL])
                    batch.Vertices.Add(new CityBuildVertex(v, downN, new Vector2(v.X, v.Z), concrete, building));
                AddQuadIndices(batch, s, uL, uR, vR, -Vector3.UnitY);
            }
            if (level == Skyline)
                continue;
            // Piers where the deck stands clear of the ground.
            double next = PierSpacing * 0.5;
            for (int i = 0; i < n; i++)
            {
                if (distance[i] < next)
                    continue;
                next = distance[i] + PierSpacing;
                double clear = deck[i] - DeckThickness - height[i];
                if (clear < 2)
                    continue;
                int j = Math.Min(i + 1, n - 1), k = Math.Max(i - 1, 0);
                var dir = points[j] - points[k];
                double len = dir.Length;
                if (len < 1e-3)
                    continue;
                dir *= 1 / len;
                var right = new PlanPoint(dir.North, -dir.East);
                double pierHalf = Math.Min(0.35 * bridge.Width, 6);
                PlanPoint[] ring = [points[i] - dir * 1.2 - right * pierHalf, points[i] - dir * 1.2 + right * pierHalf, points[i] + dir * 1.2 + right * pierHalf, points[i] + dir * 1.2 - right * pierHalf];
                if (Polygons.SignedArea(ring) < 0)
                    Array.Reverse(ring);
                var pier = new Placed { GroundMean = height[i], Wall = concrete, Roof = concrete, Building = building };
                Walls(batch, ring, height[i] - 1, deck[i] - DeckThickness, pier, ctx);
            }
        }
    }

    /// <summary>Indices of a quad (s … s + 3) wound counter-clockwise when seen along −<paramref name="facing"/>.</summary>
    private static void AddQuadIndices(Batch batch, int s, Vector3 a, Vector3 b, Vector3 c, Vector3 facing)
    {
        bool ccw = Vector3.Dot(Vector3.Cross(b - a, c - a), facing) >= 0;
        if (ccw)
        {
            batch.Indices.Add(s);
            batch.Indices.Add(s + 1);
            batch.Indices.Add(s + 2);
            batch.Indices.Add(s);
            batch.Indices.Add(s + 2);
            batch.Indices.Add(s + 3);
        }
        else
        {
            batch.Indices.Add(s);
            batch.Indices.Add(s + 2);
            batch.Indices.Add(s + 1);
            batch.Indices.Add(s);
            batch.Indices.Add(s + 3);
            batch.Indices.Add(s + 2);
        }
    }
}
