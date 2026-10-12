using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Airport;
using WingSim.Sdk.Variables;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Terrain;

namespace WingSim.Game;

/// <summary>
/// The airports of a world (workstream W3): the streamer that loads airports around the aircraft from the shared
/// database (<see cref="AirportServices"/>), the ground provider built on them, and the start geometry of the
/// airport the world was built for — the runway direction and stand the flight-setup menu picked, resolved on the
/// loaded layout (OurAirports + OSM, with its runway profile) so the aircraft stands exactly on what is drawn.
/// Without the database (offline on the very first run) the airport is built from the catalog's runways alone.
/// The game only wires this into its loop.
/// </summary>
public sealed class AirportSession : IDisposable
{
    /// <summary>Default start: São Paulo/Guarulhos runway 10L.</summary>
    public const string DefaultAirport = "SBGR", DefaultRunway = "10L";

    private readonly Action<string> _log;
    private AirportScenery? _scenery;
    private Action<AirportGpu?>? _setTerrainAirport;
    private LoadedAirport? _terrainAirport;

    private AirportSession(AirportWorld world, AirportStreamer? streamer, LoadedAirport start, Action<string> log)
    {
        World = world;
        Streamer = streamer;
        StartAirport = start;
        _log = log;
        StartRunway = MainRunway(start.Layout);
    }

    /// <summary>Ground for the physics: airport surfaces and the flattened (interim, level) terrain.</summary>
    public AirportWorld World { get; }

    /// <summary>Streams airports around the aircraft (null in the catalog-only fallback).</summary>
    public AirportStreamer? Streamer { get; }

    /// <summary>The airport the world was built for.</summary>
    public LoadedAirport StartAirport { get; }

    /// <summary>The runway (and direction, <see cref="StartReciprocal"/>) the aircraft lines up on and the approach flies to.</summary>
    public RunwayLayout StartRunway { get; private set; }

    /// <summary>True when the start direction is the runway's reciprocal.</summary>
    public bool StartReciprocal { get; private set; }

    /// <summary>The airport whose ground map currently shapes the terrain.</summary>
    public LoadedAirport? TerrainAirport => _terrainAirport;

    /// <summary>True heading of the start direction, rad.</summary>
    public double StartHeading => MathUtil.Wrap2Pi(StartRunway.Runway.Heading + (StartReciprocal ? Math.PI : 0));

    /// <summary>Designator of the start direction.</summary>
    public string StartDesignator => (StartReciprocal ? StartRunway.Reciprocal : StartRunway.Primary).Designator;

    /// <param name="services">Shared airport database and OSM client; null = no database (catalog-only fallback).</param>
    /// <param name="airport">The airport the world is built for (from the catalog).</param>
    /// <param name="runwayEnds">Its runways as the catalog lists them (used only by the fallback).</param>
    /// <param name="options">Command line (OSM use, runway condition).</param>
    /// <param name="geoid">MSL → ellipsoid (W1's EGM2008 on real terrain, zero on the flat ground).</param>
    /// <param name="log">Console log.</param>
    public static AirportSession Create(AirportServices? services, AirportInfo airport, IReadOnlyList<RunwayEndInfo> runwayEnds,
        CommandLineOptions options, IGeoid geoid, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(airport);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(geoid);
        ArgumentNullException.ThrowIfNull(log);
        int index = services?.Database.Find(airport.Ident) ?? -1;
        AirportSession session;
        if (services is null || index < 0)
        {
            log($"{airport.Ident} is not in the airport database: building it from its catalog runways.");
            session = FromCatalog(airport, runwayEnds, geoid, log);
        }
        else
        {
            var settings = new AirportStreamingSettings { UseOsm = options.Osm };
            var streamer = new AirportStreamer(services.Database, services.Osm, geoid, settings, log, services.Packages);
            var start = streamer.LoadNow(index, TimeSpan.FromSeconds(90));
            session = new AirportSession(new AirportWorld(streamer.Airports, start.Layout.FieldElevation), streamer, start, log);
        }
        if (options.RunwayCondition is { } condition)
            session.StartAirport.Condition = condition;
        return session;
    }

    /// <summary>
    /// Fallback without the database: the catalog's runways on a synthesised layout (<see cref="AirportWorldFactory"/>),
    /// e.g. the synthetic test field on a first offline run.
    /// </summary>
    private static AirportSession FromCatalog(AirportInfo airport, IReadOnlyList<RunwayEndInfo> runwayEnds, IGeoid geoid, Action<string> log)
    {
        var r = airport.Reference;
        double field = geoid.MslToEllipsoid(r.Latitude, r.Longitude, airport.Elevation);
        var (_, layout) = AirportWorldFactory.Build(airport with { Reference = r with { Height = field } }, runwayEnds);
        var loaded = new LoadedAirport(-1, null, layout, AirportLightingGenerator.Generate(layout), AirportDetail.Full);
        var set = new AirportSet();
        set.Add(loaded);
        return new AirportSession(new AirportWorld(set, field), null, loaded, log);
    }

