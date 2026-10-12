using System.Diagnostics;
using System.Globalization;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;
using WingSim.World.Terrain.Layers.Sources;
using WingSim.World.Terrain.Sources;

namespace WingSim.WorldGen;

public static partial class Program
{
    /// <summary>
    /// <c>surface</c>: the surface layer (land class, water, sea, streets, night lights) over a region, every level
    /// (whole tiles, like the imagery). <c>--pbf EXTRACT.osm.pbf</c> (repeatable) adds the OSM streets the night
    /// lights shine from at levels 10–11.
    /// </summary>
    private static int Surface(Options o)
    {
        var region = o.Region ?? throw new ArgumentException("surface needs --region S,W,N,E.");
        int minLevel = o.LevelsGiven ? o.MinLevel : 6, maxLevel = o.LevelsGiven ? o.MaxLevel : 11;
        var cache = new RasterBlockCache(2L << 30);
        var timer = Stopwatch.StartNew();
        var ocean = OsmWaterPolygons.Open(o.DataDirectory, o.Offline, Console.WriteLine);
        Console.WriteLine(ocean is null ? "OSM water polygons: unavailable (offline); the sea comes from the bathymetry."
            : $"OSM water polygons: {ocean.PolygonCount} pieces ({timer.Elapsed.TotalSeconds:0} s)");
        var store = o.CreateStore();
        // Streets for the night lights (levels 10–11) from OSM extracts, when given.
        var roads = o.Pbf.Count > 0 && maxLevel >= 10 ? new OsmRoadSource(o.Pbf, region, o.Threads) : null;
        var builder = new SurfaceTileBuilder(
            new WorldCoverDataset(o.DataDirectory, o.Offline, cache), ocean,
            new BlackMarbleDataset(o.DataDirectory, o.Offline, cache),
            ocean is null ? id => store.Load(id, CancellationToken.None) : null, roads);
        long bytes = 0;
        int written = 0, failed = 0;
        for (int level = minLevel; level <= maxLevel; level++)
        {
            var levelTimer = Stopwatch.StartNew();
            var ids = TilesIn(region, level).ToList();
            int levelWritten = 0;
            Parallel.ForEach(ids, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.Threads / 2) }, id =>
            {
                string path = TerrainLayers.SurfacePath(o.DataDirectory, id);
                if (!o.Force && File.Exists(path))
                    return;
                try
                {
                    var tile = builder.Build(id, CancellationToken.None);
                    if (tile is null)
                        return;
                    var file = SurfaceTileCodec.Encode(tile);
                    TerrainLayers.WriteAtomic(path, file);
                    Interlocked.Add(ref bytes, file.Length);
                    Interlocked.Increment(ref written);
                    Interlocked.Increment(ref levelWritten);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or NotSupportedException)
                {
                    Interlocked.Increment(ref failed);
                    Console.Error.WriteLine($"  {id}: {e.Message}");
                }
            });
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  level {level,2}: {levelWritten,4}/{ids.Count,4} tiles  {TileId.SpanDegrees(level) / SurfaceTile.SizeFor(level) * TileId.MetresPerDegree,6:0.0} m texels  {levelTimer.Elapsed.TotalSeconds,6:0} s"));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Surface: {written} tiles, {bytes / 1048576.0:0.0} MB ({(written > 0 ? bytes / written / 1024.0 : 0):0} KB/tile), {failed} failed, {timer.Elapsed.TotalMinutes:0.0} min."));
        return failed == 0 ? 0 : 1;
    }
}
