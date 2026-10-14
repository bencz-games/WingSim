using System.Globalization;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Airport;
using WingSim.Engine.Graphics.City;
using WingSim.Engine.Graphics.Terrain;
using WingSim.Physics.Contact;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.City;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;
using WingSim.World.Terrain.Sources;

namespace WingSim.Game;

/// <summary>
/// The world of a session: the terrain (workstream W1) and the airports (workstream W3), for
/// <c>--terrain real</c> (the streamed globe, default) or <c>--terrain flat</c> (the ellipsoid raised to
/// the airports' elevations, for tests and offline use).
/// <list type="bullet">
/// <item>The world is built for the airport the flight-setup menu picked from the catalog
/// (<see cref="IAirportCatalog"/>, W3's OurAirports database); its airport session (<see cref="AirportSession"/>)
/// loads it with its OSM layout and streams the other airports around the aircraft. Repositioning to another
/// airport builds a new world.</item>
/// <item>Real terrain: the tile cache flattens itself with the loaded airports (<see cref="AirportSet"/> is
/// its <see cref="ITerrainFlattening"/>), and reloads the tiles under an airport whenever one is loaded or
/// unloaded (<see cref="AirportSet.Changed"/>); the physics rolls on <see cref="GlobalWorld"/> with the
/// airports' surfaces taking precedence. MSL elevations become ellipsoidal through W1's EGM2008 geoid, the
/// same one the DEM tiles use.</item>
/// <item>Flat: <see cref="AirportWorld"/> (level ground at the nearest airport's elevation, flattened).</item>
/// </list>
/// <para>
/// Re-anchoring: the render frame (ENU of an anchor) stays on the start airport while the aircraft is within
/// <see cref="AirportAnchorRadius"/> of it; elsewhere it follows the aircraft, moving whenever it drifts
/// <see cref="ReanchorDistance"/> away, so render "up" never leans more than ~0.2° from the local vertical
/// that the sky, haze and cloud layers assume. Every airport draws through its own plan → render matrix,
/// recomputed after a move (<see cref="AirportScenery.Replace"/>).
/// </para>
/// </summary>
public sealed class GameWorld : IDisposable
{
    public const double AirportAnchorRadius = 25_000, ReanchorDistance = 20_000;

    private GlobeTerrainRenderer? _globe;
    private TerrainRenderer? _flat;
    private TerrainLayerTextures? _layers;
    private CityRenderer? _city;

    private GameWorld(bool real, AirportSession airports, IGroundProvider ground, TerrainTileCache? terrain, IGeoid geoid)
    {
        IsReal = real;
        Airports = airports;
        Ground = ground;
        Terrain = terrain;
        Geoid = geoid;
    }

    public bool IsReal { get; }

    /// <summary>World data directory (real terrain), or null.</summary>
    public string? DataDirectory { get; private init; }

    /// <summary>The W2 layers (imagery, land cover, water, night lights) on the globe, or null.</summary>
    public TerrainLayerTextures? Layers => _layers;

    /// <summary>
    /// W2: upward artificial luminance of the ground around the camera (cd/m², lights on) for the night skyglow,
    /// re-centred every frame by the game; null in the flat world or with the layers off.
    /// </summary>
    public NightLightField? NightLights { get; private init; }

    /// <summary>City tiles (OSM buildings and bridges baked by <c>worldgen city</c>) around the camera; null in the flat world.</summary>
    public CityTileCache? CityTiles { get; private init; }

    /// <summary>Buildings as obstacles (tallest top in an area) for the radio altimeter and terrain awareness; null in the flat world.</summary>
    public CityObstacles? Obstacles { get; private init; }

    /// <summary>The 3D city renderer, or null (flat world, or before <see cref="CreateRenderers"/>).</summary>
    public CityRenderer? City => _city;

    /// <summary>The airports of the session (database, streaming, start position).</summary>
    public AirportSession Airports { get; }

    public AirportLayout Layout => Airports.StartAirport.Layout;

    /// <summary>Elevation of the start airport above the WGS-84 ellipsoid, m (the height of its pavement in render and physics space).</summary>
    public double FieldElevation => Layout.FieldElevation;

    /// <summary>
    /// The geoid every MSL height of this world went through (W1's EGM2008 on real terrain; zero on the flat world,
    /// where MSL and ellipsoid coincide). The physics reads it through <see cref="IGroundProvider.GeoidUndulation"/>.
    /// </summary>
    public IGeoid Geoid { get; }

    /// <summary>
    /// Elevation of the start airport above mean sea level, m: the station elevation of the weather, which is laid
    /// out above MSL like the physics' air (research 14 A0, backlog 08 §10).
    /// </summary>
    public double FieldElevationMsl => FieldElevation - GeoidUndulation(AirportReference.Latitude, AirportReference.Longitude);