    /// <summary>The most important runway: paved, then precision (priority), then longest; its primary direction.</summary>
    private static RunwayLayout MainRunway(AirportLayout layout) =>
        layout.Runways.OrderByDescending(r => r.Surface.IsPaved()).ThenByDescending(r => r.Priority).ThenByDescending(r => r.Runway.Length).First();

    /// <summary>
    /// Makes the runway direction <paramref name="designator"/> the start direction; when the loaded layout has no
    /// such designator (the catalog read another source), the direction closest to <paramref name="heading"/>.
    /// </summary>
    public void SelectRunway(string designator, double heading)
    {
        ArgumentNullException.ThrowIfNull(designator);
        string wanted = AirportDatabaseBuilder.NormaliseIdent(designator);
        foreach (var r in StartAirport.Layout.Runways)
        {
            if (AirportDatabaseBuilder.NormaliseIdent(r.Primary.Designator) == wanted) { Select(r, false); return; }
            if (AirportDatabaseBuilder.NormaliseIdent(r.Reciprocal.Designator) == wanted) { Select(r, true); return; }
        }
        double best = double.MaxValue;
        foreach (var r in StartAirport.Layout.Runways)
        {
            foreach (bool reciprocal in (ReadOnlySpan<bool>)[false, true])
            {
                double d = Math.Abs(MathUtil.WrapPi(r.Runway.Heading + (reciprocal ? Math.PI : 0) - heading));
                if (d < best)
                {
                    best = d;
                    StartRunway = r;
                    StartReciprocal = reciprocal;
                }
            }
        }
        _log($"Runway {designator} not found at {StartAirport.Code}: using {StartDesignator}");

        void Select(RunwayLayout r, bool reciprocal)
        {
            StartRunway = r;
            StartReciprocal = reciprocal;
        }
    }

    /// <summary>
    /// A stand of the loaded layout: by reference (<paramref name="name"/>, leading zeros ignored), else the one
    /// nearest <paramref name="near"/> within 60 m. Returns the nose-wheel stop point on the surface and the
    /// parked heading, or null when the layout has no such stand (synthesised aprons: the catalog's own point).
    /// </summary>
    public (GeodeticPosition Position, double Heading)? FindStand(string name, GeodeticPosition near)
    {
        ArgumentNullException.ThrowIfNull(name);
        var layout = StartAirport.Layout;
        var stands = layout.Features.Stands;
        string n = name.Trim().TrimStart('0');
        foreach (var s in stands)
        {
            if (s.Kind == StandKind.ParkingPosition && string.Equals(s.Ref.Trim().TrimStart('0'), n, StringComparison.OrdinalIgnoreCase))
                return (layout.PlanToGeodetic(s.Position), s.Heading);
        }
        var p = PlanPoint.FromGeodetic(layout.Frame, near);
        Stand? nearest = null;
        double best = 60;
        foreach (var s in stands)
        {
            double d = PlanPoint.Distance(s.Position, p);
            if (s.Kind == StandKind.ParkingPosition && d < best)
            {
                best = d;
                nearest = s;
            }
        }
        return nearest is { } found ? (layout.PlanToGeodetic(found.Position), found.Heading) : null;
    }

    /// <summary>The start direction's landing threshold on the plan, and the distance from the runway end to it.</summary>
    private (PlanPoint Threshold, PlanPoint Along, double Displaced) StartGeometry()
    {
        var layout = StartAirport.Layout;
        var r = StartRunway;
        var start = layout.ThresholdOf(r);
        var dir = PlanPoint.FromHeading(r.Runway.Heading);
        if (StartReciprocal)
        {
            start += dir * r.Runway.Length;
            dir *= -1;
        }
        double displaced = (StartReciprocal ? r.Reciprocal : r.Primary).DisplacedThreshold;
        return (start + dir * displaced, dir, displaced);
    }

    /// <summary>Geodetic position of a plan point of the start airport, on its surface + <paramref name="height"/>.</summary>
    public GeodeticPosition PlanToGeodetic(PlanPoint p, double height = 0) => StartAirport.Layout.PlanToGeodetic(p, height);

    /// <summary>
    /// A point <paramref name="along"/> metres down the start direction from the start of its take-off run (the runway
    /// end: a displaced threshold's pavement is available for take-off). The default is a 737's CG lined up there.
    /// </summary>
    public GeodeticPosition TakeoffPosition(double along = LinedUpCg)
    {
        var (threshold, dir, displaced) = StartGeometry();
        return PlanToGeodetic(threshold + dir * (along - displaced));
    }

    /// <summary>A 737 MAX 8's CG lined up (<see cref="RunwayLineUp"/>), metres from the start of the take-off run.</summary>
    public const double LinedUpCg = 17.5;

    /// <summary>
    /// The CG of an aircraft lined up for a full-length take-off on the start direction (<see cref="RunwayLineUp"/>:
    /// entered from the runway end with a 90° turn), from its wheelbase and its nose gear's distance ahead of the CG.
    /// </summary>
    public GeodeticPosition LineUpPosition(double wheelbase, double noseGearAheadOfCg) =>
        PlanToGeodetic(RunwayLineUp.Position(StartAirport.Layout, StartRunway, StartReciprocal, wheelbase, noseGearAheadOfCg));

