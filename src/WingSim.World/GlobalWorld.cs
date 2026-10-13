using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Physics.Contact;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;

namespace WingSim.World;

/// <summary>
/// The ground of the whole planet for the physics: airport surfaces (<see cref="IAirportSurfaces"/>) where
/// they exist, otherwise the streamed terrain (<see cref="TerrainTileCache"/>) — the same tiles, flattening and
/// triangles the renderer draws, so the wheels roll on what is on screen.
/// <para>
/// A query always has an answer: the finest resident tile is used and the next finer one is requested
/// when the point is near the ground, so landing gear never meets a hole while tiles stream in; with no
/// tile at all (nothing loaded yet) the ground is the ellipsoid. Water is reported as
/// <see cref="SurfaceType.Water"/>: the ocean of the tiles' bathymetry layer, and, where the surface layer of
/// workstream W2 exists (<see cref="Surface"/>), its coastline and inland water (lakes, rivers) with the land
/// class deciding the surface type elsewhere.
/// </para>
/// </summary>
public sealed class GlobalWorld : IGroundProvider
{
    /// <summary>Below this height above the terrain, queries pull in finer tiles for the physics, m.</summary>
    public const double RefineBelowHeight = 3000;

    private TileId _lastRequested = new(-1, 0, 0);

    public GlobalWorld(TerrainTileCache terrain, IAirportSurfaces? airports = null)
    {
        Terrain = terrain;
        Airports = airports;
    }

    public TerrainTileCache Terrain { get; }

    /// <summary>Surface layer (water, land class) of workstream W2, or null when none is available.</summary>
    public SurfaceTileCache? Surface { get; set; }

    /// <summary>Paved surfaces that take precedence over the terrain (airports), or null.</summary>
    public IAirportSurfaces? Airports { get; set; }

    /// <summary>Surface type of terrain that is not water (until land cover arrives with workstream W2).</summary>
    public SurfaceType LandSurface { get; set; } = SurfaceType.Grass;

    /// <summary>Water depth above which the terrain counts as water, m.</summary>
    public double WaterThreshold { get; set; } = 0.25;

    public GroundSample Query(Vec3d pointEcef)
    {
        var geo = Wgs84.EcefToGeodetic(pointEcef);
        var up = Wgs84.UpEcef(geo.Latitude, geo.Longitude);
        if (Airports is { } airports
            && airports.TryGetSurface(geo.Latitude, geo.Longitude, out double paved, out int surfaceType, out int rwycc, out double contaminantDepth))
            return new GroundSample(geo.Height - paved, paved, up, (SurfaceType)surfaceType, rwycc, contaminantDepth);

        double latDeg = geo.Latitude * MathUtil.RadToDeg, lonDeg = geo.Longitude * MathUtil.RadToDeg;
        var tile = Terrain.Finest(latDeg, lonDeg);
        if (tile is null)
            return new GroundSample(geo.Height, 0, up, LandSurface);

        double h = tile.SampleSurface(latDeg, lonDeg, out var normal, out double depth);
        double above = geo.Height - h;
        if (above < RefineBelowHeight && tile.Id.Level < Terrain.MaxLevel)
            RequestFiner(TileId.FromDegrees(tile.Id.Level + 1, latDeg, lonDeg));
        var surface = depth > WaterThreshold ? SurfaceType.Water : LandSurface;
        if (Surface?.Finest(latDeg, lonDeg, refine: above < RefineBelowHeight) is { } layer)
        {
            // The surface layer's shoreline is ~20 m sharp where the elevation tile's water cells are 38 m or coarser.
            if (layer.WaterDistance(latDeg, lonDeg) > 0)
                surface = SurfaceType.Water;
            else if (layer.ClassAt(latDeg, lonDeg) is var landClass && landClass != LandClass.None)
                surface = LandClasses.ToSurfaceType(landClass);
        }
        // Contact models compress along the normal: perpendicular distance to the triangle's plane.
        return new GroundSample(above * Vec3d.Dot(normal, up), h, normal, surface);
    }

    /// <summary>Terrain height (m, ellipsoidal) at a point from the finest resident tile, airports included; null when nothing is loaded there.</summary>
    public double? HeightAt(double latitudeRad, double longitudeRad)
    {
        if (Airports is { } airports && airports.TryGetSurface(latitudeRad, longitudeRad, out double paved, out _))
            return paved;
        double latDeg = latitudeRad * MathUtil.RadToDeg, lonDeg = longitudeRad * MathUtil.RadToDeg;
        return Terrain.Finest(latDeg, lonDeg)?.SampleSurface(latDeg, lonDeg, out _, out _);
    }

    private void RequestFiner(TileId id)
    {
        if (id == _lastRequested && !Terrain.IsResident(id))
        {
            // Renew the request now and then so it does not go stale while the aircraft stays here.
            if ((Terrain.Frame & 15) != 0)
                return;
        }
        _lastRequested = id;
        Terrain.Request(id, -1); // ahead of everything the renderer wants
    }
}
