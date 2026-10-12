using WingSim.World.Terrain;

namespace WingSim.World.City;

/// <summary>The tallest building found by <see cref="CityObstacles.Tallest"/>.</summary>
/// <param name="Latitude">Footprint centre, degrees.</param>
/// <param name="Longitude">Footprint centre, degrees.</param>
/// <param name="HeightAboveGround">Top above its ground, m.</param>
/// <param name="TopEllipsoidal">Top above the WGS-84 ellipsoid, m (the ground from the finest resident terrain tile; NaN without terrain).</param>
/// <param name="OsmId">OSM id (way &gt; 0, relation &lt; 0, 0 synthetic).</param>
public readonly record struct CityObstacle(double Latitude, double Longitude, double HeightAboveGround, double TopEllipsoidal, long OsmId);

/// <summary>
/// Buildings as obstacles for the radio altimeter and terrain awareness (no collision): the tallest building top in an
/// area, from the city tiles resident in the <see cref="CityTileCache"/> (the renderer keeps those around the camera
/// loaded; a query elsewhere first <see cref="CityTileCache.Request"/>s them). Allocation-free; main thread or any
/// thread (tiles are immutable).
/// </summary>
public sealed class CityObstacles(CityTileCache cities, TerrainTileCache? terrain)
{
    /// <summary>
    /// The building with the highest top (ellipsoidal, or above ground without terrain) whose footprint box overlaps the
    /// circle of <paramref name="radius"/> metres around (<paramref name="latitude"/>, <paramref name="longitude"/>);
    /// null when no resident tile has one. <paramref name="request"/> also asks the cache for missing tiles.
    /// </summary>
    public CityObstacle? Tallest(double latitude, double longitude, double radius, bool request = false)
    {
        double dLat = radius / TileId.MetresPerDegree;
        double dLon = dLat / Math.Max(0.01, Math.Cos(latitude * Math.PI / 180));
        double s = latitude - dLat, n = latitude + dLat, w = longitude - dLon, e = longitude + dLon;
        var nw = TileId.FromDegrees(CityTiles.Level, n, w);
        var se = TileId.FromDegrees(CityTiles.Level, s, e);
        CityObstacle? best = null;
        double bestTop = double.MinValue;
        // Buildings are filed by centroid: look one tile beyond the box for footprints reaching into it.
        for (int y = nw.Y - 1; y <= se.Y + 1; y++)
        {
            for (int x = nw.X - 1; x <= se.X + 1; x++)
            {
                var id = new TileId(CityTiles.Level, x, y);
                if (!id.IsValid)
                    continue;
                var tile = cities.TryGet(id);
                if (tile is null)
                {
                    if (request)
                        cities.Request(id, 0);
                    continue;
                }
                var bounds = tile.Bounds;
                var buildings = tile.Buildings;
                for (int b = 0; b < buildings.Length; b++)
                {
                    var (bs, bw, bn, be) = bounds[b];
                    if (bn < s || bs > n || be < w || bw > e)
                        continue;
                    // Nearest point of the footprint box to the centre, in metres.
                    double cy = (Math.Clamp(latitude, bs, bn) - latitude) * TileId.MetresPerDegree;
                    double cx = (Math.Clamp(longitude, bw, be) - longitude) * TileId.MetresPerDegree * Math.Cos(latitude * Math.PI / 180);
                    if (cx * cx + cy * cy > radius * radius)
                        continue;
                    double lat = 0.5 * (bs + bn), lon = 0.5 * (bw + be);
                    double ground = terrain?.Finest(lat, lon)?.SampleSurface(lat, lon, out _, out _) ?? double.NaN;
                    double h = buildings[b].Height;
                    double top = double.IsNaN(ground) ? h : ground + h;
                    if (top > bestTop)
                    {
                        bestTop = top;
                        best = new CityObstacle(lat, lon, h, double.IsNaN(ground) ? double.NaN : top, buildings[b].OsmId);
                    }
                }
            }
        }
        return best;
    }
}
