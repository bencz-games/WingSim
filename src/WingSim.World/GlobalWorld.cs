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
/// <para>
/// Determinism (research 14 A0 §5): the finest <i>resident</i> tile depends on how far the background loading has
/// got, so by default the same flight can see a different ground on two runs. With <see cref="DeterministicPhysics"/>
/// the physics reads a surface chosen from the aircraft's state alone: the coarsest level (always resident) above
/// <see cref="RefineBelowHeight"/>, below it the finest tile that exists in the data up to <see cref="PhysicsLevel"/>,
/// loaded synchronously when it is not resident; the surface layer is read the same way. The renderer keeps drawing
/// the finest resident tiles. Heights are ellipsoidal; <see cref="Geoid"/> gives the physics mean sea level.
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

    /// <summary>
    /// The geoid of the terrain and airport data (W1's EGM2008 in the game; <see cref="ZeroGeoid"/> by default), for
    /// <see cref="GeoidUndulation"/>: the air above the aircraft is laid out above mean sea level.
    /// </summary>
    public IGeoid Geoid { get; set; } = ZeroGeoid.Instance;

    /// <summary>
    /// When true, ground queries do not depend on which tiles have streamed in (replay, determinism tests): see the
    /// class remarks. Costs a synchronous tile load whenever the aircraft enters a tile that is not resident.
    /// </summary>
    public bool DeterministicPhysics { get; set; }

    /// <summary>Finest terrain level the physics reads in <see cref="DeterministicPhysics"/> mode (clamped to the cache's levels).</summary>
    public int PhysicsLevel { get; set; } = int.MaxValue;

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
        var tile = DeterministicPhysics ? PhysicsTile(latDeg, lonDeg, geo.Height) : Terrain.Finest(latDeg, lonDeg);
        if (tile is null)
            return new GroundSample(geo.Height, 0, up, LandSurface);

        double h = tile.SampleSurface(latDeg, lonDeg, out var normal, out double depth);
        double above = geo.Height - h;
        if (!DeterministicPhysics && above < RefineBelowHeight && tile.Id.Level < Terrain.MaxLevel)
            RequestFiner(TileId.FromDegrees(tile.Id.Level + 1, latDeg, lonDeg));
        var surface = depth > WaterThreshold ? SurfaceType.Water : LandSurface;
        var surfaceLayer = Surface is not { } layers ? null
            : DeterministicPhysics ? layers.FinestBlocking(latDeg, lonDeg)
            : layers.Finest(latDeg, lonDeg, refine: above < RefineBelowHeight);
        if (surfaceLayer is { } layer)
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

    /// <inheritdoc/>
    public double GeoidUndulation(double latitude, double longitude) => Geoid.Undulation(latitude, longitude);

    /// <summary>
    /// The tile the physics reads in deterministic mode: the coarsest level when the point is
    /// <see cref="RefineBelowHeight"/> or more above it, else the finest level with data up to <see cref="PhysicsLevel"/>.
    /// Both depend only on the point and the data, never on what the background loaders have done.
    /// </summary>
    private TerrainTile? PhysicsTile(double latDeg, double lonDeg, double height)
    {
        var coarse = Terrain.LoadBlocking(TileId.FromDegrees(Terrain.MinLevel, latDeg, lonDeg));
        if (coarse is null || height - coarse.SampleSurface(latDeg, lonDeg, out _, out _) >= RefineBelowHeight)
            return coarse;
        return Terrain.FinestBlocking(latDeg, lonDeg, Math.Min(PhysicsLevel, Terrain.MaxLevel)) ?? coarse;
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
