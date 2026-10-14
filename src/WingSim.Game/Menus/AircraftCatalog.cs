using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.MassBalance;
using WingSim.FlightDynamics.Performance;
using WingSim.FlightDynamics.Propulsion;
using WingSim.Packages;

namespace WingSim.Game.Menus;

/// <summary>
/// One installed aircraft as the selection screen shows it: identity from the validated manifest, the mass
/// model's stations and tanks for the payload and fuel editor, or the reason it cannot be flown.
/// </summary>
public sealed class AircraftEntry
{
    private readonly MassDefinition? _mass;
    private string[] _tankLabels = [];

    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Category { get; init; } = "";
    public string? Manufacturer { get; init; }
    public string? Description { get; init; }
    public string Version { get; init; } = "";

    /// <summary>Absolute path of the package thumbnail, if it declares one.</summary>
    public string? ThumbnailPath { get; init; }

    /// <summary>First line of the package CREDITS.md (licence and author).</summary>
    public string? Credits { get; init; }

    public MassDefinition? Mass
    {
        get => _mass;
        init
        {
            _mass = value;
            if (value is null)
                return;
            Sheet = new LoadSheet(value);
            FuelCapacity = value.Tanks.Sum(t => t.Capacity);
            DefaultFuel = value.Tanks.Sum(t => Math.Min(t.Initial, t.Capacity));
            _tankLabels = value.Tanks.Select(t => t.Label.Length > 0 ? t.Label : MenuLookup.Title(t.Name)).ToArray();
        }
    }

    /// <summary>The package's load sheet (fill order, CG envelope, weight and imbalance limits), null without a mass model.</summary>
    public LoadSheet? Sheet { get; private set; }

    /// <summary>Take-off performance calculator (package <c>performance.json</c> + its engines), or null without data.</summary>
    public TakeoffPerformanceModel? Takeoff { get; init; }

    /// <summary>Load error (invalid package): listed but not selectable.</summary>
    public string? Error { get; init; }

    public bool Flyable => Error is null;

    /// <summary>Total tank capacity, kg.</summary>
    public double FuelCapacity { get; private set; }

    /// <summary>Package fuel load (the tanks' initial contents), kg.</summary>
    public double DefaultFuel { get; private set; }

    /// <summary>The manufacturer's name of tank <paramref name="index"/> (its <c>label</c>, or its name as a title).</summary>
    public string TankLabel(int index) => _tankLabels[index];

    /// <summary>Category as a title ("airliner" → "Airliner", "awacs" → "AWACS"), computed once.</summary>
    public string CategoryLabel => _categoryLabel ??= LabelOf(Category);

    private string? _categoryLabel;

    private static string LabelOf(string category) => category switch
    {
        "" => "Aircraft",
        "ga" => "General aviation",
        "awacs" => "AWACS",
        "aew" => "Airborne early warning",
        _ when category.Length <= 3 => category.ToUpperInvariant(),
        _ => char.ToUpperInvariant(category[0]) + category[1..],
    };

    /// <summary>Gross mass, fuel and CG (body x, y; m) of the set-up's load. Allocation free.</summary>
    public (double Gross, double Fuel, double CgX, double CgY) Loading(FlightSetup setup)
    {
        if (Sheet is not { } sheet)
            return (0, 0, 0, 0);
        Span<double> payload = stackalloc double[sheet.Definition.Payload.Count];
        Span<double> fill = stackalloc double[sheet.TankCount];
        PayloadOf(setup, payload);
        TankFill(setup, fill);
        var c = sheet.Condition(payload, fill);
        double fuel = 0;
        foreach (double f in fill)
            fuel += f;
        return (c.Mass, fuel, c.CgX, c.CgY);
    }

