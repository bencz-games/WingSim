using System.Collections.Concurrent;
using WingSim.Core.Units;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;
using WingSim.World.Airports.Packages;
using WingSim.World.Terrain;

namespace WingSim.World.Airports;

/// <summary>Distances that drive airport streaming.</summary>
public sealed record AirportStreamingSettings
{
    /// <summary>Lighted airports within this distance load their runways and lights (night visibility), m.</summary>
    public double LightsRadius { get; init; } = 90_000;

    /// <summary>Airports within this distance load in full (OSM taxiways, aprons, buildings), m.</summary>
    public double DetailRadius { get; init; } = 20_000;

    /// <summary>OSM extracts are fetched ahead of time within this distance, m.</summary>
    public double PrefetchRadius { get; init; } = 40_000;

    /// <summary>Hysteresis: an airport unloads this much farther out than it loads, m.</summary>
    public double UnloadMargin { get; init; } = 15_000;

    /// <summary>At most this many airports in full detail (the nearest).</summary>
    public int MaxDetailed { get; init; } = 6;

    /// <summary>At most this many lights-only airports (the nearest).</summary>
    public int MaxLights { get; init; } = 120;

    /// <summary>Use OSM at all (off: synthesised taxiways everywhere, no network).</summary>
    public bool UseOsm { get; init; } = true;
}

/// <summary>Helpers shared by the streamer and the tools.</summary>
public static class AirportStreaming
{
    /// <summary>The box an airport's OSM extract covers: its runways (or reference point) plus 1.5 km.</summary>
    public static GeoBox OsmBox(AirportEntry airport, IReadOnlyList<RunwayEntry> runways)
    {
        double s = airport.LatitudeDeg, n = s, w = airport.LongitudeDeg, e = w;
        foreach (var r in runways)
        {
            foreach (var end in new[] { r.Le, r.He })
            {
                if (!end.HasPosition)
                    continue;
                s = Math.Min(s, end.LatitudeDeg); n = Math.Max(n, end.LatitudeDeg);
                w = Math.Min(w, end.LongitudeDeg); e = Math.Max(e, end.LongitudeDeg);
            }
        }
        double longest = runways.Count > 0 ? runways.Max(r => r.LengthM) : 0;
        // Runways without coordinates are laid around the reference point: cover half their length too.
        double margin = 1200 + (runways.Any(r => !r.Le.HasPosition || !r.He.HasPosition) ? longest * 0.5 : 0);
        double dLat = margin / 111_195;
        double dLon = margin / (111_195 * Math.Max(Math.Cos(airport.LatitudeDeg * Math.PI / 180), 0.05));
        return new GeoBox(s - dLat, w - dLon, n + dLat, e + dLon);
    }

    /// <summary>True for facilities the streamer draws (airfields with at least one usable runway).</summary>
    public static bool IsAirfield(AirportType type) => type is AirportType.SmallAirport or AirportType.MediumAirport or AirportType.LargeAirport;
}

/// <summary>
/// Loads and unloads airports around the viewer, without hitches: layouts, lights and footprints are built
/// on worker tasks, and completed loads are applied on the main thread in <see cref="Update"/> (which also
/// raises <see cref="Loaded"/>/<see cref="Unloaded"/> for the renderer). Two tiers: lighted airports within
/// <see cref="AirportStreamingSettings.LightsRadius"/> get their runway lights (visible from far at night);
/// the nearest within <see cref="AirportStreamingSettings.DetailRadius"/> load in full with their OSM
/// extract, which is prefetched (one query at a time) as they come into range.
/// </summary>
public sealed class AirportStreamer : IDisposable
{
    private readonly AirportDatabase _db;
    private readonly OverpassClient? _osm;
    private readonly IGeoid _geoid;
    private readonly AirportPackageLibrary _packages;
    private readonly Action<string>? _log;
    private readonly ConcurrentQueue<LoadedAirport> _completed = new();
    private readonly Dictionary<int, AirportDetail> _pending = [];
    private readonly Dictionary<int, Task<OsmData?>> _osmFetches = [];
    private readonly HashSet<int> _osmFailed = [];
    private readonly List<int> _near = [];
    private readonly CancellationTokenSource _cancel = new();
    private double _lastLat = double.NaN, _lastLon = double.NaN;

