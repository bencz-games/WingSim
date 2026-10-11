using System.Globalization;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Terrain;
using WingSim.Physics.Contact;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Terrain;
using WingSim.World.Terrain.Layers;
using WingSim.World.Terrain.Sources;

namespace WingSim.Game;

/// <summary>
/// The world of a session (workstream W1): the airport, the ground the physics rolls on and the terrain
/// renderer, for <c>--terrain real</c> (the streamed globe, default) or <c>--terrain flat</c> (R3's flat
/// airfield on the ellipsoid, as before).
/// <para>
/// The airport comes from the airport catalogue (<see cref="IAirportCatalog"/>): until workstream W3 brings the
/// OurAirports database, that is the synthetic aerodrome on the real coordinates of São Paulo/Guarulhos runway
/// 10L/28R (<see cref="SyntheticAirportCatalog"/>), so it sits in the real Tietê basin lowlands with the Serra da
/// Cantareira to the west and the Serra do Mar escarpment to the south-east.
/// </para>
/// <para>
/// Re-anchoring: the render frame (ENU of an anchor) stays on the airport while the aircraft is within
/// <see cref="AirportAnchorRadius"/> of it; elsewhere it follows the aircraft, moving whenever it drifts
/// <see cref="ReanchorDistance"/> away, so render "up" never leans more than ~0.2° from the local vertical
/// that the sky, haze and cloud layers assume.
/// </para>
/// </summary>
public sealed class GameWorld : IDisposable
{
    public const double AirportAnchorRadius = 25_000, ReanchorDistance = 20_000;

    private GlobeTerrainRenderer? _globe;
    private TerrainRenderer? _flat;
    private TerrainLayerTextures? _layers;

    private GameWorld(bool real, Runway runway, AirportLayout layout, IGroundProvider ground, TerrainTileCache? terrain, LayoutAirportSurfaces? surfaces)
    {
        IsReal = real;
        Runway = runway;
        Layout = layout;
        Ground = ground;
        Terrain = terrain;
        Surfaces = surfaces;
    }

    public bool IsReal { get; }

    /// <summary>World data directory (real terrain), or null.</summary>
    public string? DataDirectory { get; private init; }

    /// <summary>The W2 layers (imagery, land cover, water, night lights) on the globe, or null.</summary>
    public TerrainLayerTextures? Layers => _layers;
    public Runway Runway { get; }
    public AirportLayout Layout { get; }
    public double FieldElevation => Layout.FieldElevation;
    public GeodeticPosition AirportReference => Layout.Reference;

    /// <summary>What the physics stands on: <see cref="GlobalWorld"/> (real) or <see cref="FlatAirportWorld"/>.</summary>
    public IGroundProvider Ground { get; }

    public TerrainTileCache? Terrain { get; }
    public LayoutAirportSurfaces? Surfaces { get; }
    public GlobeTerrainRenderer? Globe => _globe;