    /// <summary>Geoid undulation N at a point (rad), m: MSL height = ellipsoidal height − N.</summary>
    public double GeoidUndulation(double latitude, double longitude) => Geoid.Undulation(latitude, longitude);

    public GeodeticPosition AirportReference => Layout.Reference;

    /// <summary>What the physics stands on: <see cref="GlobalWorld"/> (real) or <see cref="AirportWorld"/> (flat).</summary>
    public IGroundProvider Ground { get; }

    public TerrainTileCache? Terrain { get; }
    public GlobeTerrainRenderer? Globe => _globe;

    /// <summary>
    /// Builds the world of <paramref name="airport"/> (its catalog runways are used only without the database);
    /// <paramref name="preloadAt"/> are extra places whose tiles load before the first frame. Blocks while the
    /// airport and the terrain around it load: call it from a worker thread where the UI must stay live.
    /// </summary>
    public static GameWorld Create(CommandLineOptions options, AirportServices? services, AirportInfo airport,
        IReadOnlyList<RunwayEndInfo> runwayEnds, IReadOnlyList<GeodeticPosition> preloadAt, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(airport);
        ArgumentNullException.ThrowIfNull(preloadAt);
        if (!options.RealTerrain)
        {
            var flatAirports = AirportSession.Create(services, airport, runwayEnds, options, ZeroGeoid.Instance, log);
            _ = flatAirports.StartAirportData;
            return new GameWorld(false, flatAirports, flatAirports.World, null, ZeroGeoid.Instance);
        }

        var settings = new TerrainSettings
        {
            DataDirectory = options.WorldData ?? TerrainSettings.DefaultDataDirectory(),
            Offline = options.Offline,
        };
        log($"Terrain data: {settings.DataDirectory}{(settings.Offline ? " (offline)" : "")}");
        var builder = settings.Offline ? null : new TerrainTileBuilder(settings.DataDirectory);
        var cache = new TerrainTileCache(new TerrainTileStore(settings.DataDirectory, builder), settings, log: log);
        var geoid = OpenGeoid(settings);

        var airports = AirportSession.Create(services, airport, runwayEnds, options, geoid, log);
        var set = airports.World.Airports;
        cache.Flattening = set; // the cache is still empty: nothing to reload yet
        set.Changed += airport =>
        {
            var (s, w, n, e) = airport.BoundsDegrees;
            cache.InvalidateRegion(s, w, n, e);
        };
        var start = airports.StartAirport;
        log(string.Create(CultureInfo.InvariantCulture,
            $"Airport: {start.Code}, field elevation {start.Layout.FieldElevation:0.0} m (WGS-84, EGM2008 N = {geoid.Undulation(start.Layout.Reference.Latitude, start.Layout.Reference.Longitude):0.00} m)"));
        cache.PreloadBlocking(start.Layout.Reference.LatitudeDegrees, start.Layout.Reference.LongitudeDegrees, settings.MaxLevel);
        foreach (var place in preloadAt)
            cache.PreloadBlocking(place.LatitudeDegrees, place.LongitudeDegrees, settings.MaxLevel);
        _ = airports.StartAirportData; // meshes on this (loader) thread; the main thread only uploads them
        // W2: water and land class under the wheels from the surface layer, where it is baked.
        var surfaceLayer = options.TerrainLayers ? new SurfaceTileCache(settings.DataDirectory, settings.MinLevel, settings.MaxLevel) : null;
        var cities = new CityTileCache(new CityTileStore(settings.DataDirectory), log: log);
        return new GameWorld(true, airports, new GlobalWorld(cache, set) { Surface = surfaceLayer, Geoid = geoid }, cache, geoid)
        {
            DataDirectory = settings.DataDirectory,
            NightLights = surfaceLayer is null ? null : new NightLightField(surfaceLayer),
            CityTiles = cities,
            Obstacles = new CityObstacles(cities, cache),
        };
    }

    private static readonly Lock GeoidGate = new();
    private static (string Directory, IGeoid Geoid)? _geoid;

    /// <summary>W1's EGM2008 grid, read once per data directory (every reposition builds a new world).</summary>
    private static IGeoid OpenGeoid(TerrainSettings settings)
    {
        lock (GeoidGate)
        {
            if (_geoid is not { } g || g.Directory != settings.DataDirectory)
                _geoid = g = (settings.DataDirectory, Egm2008Geoid.Open(settings.DataDirectory, settings.Offline));
            return g.Geoid;
        }
    }

    /// <summary>Loads the terrain under a position (levels ≤ 10, ≈ 100 m posts) for ground queries away from the airport.</summary>
    public void EnsureTerrain(GeodeticPosition position) =>
        Terrain?.PreloadBlocking(position.LatitudeDegrees, position.LongitudeDegrees, 10);