    /// <summary>Landing threshold (on the surface) of the start direction.</summary>
    public GeodeticPosition ThresholdPosition() => PlanToGeodetic(StartGeometry().Threshold);

    /// <summary>A point on the extended centre line, <paramref name="along"/> metres past the threshold (negative: on final).</summary>
    public GeodeticPosition OnCentreline(double along, double height)
    {
        var (threshold, dir, _) = StartGeometry();
        var thr = PlanToGeodetic(threshold);
        var p = threshold + dir * along;
        var layout = StartAirport.Layout;
        var geo = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(new Vec3d(p.East, p.North, 0)));
        return geo with { Height = thr.Height + height };
    }

    /// <summary>
    /// CPU half of the start airport's GPU data (meshes, ground map), built with the world on the loader thread so
    /// that <see cref="Attach"/> on the main thread only uploads it.
    /// </summary>
    public AirportCpuData StartAirportData => _startData ??= AirportCpuData.Build(StartAirport);

    private AirportCpuData? _startData;

    /// <summary>Wires the renderers: GPU data follows the streamer; the start airport is uploaded now.</summary>
    public void Attach(AirportScenery scenery, Action<AirportGpu?> setTerrainAirport)
    {
        ArgumentNullException.ThrowIfNull(scenery);
        ArgumentNullException.ThrowIfNull(setTerrainAirport);
        _scenery = scenery;
        _setTerrainAirport = setTerrainAirport;
        foreach (var a in World.Airports.Airports)
            scenery.Add(a, immediately: ReferenceEquals(a, StartAirport), ReferenceEquals(a, StartAirport) ? StartAirportData : null);
        _startData = null; // uploaded: let the meshes go
        if (Streamer is not null)
        {
            Streamer.Loaded += a => scenery.Add(a);
            Streamer.Unloaded += scenery.Remove;
        }
        _terrainAirport = StartAirport;
        setTerrainAirport(scenery.Find(StartAirport));
        World.BaseTerrain = BaseTerrain;
    }

    /// <summary>
    /// Flat terrain (<c>--terrain flat</c>): level at the field elevation of the airport the terrain renderer is
    /// shaped around, so the rendered grass and the ground the gear finds agree everywhere.
    /// </summary>
    private double BaseTerrain(double latitude, double longitude) => _terrainAirport?.Layout.FieldElevation ?? World.DefaultElevation;

    /// <summary>
    /// Per-frame tick: streams airports around the aircraft, uploads finished GPU data, and shapes the
    /// terrain around the nearest fully loaded airport.
    /// </summary>
    public void Update(Vec3d aircraftEcef)
    {
        var geo = Wgs84.EcefToGeodetic(aircraftEcef);
        Streamer?.Update(geo.LatitudeDegrees, geo.LongitudeDegrees);
        _scenery?.Update();
        if (_scenery is null || _setTerrainAirport is null)
            return;
        AirportGpu? best = null;
        double bestD = double.MaxValue;
        foreach (var a in _scenery.Airports)
        {
            if (a.GroundMap is null)
                continue;
            var r = a.Airport.Layout.Reference;
            double d = AirportDatabase.Distance(geo.LatitudeDegrees, geo.LongitudeDegrees, r.LatitudeDegrees, r.LongitudeDegrees);
            if (d < bestD)
            {
                bestD = d;
                best = a;
            }
        }
        if (best is not null && !ReferenceEquals(best.Airport, _terrainAirport))
        {
            _terrainAirport = best.Airport;
            _setTerrainAirport(best);
        }
        else if (best is null && _terrainAirport is not null && _scenery.Find(_terrainAirport) is null)
        {
            _setTerrainAirport(null);
        }
    }

    /// <summary>The runway condition of the airport under the aircraft feeds the gear (only when an airport reports one).</summary>
    public void PublishRunwayCondition(VariableBus bus, Vec3d aircraftEcef)
    {
        var geo = Wgs84.EcefToGeodetic(aircraftEcef);
        if (!World.Airports.TryGetSurface(geo.Latitude, geo.Longitude, out _, out _, out LoadedAirport? airport) || airport is null)
            return;
        var c = airport.Condition;
        if (c == AirportRunwayCondition.Dry)
            return;
        if (bus.TryResolve("runway.rwycc", out var rwycc))
            bus[rwycc] = c.Rwycc;
        if (bus.TryResolve("runway.contaminant_depth_mm", out var depth))
            bus[depth] = c.ContaminantDepthMm;
    }

    /// <summary>Short status for the HUD: nearest airport and how many are loaded.</summary>
    public string Status(Vec3d aircraftEcef)
    {
        var geo = Wgs84.EcefToGeodetic(aircraftEcef);
        var nearest = World.Airports.Nearest(geo.LatitudeDegrees, geo.LongitudeDegrees);
        int full = World.Airports.Airports.Count(a => a.Detail == AirportDetail.Full);
        return $"{nearest?.Code ?? "-"} | airports {World.Airports.Airports.Count} ({full} full, {Streamer?.PendingCount ?? 0} loading)";
    }

    public void Dispose() => Streamer?.Dispose();
}