    public AirportStreamer(AirportDatabase db, OverpassClient? osm, IGeoid? geoid = null, AirportStreamingSettings? settings = null, Action<string>? log = null,
        AirportPackageLibrary? packages = null)
    {
        _packages = packages ?? AirportPackageLibrary.Empty;
        _db = db;
        _osm = osm;
        _geoid = geoid ?? ZeroGeoid.Instance;
        Settings = settings ?? new AirportStreamingSettings();
        _log = log;
    }

    public AirportStreamingSettings Settings { get; }

    public AirportDatabase Database => _db;

    /// <summary>The loaded airports (terrain contracts, physics).</summary>
    public AirportSet Airports { get; } = new();

    /// <summary>Raised on the main thread when an airport (or a more detailed version of it) is loaded.</summary>
    public event Action<LoadedAirport>? Loaded;

    /// <summary>Raised on the main thread when an airport is unloaded or replaced by a more detailed version.</summary>
    public event Action<LoadedAirport>? Unloaded;

    /// <summary>Number of loads in flight.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>
    /// Loads an airport synchronously (the start airport): with its OSM extract, fetched now if needed
    /// (up to <paramref name="osmTimeout"/>), and adds it to the set.
    /// </summary>
    public LoadedAirport LoadNow(int index, TimeSpan osmTimeout)
    {
        var airport = _db.GetAirport(index);
        var runways = _db.GetRunways(index);
        OsmData? osm = null;
        if (_osm is not null && Settings.UseOsm)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cancel.Token);
            timeout.CancelAfter(osmTimeout);
            try
            {
                osm = _osm.GetAsync(airport.Code, AirportStreaming.OsmBox(airport, runways), _log, timeout.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                _log?.Invoke($"OSM {airport.Code}: timed out, using a synthesised layout");
            }
            if (osm is null)
                _osmFailed.Add(index);
        }
        var loaded = Build(index, airport, runways, osm, AirportDetail.Full);
        Apply(loaded);
        return loaded;
    }

    /// <summary>
    /// Main-thread tick: applies finished loads, and (when the viewer moved more than 500 m) schedules
    /// loads and unloads around the viewer.
    /// </summary>
    public void Update(double latitudeDeg, double longitudeDeg)
    {
        while (_completed.TryDequeue(out var done))
        {
            _pending.Remove(done.DatabaseIndex);
            var current = Airports.Find(done.DatabaseIndex);
            if (current is not null && current.Detail > done.Detail)
                continue; // a full load finished first
            Apply(done);
        }

        if (!double.IsNaN(_lastLat) && AirportDatabase.Distance(_lastLat, _lastLon, latitudeDeg, longitudeDeg) < 500)
            return;
        _lastLat = latitudeDeg;
        _lastLon = longitudeDeg;
        Schedule(latitudeDeg, longitudeDeg);
    }

    private void Apply(LoadedAirport loaded)
    {
        var old = Airports.Find(loaded.DatabaseIndex);
        Airports.Add(loaded);
        if (old is not null)
            Unloaded?.Invoke(old);
        Loaded?.Invoke(loaded);
    }

    private void Schedule(double lat, double lon)
    {
        var s = Settings;
        _near.Clear();
        _db.FindNear(lat, lon, s.LightsRadius + s.UnloadMargin, _near);
        var candidates = new List<(int Index, double Distance)>();
        foreach (int i in _near)
        {
            if (!AirportStreaming.IsAirfield(_db.TypeOf(i)) || _db.RunwayCountOf(i) == 0)
                continue;
            var (alat, alon) = _db.PositionOf(i);
            candidates.Add((i, AirportDatabase.Distance(lat, lon, alat, alon)));
        }
        candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));

        // Wanted tier per airport.
        var wanted = new Dictionary<int, AirportDetail>();
        int detailed = 0, lit = 0;
        foreach (var (i, d) in candidates)
        {
            var current = Airports.Find(i)?.Detail;
            bool keepFull = current == AirportDetail.Full && d < s.DetailRadius + s.UnloadMargin;
            if ((d < s.DetailRadius || keepFull) && detailed < s.MaxDetailed)
            {
                wanted[i] = AirportDetail.Full;
                detailed++;
                continue;
            }
            bool keepLights = current is not null && d < s.LightsRadius + s.UnloadMargin;
            if ((d < s.LightsRadius || keepLights) && lit < s.MaxLights && _db.IsLighted(i))
            {
                wanted[i] = AirportDetail.Lights;
                lit++;
            }
            // Prefetch OSM for airports approaching the detail range.
            if (d < s.PrefetchRadius)
                Prefetch(i);
        }

        // Unload what is no longer wanted.
        foreach (var a in Airports.Airports.ToArray())
        {
            if (a.DatabaseIndex < 0 || wanted.ContainsKey(a.DatabaseIndex))
                continue;
            Airports.Remove(a);
            Unloaded?.Invoke(a);
        }

        // Load what is missing (nearest first).
        foreach (var (i, _) in candidates)
        {
            if (!wanted.TryGetValue(i, out var tier))
                continue;
            var current = Airports.Find(i);
            if (current is not null && current.Detail >= tier)
                continue;
            if (_pending.TryGetValue(i, out var inFlight) && inFlight >= tier)
                continue;
            _pending[i] = tier;
            StartLoad(i, tier);
        }
    }

    private void Prefetch(int index)
    {
        if (_osm is null || !Settings.UseOsm || _osmFetches.ContainsKey(index) || _osmFailed.Contains(index))
            return;
        var airport = _db.GetAirport(index);
        if (_osm.TryLoadCached(airport.Code) is not null)
            return;
        var runways = _db.GetRunways(index);
        _osmFetches[index] = _osm.GetAsync(airport.Code, AirportStreaming.OsmBox(airport, runways), _log, _cancel.Token);
    }

    private void StartLoad(int index, AirportDetail tier)
    {
        var airport = _db.GetAirport(index);
        var runways = _db.GetRunways(index);
        Task<OsmData?>? fetch = null;
        if (tier == AirportDetail.Full && _osm is not null && Settings.UseOsm && !_osmFailed.Contains(index))
        {
            Prefetch(index);
            _osmFetches.TryGetValue(index, out fetch);
        }
        var osmClient = Settings.UseOsm ? _osm : null;
        var token = _cancel.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                OsmData? osm = null;
                if (tier == AirportDetail.Full && osmClient is not null)
                {
                    osm = osmClient.TryLoadCached(airport.Code);
                    if (osm is not null)
                        _ = osmClient.RefreshIfStale(airport.Code, AirportStreaming.OsmBox(airport, runways), _log); // used next time
                    else if (fetch is not null)
                        osm = await fetch.ConfigureAwait(false);
                }
                _completed.Enqueue(Build(index, airport, runways, osm, tier));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException or IOException or HttpRequestException)
            {
                _log?.Invoke($"Airport {airport.Code}: load failed ({e.Message})");
            }
        }, token);
    }

    private LoadedAirport Build(int index, AirportEntry airport, IReadOnlyList<RunwayEntry> runways, OsmData? osm, AirportDetail tier)
    {
        var layout = AirportLayoutFactory.Build(airport, runways, tier == AirportDetail.Full ? osm : null, _geoid, _packages.Find(airport.Code));
        var lights = AirportLightingGenerator.Generate(layout);
        if (tier == AirportDetail.Lights)
            lights = lights.Where(l => l.Function is not (LightFunction.TaxiwayCentreline or LightFunction.TaxiwayEdge or LightFunction.RunwayGuard)).ToList();
        return new LoadedAirport(index, airport, layout, lights, tier);
    }

    /// <summary>Elevation of an airport for the interim terrain, m ellipsoidal (OurAirports field elevation).</summary>
    public double FieldElevation(int index)
    {
        var a = _db.GetAirport(index);
        double msl = double.IsNaN(a.ElevationFt) ? 0 : a.ElevationFt * Units.FeetToMeters;
        var r = a.Reference;
        return _geoid.MslToEllipsoid(r.Latitude, r.Longitude, msl);
    }

    public void Dispose()
    {
        _cancel.Cancel();
        _cancel.Dispose();
    }
}
