namespace WingSim.World.Terrain.Layers.Sources;

/// <summary>
/// Builds a <see cref="SurfaceTile"/> from the open datasets (docs/WORLD_DATA.md §8.4):
/// <list type="bullet">
/// <item>Land class: ESA WorldCover, the majority of four samples per texel.</item>
/// <item>Water: WorldCover's permanent water (lakes, rivers, the near-shore sea) united with the OSM ocean
/// polygons (the coastline), rasterised at twice the texel resolution with a margin, then an exact signed
/// distance transform, so the shore is placed between texels with sub-texel accuracy and continues across
/// tile edges. Without OSM data (offline) the elevation tile's bathymetry marks the sea.</item>
/// <item>Sea: inside the OSM ocean (or bathymetry) — open-sea waves and bathymetric colour; other water is
/// inland (calm, fetch-limited).</item>
/// <item>Night lights: Black Marble radiance (≈ 460 m) redistributed onto the built-up texels of each light
/// pixel, conserving its mean radiance: lights shine from streets and buildings, not from fields and lakes.</item>
/// </list>
/// </summary>
public sealed class SurfaceTileBuilder(WorldCoverDataset worldCover, OsmWaterPolygons? ocean, BlackMarbleDataset? lights,
    Func<TileId, TerrainTile?>? terrain = null, IRoadSource? roads = null)
{
    /// <summary>Coarsest texel that carries streets, m (levels 10–11: 38 and 19 m; the street pattern fades out beyond ~20 m pixels).</summary>
    public const double StreetTexelMetres = 40;

    /// <summary>Distance from a road beyond which a texel is "no streets here" (its light stays an area mean), texels.</summary>
    private const double StreetReach = 7.5;

    /// <summary>Fine samples of the water mask per texel (per axis).</summary>
    private const int Supersample = 2;

    /// <summary>Margin of the water mask beyond the tile, in fine samples (≥ the encoded distance range).</summary>
    private const int Margin = 20;

    /// <summary>Relative brightness of light from texels of each class before normalisation (built-up = 1).</summary>
    private static readonly float[] LightWeight = [0.05f, 0.01f, 0.03f, 0.03f, 0.02f, 1f, 0.05f, 0f, 0f, 0.005f, 0f, 0f];

    public SurfaceTile? Build(TileId id, CancellationToken cancellation)
    {
        int n = SurfaceTile.SizeFor(id.Level);
        int fine = n * Supersample;
        int width = fine + 2 * Margin;
        double step = id.Span / fine;
        double west = id.West - Margin * step, north = id.North + Margin * step;
        double east = id.East + Margin * step, south = id.South - Margin * step;

        // WorldCover codes on the fine grid (nearest pixel of an overview at most as coarse as the sample).
        var codes = new byte[width * width];
        bool anyCover = false;
        Parallel.For(0, width, new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = 4 }, j =>
        {
            double lat = north - (j + 0.5) * step;
            bool rowAny = false;
            for (int i = 0; i < width; i++)
            {
                double lon = west + (i + 0.5) * step;
                int code = worldCover.Code(lat, lon, step, cancellation);
                // Coarse samples (> 60 m) are areas, not points: water only where most of a 3 × 3 pattern inside
                // the sample is water, so a river a pixel wide does not flood a 300 m cell. Above 200 m (levels
                // ≤ 6, the global base) the sample already reads an overview as coarse as itself, which is that
                // area's verdict: the pattern would read the same pixels nine times (and the finer overviews
                // would cost ~4 GB of downloads worldwide for a detail those texels cannot show).
                double sampleMetres = step * TileId.MetresPerDegree;
                if (sampleMetres > 60 && sampleMetres <= 200)
                {
                    int wet = 0;
                    for (int b = -1; b <= 1; b++)
                    {
                        for (int a = -1; a <= 1; a++)
                            wet += worldCover.Code(lat + b * step / 3, lon + a * step / 3, step / 3, cancellation) == 80 ? 1 : 0;
                    }
                    if (code == 80 && wet < 5)
                        code = 30; // grassland stands in for the land around a thin channel
                    else if (code != 80 && wet >= 5)
                        code = 80;
                }
                codes[j * width + i] = (byte)code;
                rowAny |= code != 0;
            }
            if (rowAny)
                anyCover = true;
        });

        // Sea from the OSM ocean, or from the bathymetry of the finest elevation tile available.
        var sea = new bool[width * width];
        var sources = anyCover ? SurfaceSources.WorldCover : SurfaceSources.None;
        bool haveOcean = ocean is not null && ocean.Rasterise(west, south, east, north, width, width, sea);
        if (ocean is not null)
            sources |= SurfaceSources.OsmWater; // no polygon touching the tile is an answer too: no sea here
        else if (terrain?.Invoke(id) is { WaterDepth: { } depth } tile)
        {
            sources |= SurfaceSources.Bathymetry;
            for (int j = 0; j < width; j++)
            {
                for (int i = 0; i < width; i++)
                {
                    var (col, row) = tile.Id.SampleCoordinates(north - (j + 0.5) * step, west + (i + 0.5) * step);
                    int c = Math.Clamp((int)Math.Round(col), -1, TerrainGrid.Samples), r = Math.Clamp((int)Math.Round(row), -1, TerrainGrid.Samples);
                    sea[j * width + i] = depth[TerrainGrid.Index(c, r)] > 0.25f;
                }
            }
            haveOcean = true;
        }
        if (!anyCover && !haveOcean)
            return null;

        var water = new bool[width * width];
        for (int k = 0; k < water.Length; k++)
            water[k] = codes[k] == 80 || sea[k];
        var distance = DistanceTransform.SignedDistance(water, width, width);

        var rgba = new byte[n * n * 4];
        Span<int> votes = stackalloc int[LandClasses.Count];
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                float d = 0;
                int seaVotes = 0;
                votes.Clear();
                for (int b = 0; b < Supersample; b++)
                {
                    for (int a = 0; a < Supersample; a++)
                    {
                        int k = (Margin + j * Supersample + b) * width + Margin + i * Supersample + a;
                        d += distance[k];
                        seaVotes += sea[k] ? 1 : 0;
                        votes[(int)LandClasses.FromWorldCover(codes[k])]++;
                    }
                }
                int best = 0;
                for (int c = 1; c < votes.Length; c++)
                {
                    if (votes[c] > votes[best] || (best == 0 && votes[c] > 0 && votes[c] == votes[best]))
                        best = c;
                }
                int t = (j * n + i) * 4;
                rgba[t] = SurfaceTile.EncodeWater(d / (Supersample * Supersample) / Supersample);
                rgba[t + 1] = SurfaceTile.EncodeClass((LandClass)best, seaVotes * 2 >= Supersample * Supersample);
                rgba[t + 2] = SurfaceTile.NoRoads;
            }
        }

        bool streets = roads is not null && id.Span / n * TileId.MetresPerDegree <= StreetTexelMetres
                       && AddStreets(id, rgba, roads.Roads(south, west, north, east), cancellation);
        if (lights is not null)
        {
            AddLights(id, rgba, streets, cancellation);
            sources |= SurfaceSources.BlackMarble;
        }
        return new SurfaceTile(id, rgba, sources);
    }

    /// <summary>
    /// Street channel: the signed distance from each texel centre to the nearest lit road surface (negative on the
    /// road), exact within a band around the roads from the centrelines and widths; <see cref="SurfaceTile.NoRoads"/>
    /// beyond <see cref="StreetReach"/> texels of any road. False when no road touches the tile.
    /// </summary>
    private static bool AddStreets(TileId id, byte[] rgba, IReadOnlyList<RoadLine> lines, CancellationToken cancellation)
    {
        int n = (int)Math.Sqrt(rgba.Length / 4);
        double texelDeg = id.Span / n;
        double cos = Math.Cos((id.North - id.Span / 2) * Math.PI / 180);
        double texelM = texelDeg * TileId.MetresPerDegree;
        double band = (StreetReach + 1) * texelM;
        // Texel centres as metres east and south of the tile's north-west corner.
        var distance = new float[n * n];
        Array.Fill(distance, float.MaxValue);
        bool any = false;
        foreach (var road in lines)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!road.Lit || road.Points.Length < 2)
                continue;
            double half = road.Width / 2;
            for (int s = 0; s + 1 < road.Points.Length; s++)
            {
                double ax = (road.Points[s].Lon - id.West) * TileId.MetresPerDegree * cos, ay = (id.North - road.Points[s].Lat) * TileId.MetresPerDegree;
                double bx = (road.Points[s + 1].Lon - id.West) * TileId.MetresPerDegree * cos, by = (id.North - road.Points[s + 1].Lat) * TileId.MetresPerDegree;
                double reach = half + band;
                int i0 = Math.Max(0, (int)Math.Floor((Math.Min(ax, bx) - reach) / texelM)), i1 = Math.Min(n - 1, (int)Math.Ceiling((Math.Max(ax, bx) + reach) / texelM));
                int j0 = Math.Max(0, (int)Math.Floor((Math.Min(ay, by) - reach) / texelM)), j1 = Math.Min(n - 1, (int)Math.Ceiling((Math.Max(ay, by) + reach) / texelM));
                if (i0 > i1 || j0 > j1)
                    continue;
                any = true;
                double dx = bx - ax, dy = by - ay, length2 = Math.Max(dx * dx + dy * dy, 1e-9);
                for (int j = j0; j <= j1; j++)
                {
                    double py = (j + 0.5) * texelM;
                    for (int i = i0; i <= i1; i++)
                    {
                        double px = (i + 0.5) * texelM;
                        double t = Math.Clamp(((px - ax) * dx + (py - ay) * dy) / length2, 0, 1);
                        double ex = px - (ax + t * dx), ey = py - (ay + t * dy);
                        float d = (float)(Math.Sqrt(ex * ex + ey * ey) - half);
                        int k = j * n + i;
                        if (d < distance[k])
                            distance[k] = d;
                    }
                }
            }
        }
        if (!any)
            return false;
        for (int k = 0; k < n * n; k++)
        {
            double texels = distance[k] / texelM;
            rgba[k * 4 + 2] = texels > StreetReach ? SurfaceTile.NoRoads : SurfaceTile.EncodeRoad(texels);
        }
        return true;
    }

    /// <summary>
    /// Light channel: radiance at each texel, redistributed within each light pixel by class weights
    /// (<see cref="LightWeight"/>) normalised by their local mean over the pixel's footprint. With streets the
    /// weights also scale with each texel's road coverage (the light comes from the lit roads), and the channel
    /// stores the radiance of the road surface (mean / coverage), dilated one texel so bilinear filtering does not
    /// dim roads that run near texel edges.
    /// </summary>
    private void AddLights(TileId id, byte[] rgba, bool streets, CancellationToken cancellation)
    {
        int n = (int)Math.Sqrt(rgba.Length / 4);
        double texelDeg = id.Span / n;
        var radiance = new float[n * n];
        var weight = new float[n * n];
        // Texels wider than a light pixel (levels ≤ 6) average the pixels under them, so a coarse tile carries the
        // same total light as the fine ones (the night-light field and distant terrain read these levels).
        int taps = Math.Clamp((int)Math.Ceiling(texelDeg / (15.0 / 3600)), 1, 8);
        Parallel.For(0, n, new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = 4 }, j =>
        {
            double lat = id.North - (j + 0.5) * texelDeg;
            for (int i = 0; i < n; i++)
            {
                double lon = id.West + (i + 0.5) * texelDeg, sum = 0;
                for (int b = 0; b < taps; b++)
                {
                    for (int a = 0; a < taps; a++)
                        sum += lights!.Radiance(lat + ((b + 0.5) / taps - 0.5) * texelDeg, lon + ((a + 0.5) / taps - 0.5) * texelDeg, cancellation);
                }
                radiance[j * n + i] = (float)(sum / (taps * taps));
                int k = (j * n + i) * 4;
                int landClass = Math.Min(LandClasses.Count - 1, rgba[k + 1] / SurfaceTile.ClassScale);
                // With streets, texels far from every mapped road keep light only where they are built up (unmapped
                // streets): elsewhere — forest, grass — the shader would draw a uniform glow that steps against
                // the dark ground beside the roads, and the VIIRS light there is its bloom anyway.
                float coverage = streets && rgba[k + 2] == SurfaceTile.NoRoads
                    ? (landClass == (int)LandClass.BuiltUp ? 1f : 0f)
                    : (float)SurfaceTile.RoadCoverage(rgba[k + 2]);
                weight[j * n + i] = rgba[k] >= 128 ? 0 : LightWeight[landClass] * coverage;
            }
        });
        // Redistribution box: three 15″ light pixels wide (~1.4 km). The VIIRS composite blooms ~1 km past a city's
        // edge (its ~750 m footprint, then the compositing), so a box of one light pixel left that glow on forested
        // hills next to the city (Rio's Tijuca and Urca hills as bright as the plain): a wider box hands it to
        // the built-up texels it came from. Below one texel nothing is redistributed.
        int radius = (int)Math.Round(1.5 * 15.0 / 3600 / texelDeg);
        var mean = radius >= 1 ? BoxMean(weight, n, radius) : null;
        var surface = streets ? new float[n * n] : null;
        for (int k = 0; k < n * n; k++)
        {
            double value = radiance[k];
            if (mean is not null)
                value = mean[k] > 1e-4f ? value * weight[k] / mean[k] : 0;
            if (surface is not null)
            {
                double coverage = SurfaceTile.RoadCoverage(rgba[k * 4 + 2]);
                surface[k] = (float)(coverage > 0.02 ? value / coverage : 0);
            }
            else
            {
                rgba[k * 4 + 3] = SurfaceTile.EncodeLight(value);
            }
        }
        if (surface is null)
            return;
        // Off-road texels next to a road take its surface radiance (their coverage is 0, so they add no light).
        for (int j = 0; j < n; j++)
        {
            for (int i = 0; i < n; i++)
            {
                int k = j * n + i;
                float value = surface[k];
                if (value == 0 && rgba[k * 4 + 2] != SurfaceTile.NoRoads)
                {
                    for (int b = Math.Max(0, j - 1); b <= Math.Min(n - 1, j + 1); b++)
                        for (int a = Math.Max(0, i - 1); a <= Math.Min(n - 1, i + 1); a++)
                            value = Math.Max(value, SurfaceTile.RoadCoverage(rgba[(b * n + a) * 4 + 2]) > 0.02 ? surface[b * n + a] : 0);
                }
                rgba[k * 4 + 3] = SurfaceTile.EncodeLight(value);
            }
        }
    }

    /// <summary>Mean over a (2r + 1)² box (clamped at the edges), separable running sums.</summary>
    public static float[] BoxMean(float[] values, int n, int radius)
    {
        ArgumentNullException.ThrowIfNull(values);
        var rows = new float[n * n];
        for (int j = 0; j < n; j++)
        {
            double sum = 0;
            int count = 0;
            for (int i = -radius; i < n + radius; i++)
            {
                int add = i + radius, remove = i - radius - 1;
                if (add < n && add >= 0) { sum += values[j * n + add]; count++; }
                if (remove >= 0 && remove < n) { sum -= values[j * n + remove]; count--; }
                if (i >= 0 && i < n)
                    rows[j * n + i] = (float)(sum / Math.Max(count, 1));
            }
        }
        var output = new float[n * n];
        for (int i = 0; i < n; i++)
        {
            double sum = 0;
            int count = 0;
            for (int j = -radius; j < n + radius; j++)
            {
                int add = j + radius, remove = j - radius - 1;
                if (add < n && add >= 0) { sum += rows[add * n + i]; count++; }
                if (remove >= 0 && remove < n) { sum -= rows[remove * n + i]; count--; }
                if (j >= 0 && j < n)
                    output[j * n + i] = (float)(sum / Math.Max(count, 1));
            }
        }
        return output;
    }
}
