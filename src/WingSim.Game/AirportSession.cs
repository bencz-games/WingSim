using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Airport;
using WingSim.Sdk.Variables;
using WingSim.World;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;
using WingSim.World.Airports.Packages;
using WingSim.World.Terrain;

namespace WingSim.Game;

/// <summary>
/// The airports of a session (workstream W3): the airport database, the streamer that loads airports
/// around the aircraft, the ground provider built on them, and where the aircraft starts (<c>--airport</c>,
/// <c>--runway</c>, <c>--gate</c>; SBGR runway 10L by default). Without the database (offline on the very
/// first run) it falls back to a synthesised aerodrome. The game only wires this into its loop.
/// </summary>
public sealed class AirportSession : IDisposable
{
    public const string DefaultAirport = "SBGR", DefaultRunway = "10L";

    private readonly OverpassClient? _osm;
    private readonly Action<string> _log;
    private AirportScenery? _scenery;
    private Action<AirportGpu?>? _setTerrainAirport;
    private LoadedAirport? _terrainAirport;

    private AirportSession(AirportWorld world, AirportStreamer? streamer, OverpassClient? osm, LoadedAirport start, Action<string> log)
    {
        World = world;
        Streamer = streamer;
        _osm = osm;
        StartAirport = start;
        _log = log;
    }

    /// <summary>Ground for the physics: airport surfaces and the flattened (interim, level) terrain.</summary>
    public AirportWorld World { get; }

    /// <summary>Streams airports around the aircraft (null in the synthetic fallback).</summary>
    public AirportStreamer? Streamer { get; }

    /// <summary>The airport the session starts at.</summary>
    public LoadedAirport StartAirport { get; }

    /// <summary>The runway (and direction) the aircraft lines up on and the approach flies to.</summary>
    public RunwayLayout StartRunway { get; private set; } = null!;

    /// <summary>True when the start direction is the runway's reciprocal.</summary>
    public bool StartReciprocal { get; private set; }

    /// <summary>The stand the aircraft starts at (<c>--gate</c>), if found.</summary>
    public Stand? StartStand { get; private set; }

    /// <summary>The airport whose ground map currently shapes the terrain.</summary>
    public LoadedAirport? TerrainAirport => _terrainAirport;

    /// <summary>True heading of the start direction, rad.</summary>
    public double StartHeading => Wrap(StartRunway.Runway.Heading + (StartReciprocal ? Math.PI : 0));

    /// <param name="options">Command line (start airport, runway, gate, OSM use, runway condition).</param>
    /// <param name="geoid">MSL → ellipsoid (W1's EGM2008 on real terrain, zero on the flat ground).</param>
    /// <param name="log">Console log.</param>
    public static AirportSession Create(CommandLineOptions options, IGeoid geoid, Action<string> log)
    {
        var db = AirportDataStore.Open(log, allowDownload: options.Osm);
        string code = options.Airport ?? DefaultAirport;
        int index = db?.Find(code) ?? -1;
        if (db is null || index < 0)
        {
            log(db is null ? "No airport database: starting at a synthesised aerodrome." : $"Unknown airport '{code}': starting at a synthesised aerodrome.");
            return Synthetic(log);
        }
        var osm = options.Osm ? new OverpassClient() : null;
        var settings = new AirportStreamingSettings { UseOsm = options.Osm };
        var packages = AirportPackageLibrary.Load(Path.Combine(AppContext.BaseDirectory, "data", "airports"), log);
        if (packages.Packages.Count > 0)
            log($"Airport packages: {string.Join(", ", packages.Packages.Select(p => p.Icao).Order())}");
        var streamer = new AirportStreamer(db, osm, geoid, settings, log, packages);
        var start = streamer.LoadNow(index, TimeSpan.FromSeconds(90));
        var world = new AirportWorld(streamer.Airports, start.Layout.FieldElevation);
        var session = new AirportSession(world, streamer, osm, start, log);
        session.ChooseStart(options);
        if (options.RunwayCondition is { } condition)
            start.Condition = condition;
        return session;
    }