    /// <summary>Payload per station (<c>mass.payload</c> order) of the set-up: its edits, else the package's.</summary>
    public void PayloadOf(FlightSetup setup, Span<double> payload)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (_mass is not { } m)
            return;
        for (int i = 0; i < m.Payload.Count; i++)
            payload[i] = setup.Payload.TryGetValue(m.Payload[i].Name, out double v) ? v : m.Payload[i].Mass;
    }

    /// <summary>
    /// Content of each tank, kg, for the set-up: the package's initial fuel, or the standard fill order for the set-up's
    /// fraction of the capacity, with the set-up's custom tank values on top. Allocation free.
    /// </summary>
    public void TankFill(FlightSetup setup, Span<double> fill)
    {
        ArgumentNullException.ThrowIfNull(setup);
        if (_mass is not { } m || Sheet is not { } sheet)
            return;
        var tanks = m.Tanks;
        if (setup.FuelFraction is { } f)
        {
            sheet.StandardFill(Math.Clamp(f, 0, 1) * FuelCapacity, fill);
        }
        else
        {
            for (int i = 0; i < tanks.Count; i++)
                fill[i] = Math.Min(tanks[i].Initial, tanks[i].Capacity);
        }
        if (setup.FuelTanks.Count == 0)
            return;
        for (int i = 0; i < tanks.Count; i++)
        {
            if (setup.FuelTanks.TryGetValue(tanks[i].Name, out double kg))
                fill[i] = Math.Clamp(kg, 0, tanks[i].Capacity);
        }
    }

    /// <summary>Content of each tank for the set-up (a new array: load time only).</summary>
    public double[] TankFill(FlightSetup setup)
    {
        var fill = new double[_mass?.Tanks.Count ?? 0];
        TankFill(setup, fill);
        return fill;
    }

    /// <summary>Trip fuel of the load sheet: <paramref name="planned"/>, else two thirds of the fuel load (a typical trip share of the block fuel [est]), at most the usable fuel.</summary>
    public double TripFuel(double? planned, ReadOnlySpan<double> fill)
    {
        if (_mass is not { } m)
            return 0;
        double total = 0, usable = 0;
        for (int i = 0; i < m.Tanks.Count; i++)
        {
            total += fill[i];
            usable += Math.Max(0, fill[i] - m.Tanks[i].Unusable);
        }
        return Math.Clamp(planned ?? 2.0 / 3.0 * total, 0, usable);
    }
}

/// <summary>The installed aircraft packages, validated the way the simulator loads them.</summary>
public static class AircraftCatalog
{
    public static IReadOnlyList<AircraftEntry> Scan(string root)
    {
        var list = new List<AircraftEntry>();
        foreach (string id in AircraftPackage.FindInstalled(root))
        {
            try
            {
                var package = AircraftPackage.Load(Path.Combine(root, id));
                var manifest = package.Manifest;
                MassDefinition? mass = null;
                TakeoffPerformanceModel? takeoff = null;
                if (manifest.FlightModel is { } fm)
                {
                    var flightModel = FlightDynamicsModel.Load(Path.Combine(package.Directory, fm));
                    mass = flightModel.Document.Mass;
                    var engines = flightModel.Components.OfType<TurbofanComponent>().ToArray();
                    if (package.Performance?.Takeoff is { } performance && engines.Length > 0)
                        takeoff = TakeoffPerformanceModel.Create(performance, engines);
                }
                string creditsPath = Path.Combine(package.Directory, manifest.Credits);
                string? credits = File.Exists(creditsPath) ? CreditLine(File.ReadAllText(creditsPath)) : null;
                list.Add(new AircraftEntry
                {
                    Id = id,
                    Name = manifest.Name,
                    Category = manifest.Category,
                    Manufacturer = manifest.Manufacturer,
                    Description = manifest.Description,
                    Version = manifest.Version,
                    ThumbnailPath = manifest.Thumbnail is { } t ? Path.Combine(package.Directory, t) : null,
                    Credits = credits,
                    Mass = mass,
                    Takeoff = takeoff,
                });
            }
            // A broken package must not take the menu down: it is listed with its error instead.
            catch (Exception ex) when (ex is PackageException or IOException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
            {
                list.Add(new AircraftEntry { Id = id, Name = id, Error = ex.Message });
            }
        }
        return list;
    }

    /// <summary>
    /// "Model: author · licence" from a package's CREDITS.md: the first bold name (<c>**…**</c>) and the first
    /// licence identifier (CC-BY-x.y, CC0, MIT, GPL…). Null when neither is found.
    /// </summary>
    public static string? CreditLine(string credits)
    {
        ArgumentNullException.ThrowIfNull(credits);
        string? author = null;
        int a = credits.IndexOf("**", StringComparison.Ordinal);
        if (a >= 0)
        {
            int b = credits.IndexOf("**", a + 2, StringComparison.Ordinal);
            if (b > a + 2)
                author = credits[(a + 2)..b].Trim();
        }
        var licence = System.Text.RegularExpressions.Regex.Match(credits,
            @"\b(CC[- ]BY(?:[- ](?:SA|NC|ND))*[- ]\d\.\d|CC0(?:[- ]1\.0)?|MIT|Apache[- ]2\.0|GPL-?\d(?:\.\d)?|public domain)\b",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        string? id = licence.Success ? licence.Value.Replace(' ', '-') : null;
        return (author, id) switch
        {
            ({ } who, { } lic) => $"Model: {who} · {lic}",
            ({ } who, null) => $"Model: {who}",
            (null, { } lic) => lic,
            _ => null,
        };
    }

    /// <summary>The entry with <paramref name="id"/>, or null (a loop: called every frame).</summary>
    public static AircraftEntry? Find(IReadOnlyList<AircraftEntry> list, string? id)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Id, id, StringComparison.Ordinal))
                return list[i];
        }
        return null;
    }
}
