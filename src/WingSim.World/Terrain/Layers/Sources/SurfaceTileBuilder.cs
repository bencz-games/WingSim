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
    Func<TileId, TerrainTile?>? terrain = null)
{
    /// <summary>Fine samples of the water mask per texel (per axis).</summary>
    private const int Supersample = 2;

    /// <summary>Margin of the water mask beyond the tile, in fine samples (≥ the encoded distance range).</summary>
    private const int Margin = 20;

    /// <summary>Relative brightness of light from texels of each class before normalisation (built-up = 1).</summary>
    private static readonly float[] LightWeight = [0.05f, 0.01f, 0.03f, 0.03f, 0.02f, 1f, 0.05f, 0f, 0f, 0.005f, 0f, 0f];

    public SurfaceTile? Build(TileId id, CancellationToken cancellation)
    {
        const int n = SurfaceTile.Size;
        const int fine = n * Supersample;
        const int width = fine + 2 * Margin;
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
                rgba[t + 1] = (byte)(best * SurfaceTile.ClassScale);
                rgba[t + 2] = (byte)(seaVotes * 2 >= Supersample * Supersample ? 255 : 0);
            }
        }

        if (lights is not null)
        {
            AddLights(id, rgba, cancellation);
            sources |= SurfaceSources.BlackMarble;
        }
        return new SurfaceTile(id, rgba, sources);
    }

    /// <summary>
    /// Light channel: radiance at each texel, redistributed within each light pixel by class weights
    /// (<see cref="LightWeight"/>) normalised by their local mean over the pixel's footprint.
    /// </summary>
    private void AddLights(TileId id, byte[] rgba, CancellationToken cancellation)
    {
        const int n = SurfaceTile.Size;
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
                int landClass = Math.Min(LandClasses.Count - 1, (rgba[(j * n + i) * 4 + 1] + SurfaceTile.ClassScale / 2) / SurfaceTile.ClassScale);
                weight[j * n + i] = rgba[(j * n + i) * 4] >= 128 ? 0 : LightWeight[landClass];
            }
        });
        // Footprint of a 15″ light pixel in texels: below one texel nothing is redistributed.
        int radius = (int)Math.Round(15.0 / 3600 / texelDeg / 2);
        var mean = radius >= 1 ? BoxMean(weight, n, radius) : null;
        for (int k = 0; k < n * n; k++)
        {
            double value = radiance[k];
            if (mean is not null)
                value = mean[k] > 1e-4f ? value * weight[k] / mean[k] : 0;
            rgba[k * 4 + 3] = SurfaceTile.EncodeLight(value);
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