    /// <summary>Creates the terrain renderer for the mode (flat: the polar grid; real: the globe, with the W2 layers unless disabled).</summary>
    public void CreateRenderers(GraphicsDevice device, Func<string, Effect> loadEffect, Func<string, Texture2D> loadTexture, RenderSpace space, bool layers = true)
    {
        ArgumentNullException.ThrowIfNull(loadEffect);
        ArgumentNullException.ThrowIfNull(space);
        if (Terrain is { } cache)
        {
            _globe = new GlobeTerrainRenderer(device, loadEffect("Terrain"), loadTexture, cache, space);
            if (layers && DataDirectory is { } data)
                _globe.Layers = _layers = new TerrainLayerTextures(device, data, loadTexture, loadEffect("OceanWaves")) { Log = Console.WriteLine };
            if (CityTiles is { } cities)
                _city = new CityRenderer(device, loadEffect("City"), cities, cache, space) { Exclusion = new CityAirportExclusion(Airports.World.Airports) };
        }
        else
            _flat = new TerrainRenderer(device, loadEffect("Ground"), loadTexture, space.ToRender(Layout.Frame.OriginEcef), Layout.Curvature);
    }

    /// <summary>The airport whose ground map shapes the terrain (the nearest fully loaded one).</summary>
    public void SetTerrainAirport(AirportGpu? airport)
    {
        _globe?.SetAirport(airport);
        _flat?.SetAirport(airport);
    }

    public void DrawTerrain(RenderContext ctx)
    {
        if (_globe is { } globe)
            globe.Draw(ctx);
        else
            _flat?.Draw(ctx);
    }

    public void DrawTerrainPrepass(RenderContext ctx)
    {
        if (_globe is { } globe)
            globe.DrawPrepass(ctx);
        else
            _flat?.DrawPrepass(ctx);
    }

    /// <summary>Main thread, once per frame before the passes: streaming and LOD selection.</summary>
    public void Prepare(RenderContext ctx) => _globe?.Prepare(ctx);

    /// <summary>Render-space height of the ground below a render position (what the physics stands on).</summary>
    public double GroundRenderY(RenderSpace space, Vec3d renderPosition)
    {
        ArgumentNullException.ThrowIfNull(space);
        var ecef = space.Anchor.LocalToEcef(new Vec3d(renderPosition.X, -renderPosition.Z, renderPosition.Y));
        var geo = Wgs84.EcefToGeodetic(ecef);
        double h = Ground.Query(ecef).GroundElevation;
        return space.ToRender(Wgs84.GeodeticToEcef(geo with { Height = h })).Y;
    }

    /// <summary>
    /// Camera far plane for the altitude: beyond the geometric horizon plus mountains behind it
    /// (√(2Rh) + √(2R·9 km)), at least 200 km. Logarithmic depth keeps the precision.
    /// </summary>
    public float FarPlane(double cameraHeight)
    {
        if (!IsReal)
            return 200_000f;
        const double r = 6_371_000;
        double horizon = Math.Sqrt(2 * r * Math.Max(cameraHeight, 0)) + Math.Sqrt(2 * r * 9000);
        return (float)Math.Clamp(horizon * 1.05, 200_000, 3_000_000);
    }

    /// <summary>
    /// Moves the render anchor when the aircraft has gone far enough (see the class remarks). Returns the
    /// render-space shift of a fixed point (new − old), or null when the anchor stayed.
    /// </summary>
    public Vec3d? UpdateAnchor(RenderSpace space, Vec3d aircraftEcef)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (!IsReal)
            return null;
        var airport = Layout.Frame;
        LocalTangentFrame? next = null;
        if (HorizontalDistance(airport, aircraftEcef) < AirportAnchorRadius)
        {
            if (!ReferenceEquals(space.Anchor, airport))
                next = airport;
        }
        else if (ReferenceEquals(space.Anchor, airport) || HorizontalDistance(space.Anchor, aircraftEcef) > ReanchorDistance)
        {
            var geo = Wgs84.EcefToGeodetic(aircraftEcef);
            next = new LocalTangentFrame(geo with { Height = 0 });
        }
        if (next is null)
            return null;
        var before = space.ToRender(aircraftEcef);
        space.Reanchor(next);
        return space.ToRender(aircraftEcef) - before;
    }

    private static double HorizontalDistance(LocalTangentFrame frame, Vec3d ecef)
    {
        var enu = frame.EcefToLocal(ecef);
        return Math.Sqrt(enu.X * enu.X + enu.Y * enu.Y);
    }

    public void Dispose()
    {
        _city?.Dispose();
        CityTiles?.Dispose();
        _globe?.Dispose();
        _layers?.Dispose();
        _flat?.Dispose();
        (Ground as GlobalWorld)?.Surface?.Dispose();
        Airports.Dispose();
        Terrain?.Dispose();
    }
}
