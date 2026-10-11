using System.Text.Json;
using System.Text.Json.Serialization;

namespace WingSim.World.Airports.Packages;

/// <summary>
/// A hand-made refinement of one airport, <c>data/airports/&lt;ICAO&gt;/airport.json</c> (docs/WORLD_DATA.md §7):
/// what the open data cannot say (Lukla's runway profile, a one-way runway's visual aids, a cliff that
/// must not be smoothed into an embankment) is written down once and applied on top of OurAirports and OSM,
/// in the same spirit as aircraft packages: data, never code. Every field is optional; what is left out
/// keeps the value derived from the open data.
/// </summary>
public sealed record AirportPackage
{
    /// <summary>ICAO code (also the folder name).</summary>
    public string Icao { get; init; } = "";

    public string Name { get; init; } = "";

    /// <summary>Free text: what was changed and why.</summary>
    public string Notes { get; init; } = "";

    /// <summary>Where the values come from (AIP, charts, surveys); [est] marks estimates.</summary>
    public IReadOnlyList<string> Sources { get; init; } = [];

    /// <summary>Use the OSM extract (false: OurAirports runways and synthesised taxiways only).</summary>
    public bool UseOsm { get; init; } = true;

    /// <summary>Field elevation, ft MSL (the plan's height; also the fallback for runways without elevations).</summary>
    public double? FieldElevationFt { get; init; }

    /// <summary>Distance beyond the footprint over which the terrain keeps the airport's height, m (default 30).</summary>
    public double? TerrainFlatMarginM { get; init; }

    /// <summary>Width of the terrain blend ring, m (default 300; small where the airfield ends at a cliff).</summary>
    public double? TerrainBlendRingM { get; init; }

    public IReadOnlyList<RunwayPackage> Runways { get; init; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static AirportPackage Parse(string json) =>
        JsonSerializer.Deserialize<AirportPackage>(json, Options) ?? throw new InvalidDataException("Empty airport package.");

    public static AirportPackage Load(string path)
    {
        var package = Parse(File.ReadAllText(path));
        return package.Icao.Length > 0 ? package : package with { Icao = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path))) ?? "" };
    }

    /// <summary>The runway entry whose two ends are <paramref name="a"/> and <paramref name="b"/> (either order), or null.</summary>
    public RunwayPackage? FindRunway(string a, string b)
    {
        string na = Database.AirportDatabaseBuilder.NormaliseIdent(a), nb = Database.AirportDatabaseBuilder.NormaliseIdent(b);
        foreach (var r in Runways)
        {
            if (r.Ends.Count != 2)
                continue;
            string e0 = Database.AirportDatabaseBuilder.NormaliseIdent(r.Ends[0]), e1 = Database.AirportDatabaseBuilder.NormaliseIdent(r.Ends[1]);
            if ((e0 == na && e1 == nb) || (e0 == nb && e1 == na))
                return r;
        }
        return null;
    }
}

/// <summary>Refinements of one runway, matched to OurAirports by its two end designators.</summary>
public sealed record RunwayPackage
{
    /// <summary>The two ends ("06", "24"); the profile's distances start at the first.</summary>
    public IReadOnlyList<string> Ends { get; init; } = [];

    public double? LengthM { get; init; }
    public double? WidthM { get; init; }

    /// <summary>asphalt, concrete, grass, gravel, dirt.</summary>
    public PavementMaterial? Surface { get; init; }

    public bool? Lighted { get; init; }

    /// <summary>Surveyed longitudinal profile from the first end: at least two points.</summary>
    public IReadOnlyList<ProfileSample> Profile { get; init; } = [];

    /// <summary>Crown slope either side of the centre line, % (default 1).</summary>
    public double? CrownSlopePct { get; init; }

    /// <summary>One-way cross slope, %, positive when the right side (seen from the first end) is lower.</summary>
    public double? CrossSlopePct { get; init; }

    /// <summary>Roughness, International Roughness Index, m/km (pavement ~1.5 good, 3–4 fair; grass ~6).</summary>
    public double? RoughnessIri { get; init; }

    /// <summary>Per-end visual aids and markings, keyed by designator.</summary>
    public IReadOnlyDictionary<string, RunwayEndPackage> EndSettings { get; init; } = new Dictionary<string, RunwayEndPackage>();
}

/// <summary>A profile point: distance from the runway's first end (m) and elevation (ft MSL).</summary>
public sealed record ProfileSample(double DistanceM, double ElevationFt);

/// <summary>Refinements of one landing direction.</summary>
public sealed record RunwayEndPackage
{
    public RunwayMarkingClass? Markings { get; init; }
    public ApproachLightingSystem? Approach { get; init; }

    /// <summary>PAPI units: 4, 2 (APAPI) or 0 (none).</summary>
    public int? PapiUnits { get; init; }

    public double? GlidePathDeg { get; init; }
    public double? DisplacedThresholdM { get; init; }
    public bool? TouchdownZoneLights { get; init; }

    /// <summary>Threshold crossing height of the published approach path, ft (default 50 ft).</summary>
    public double? ThresholdCrossingHeightFt { get; init; }

    /// <summary>Take-offs are made in this direction (false on one-way runways: Lukla 06 is landing only).</summary>
    public bool? Takeoff { get; init; }

    /// <summary>Landings are made in this direction (false: Lukla 24 is take-off only).</summary>
    public bool? Landing { get; init; }
}

/// <summary>
/// The airport packages found in a directory (<c>data/airports</c>): one sub-folder per airport holding an
/// <c>airport.json</c>. Read once at start-up; lookups are by ICAO code (case insensitive).
/// </summary>
public sealed class AirportPackageLibrary
{
    private readonly Dictionary<string, AirportPackage> _packages = new(StringComparer.OrdinalIgnoreCase);

    public static readonly AirportPackageLibrary Empty = new();

    public IReadOnlyCollection<AirportPackage> Packages => _packages.Values;

    /// <summary>Loads every <c>&lt;dir&gt;/*/airport.json</c>; packages that fail to parse are reported and skipped.</summary>
    public static AirportPackageLibrary Load(string directory, Action<string>? log = null)
    {
        var library = new AirportPackageLibrary();
        if (!Directory.Exists(directory))
            return library;
        foreach (var dir in Directory.EnumerateDirectories(directory))
        {
            var path = Path.Combine(dir, "airport.json");
            if (!File.Exists(path))
                continue;
            try
            {
                var package = AirportPackage.Load(path);
                library._packages[package.Icao] = package;
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException)
            {
                log?.Invoke($"Airport package {path}: {e.Message}");
            }
        }
        return library;
    }

    public void Add(AirportPackage package) => _packages[package.Icao] = package;

    public AirportPackage? Find(string icao) => _packages.TryGetValue(icao, out var p) ? p : null;
}