    /// <summary>
    /// Builds the world of <paramref name="airport"/> from its catalog runways (<see cref="IAirportCatalog"/>);
    /// <paramref name="preloadAt"/> are extra places whose tiles load before the first frame. On real terrain the
    /// field elevation is the mean terrain along the longest runway (cut and fill balance) and the terrain is
    /// flattened under the layout; on flat terrain it is the catalog elevation.
    /// </summary>
    public static GameWorld Create(CommandLineOptions options, AirportInfo airport, IReadOnlyList<RunwayEndInfo> runwayEnds,
        IReadOnlyList<GeodeticPosition> preloadAt, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(airport);
        ArgumentNullException.ThrowIfNull(preloadAt);
        ArgumentNullException.ThrowIfNull(log);
        var physical = AirportWorldFactory.PhysicalRunways(runwayEnds, airport.Elevation);
        if (physical.Count == 0)
            throw new ArgumentException($"{airport.Ident} has no runways.", nameof(runwayEnds));
        var main = physical.MaxBy(r => r.Length)!;
        if (!options.RealTerrain)
        {
            var (flat, flatLayout) = AirportWorldFactory.Build(airport, runwayEnds);
            return new GameWorld(false, AirportWorldFactory.ToRunway(MainEnd(runwayEnds, main), airport.Elevation), flatLayout, flat, null, null);
        }

        var settings = new TerrainSettings
        {
            DataDirectory = options.WorldData ?? TerrainSettings.DefaultDataDirectory(),
            Offline = options.Offline,
        };
        log($"Terrain data: {settings.DataDirectory}{(settings.Offline ? " (offline)" : "")}");
        var builder = settings.Offline ? null : new TerrainTileBuilder(settings.DataDirectory);
        var cache = new TerrainTileCache(new TerrainTileStore(settings.DataDirectory, builder), settings, log: log);

        // Field elevation: the mean terrain along the main runway's centre line (cut and fill balance).
        var threshold = main.Threshold;
        cache.PreloadBlocking(threshold.LatitudeDegrees, threshold.LongitudeDegrees, settings.MaxLevel);
        var plain = new GlobalWorld(cache);
        double sum = 0;
        int count = 0;
        var frame = new LocalTangentFrame(threshold with { Height = 0 });
        for (int k = 0; k <= 20; k++)
        {
            double along = main.Length * k / 20;
            var p = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(Math.Sin(main.Heading) * along, Math.Cos(main.Heading) * along, 0)));
            var tile = cache.Finest(p.LatitudeDegrees, p.LongitudeDegrees);
            if (tile is { IsPlaceholder: false })
            {
                sum += plain.HeightAt(p.Latitude, p.Longitude) ?? 0;
                count++;
            }
        }
        double field = count > 0 ? sum / count : airport.Elevation;
        log(string.Create(CultureInfo.InvariantCulture,
            $"Airport: {airport.Ident}, field elevation {field:0.0} m (WGS-84){(count == 0 ? " (no terrain data: catalog elevation)" : "")}"));

        var located = airport with { Reference = airport.Reference with { Height = field } };
        var (_, layout) = AirportWorldFactory.Build(located, runwayEnds);
        var surfaces = new LayoutAirportSurfaces(layout);
        cache.Flattening = surfaces;
        foreach (var place in preloadAt)
            cache.PreloadBlocking(place.LatitudeDegrees, place.LongitudeDegrees, settings.MaxLevel);
        // W2: water and land class under the wheels from the surface layer, where it is baked.
        var surfaceLayer = options.TerrainLayers ? new SurfaceTileCache(settings.DataDirectory, settings.MinLevel, settings.MaxLevel) : null;
        return new GameWorld(true, AirportWorldFactory.ToRunway(MainEnd(runwayEnds, main), field), layout, new GlobalWorld(cache, surfaces) { Surface = surfaceLayer }, cache, surfaces)
        {
            DataDirectory = settings.DataDirectory,
        };
    }

    private static RunwayEndInfo MainEnd(IReadOnlyList<RunwayEndInfo> ends, Runway main)
    {
        foreach (var e in ends)
        {
            if (e.Designator == main.Name)
                return e;
        }
        return ends[0];
    }

    /// <summary>Creates the terrain renderer for the mode (flat: R3's polar grid; real: the globe).</summary>
    public void CreateRenderers(GraphicsDevice device, Func<string, Effect> loadEffect, Func<string, Texture2D> loadTexture, RenderSpace space, bool layers = true)
    {
        ArgumentNullException.ThrowIfNull(loadEffect);
        ArgumentNullException.ThrowIfNull(space);
        if (Terrain is { } cache)
        {
            _globe = new GlobeTerrainRenderer(device, loadEffect("Terrain"), loadTexture, cache, space, Layout);
            if (layers && DataDirectory is { } data)
                _globe.Layers = _layers = new TerrainLayerTextures(device, data, loadTexture) { Log = Console.WriteLine };
        }
        else
            _flat = new TerrainRenderer(device, loadEffect("Ground"), loadTexture, Layout, space.ToRender(Layout.Frame.OriginEcef));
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

    /// <summary>Render-space height of the ground below a render position.</summary>
    public double GroundRenderY(RenderSpace space, Vec3d renderPosition)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (_flat is { } flat)
            return flat.SurfaceY(renderPosition);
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
        _globe?.Dispose();
        _layers?.Dispose();
        _flat?.Dispose();
        (Ground as GlobalWorld)?.Surface?.Dispose();
        Terrain?.Dispose();
    }
}