    /// <summary>Fallback: the synthesised code 4E aerodrome with a 3 km runway 09/27 at 600 m.</summary>
    private static AirportSession Synthetic(Action<string> log)
    {
        var reference = GeodeticPosition.FromDegrees(-23.0, -47.0, 0);
        const double field = 600;
        var runway = new Runway("09", reference with { Height = field }, Math.PI / 2, 3000, 45);
        var layout = AirportLayout.Synthesize(reference, field, runway);
        var loaded = new LoadedAirport(-1, null, layout, AirportLightingGenerator.Generate(layout), AirportDetail.Full);
        var set = new AirportSet();
        set.Add(loaded);
        var session = new AirportSession(new AirportWorld(set, field), null, null, loaded, log)
        {
            StartRunway = layout.Runways[0],
        };
        return session;
    }

    private void ChooseStart(CommandLineOptions options)
    {
        var layout = StartAirport.Layout;
        var runways = layout.Runways;
        string wanted = options.Runway ?? (StartAirport.Code == DefaultAirport && options.Airport is null ? DefaultRunway : "");
        if (wanted.Length > 0)
        {
            string w = AirportDatabaseBuilder.NormaliseIdent(wanted);
            foreach (var r in runways)
            {
                if (AirportDatabaseBuilder.NormaliseIdent(r.Primary.Designator) == w) { StartRunway = r; StartReciprocal = false; break; }
                if (AirportDatabaseBuilder.NormaliseIdent(r.Reciprocal.Designator) == w) { StartRunway = r; StartReciprocal = true; break; }
            }
            if (StartRunway is null)
                _log($"Runway {wanted} not found at {StartAirport.Code}; runways: {string.Join(", ", runways.Select(r => r.Runway.Name))}");
        }
        // Default: the most important (precision, then longest) paved runway, its primary direction.
        StartRunway ??= runways.OrderByDescending(r => r.Surface.IsPaved()).ThenByDescending(r => r.Priority).ThenByDescending(r => r.Runway.Length).First();

        if (options.Gate is { } gate)
        {
            var stands = layout.Features.Stands;
            string g = gate.Trim();
            var match = stands.FirstOrDefault(s => string.Equals(s.Ref, g, StringComparison.OrdinalIgnoreCase));
            if (match.Ref is null)
                match = stands.FirstOrDefault(s => string.Equals(s.Ref.TrimStart('0'), g.TrimStart('0'), StringComparison.OrdinalIgnoreCase));
            if (match.Ref is not null)
                StartStand = match;
            else
                _log($"Stand/gate '{gate}' not found at {StartAirport.Code} (OSM has {stands.Count}): {string.Join(" ", stands.Select(s => s.Ref).Where(r => r.Length > 0).Distinct().Take(40))}");
        }
        _log(string.Create(CultureInfo.InvariantCulture,
            $"Start: {StartAirport.Code} {StartAirport.Layout.Name}, runway {(StartReciprocal ? StartRunway.Reciprocal : StartRunway.Primary).Designator}" +
            $"{(StartStand is { } st ? $", stand {st.Ref}" : "")}"));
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
    public GeodeticPosition PlanToGeodetic(PlanPoint p, double height = 0)
    {
        var layout = StartAirport.Layout;
        var geo = Wgs84.EcefToGeodetic(layout.Frame.LocalToEcef(new Vec3d(p.East, p.North, 0)));
        return geo with { Height = layout.Elevation.Height(p) + height };
    }

    /// <summary>
    /// Lined up for take-off: <paramref name="along"/> metres down the runway from its end (a displaced
    /// threshold's runway is available for the take-off run, so the aircraft lines up at the end).
    /// </summary>
    public GeodeticPosition TakeoffPosition(double along = 60)
    {
        var (threshold, dir, displaced) = StartGeometry();
        return PlanToGeodetic(threshold + dir * (along - displaced));
    }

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

    /// <summary>Wires the renderers: GPU data follows the streamer; the start airport is uploaded now.</summary>
    public void Attach(AirportScenery scenery, Action<AirportGpu?> setTerrainAirport)
    {
        _scenery = scenery;
        _setTerrainAirport = setTerrainAirport;
        foreach (var a in World.Airports.Airports)
            scenery.Add(a, immediately: ReferenceEquals(a, StartAirport));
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

    private static double Wrap(double a)
    {
        a %= 2 * Math.PI;
        return a < 0 ? a + 2 * Math.PI : a;
    }

    public void Dispose()
    {
        Streamer?.Dispose();
        _osm?.Dispose();
    }
}
