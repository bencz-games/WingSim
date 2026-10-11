using System.Diagnostics;
using System.Globalization;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;
using WingSim.World.Airports.Osm;

// Airport data tool (workstream W3). The simulator downloads and compiles the same data on first use;
// this tool does it ahead of time and prints what a layout looks like, for checking against charts.
//
//   airport-tool download [dir]            download the OurAirports CSV files (default: user data dir)
//   airport-tool build [csvdir] [out]      compile airports.wsad from the CSV files
//   airport-tool info <code>               database record, runways and the generated layout
//   airport-tool osm <code>                fetch (or read the cached) OSM extract and summarise it
//   airport-tool near <lat> <lon> <km>     airports around a point
static void Log(string s) => Console.WriteLine(s);

if (args.Length == 0)
{
    Console.WriteLine("usage: airport-tool download|build|info|osm|near …");
    return 1;
}

var inv = CultureInfo.InvariantCulture;
switch (args[0])
{
    case "download":
        AirportDataStore.Download(args.Length > 1 ? args[1] : AirportDataStore.AirportsDirectory, Log);
        return 0;
    case "build":
    {
        string dir = args.Length > 1 ? args[1] : AirportDataStore.AirportsDirectory;
        string output = args.Length > 2 ? args[2] : Path.Combine(AirportDataStore.AirportsDirectory, AirportDataStore.DatabaseFileName);
        var sw = Stopwatch.StartNew();
        var db = AirportDatabaseBuilder.BuildFromDirectory(dir);
        using (var file = File.Create(output))
            db.Write(file);
        Console.WriteLine($"{db.Count} airports, {db.RunwayCount} runways → {output} ({new FileInfo(output).Length / 1024} KiB, {sw.ElapsedMilliseconds} ms)");
        sw.Restart();
        var loaded = AirportDatabase.Load(output);
        Console.WriteLine($"Reload: {sw.ElapsedMilliseconds} ms, {loaded.Count} airports");
        return 0;
    }
    case "near":
    {
        var db = AirportDataStore.Open(Log) ?? throw new InvalidOperationException("No airport database.");
        var list = new List<int>();
        double lat = double.Parse(args[1], inv), lon = double.Parse(args[2], inv), km = double.Parse(args[3], inv);
        db.FindNear(lat, lon, km * 1000, list);
        foreach (int i in list.OrderBy(i => AirportDatabase.Distance(lat, lon, db.PositionOf(i).LatitudeDeg, db.PositionOf(i).LongitudeDeg)))
        {
            var a = db.GetAirport(i);
            Console.WriteLine($"{a.Code,-8} {a.Type,-14} {AirportDatabase.Distance(lat, lon, a.LatitudeDeg, a.LongitudeDeg) / 1000,6:0.0} km  {a.Name}");
        }
        return 0;
    }
    case "info":
    case "osm":
    {
        var db = AirportDataStore.Open(Log) ?? throw new InvalidOperationException("No airport database.");
        int index = db.Find(args[1]);
        if (index < 0)
        {
            Console.WriteLine($"Unknown airport {args[1]}");
            return 1;
        }
        var airport = db.GetAirport(index);
        var runways = db.GetRunways(index);
        Console.WriteLine($"{airport.Code} {airport.Name} ({airport.Type}) {airport.LatitudeDeg:0.000000} {airport.LongitudeDeg:0.000000} elev {airport.ElevationFt} ft var {airport.MagneticVariationDeg:0.0}°");
        foreach (var r in runways)
            Console.WriteLine($"  {r.Le.Ident}/{r.He.Ident} {r.LengthFt} × {r.WidthFt} ft {r.SurfaceCode} ({r.Surface}) lit {r.Lighted} closed {r.Closed} ils {r.Le.Ils}/{r.He.Ils} displaced {r.Le.DisplacedThresholdFt}/{r.He.DisplacedThresholdFt}");
        OsmData? osm = null;
        using var client = new OverpassClient();
        if (args[0] == "osm" || args.Contains("--osm"))
        {
            var box = AirportStreaming.OsmBox(airport, runways);
            osm = client.GetAsync(airport.Code, box, Log, CancellationToken.None).GetAwaiter().GetResult();
        }
        else
        {
            osm = client.TryLoadCached(airport.Code);
        }
        var sw = Stopwatch.StartNew();
        var packages = WingSim.World.Airports.Packages.AirportPackageLibrary.Load(Path.Combine(Directory.GetCurrentDirectory(), "data", "airports"), Log);
        var package = packages.Find(airport.Code);
        if (package is not null)
            Console.WriteLine($"Package: data/airports/{package.Icao}");
        var layout = AirportLayoutFactory.Build(airport, runways, osm, null, package);
        long buildMs = sw.ElapsedMilliseconds;
        sw.Restart();
        var lights = AirportLightingGenerator.Generate(layout);
        Console.WriteLine($"Layout ({buildMs} ms, lights {sw.ElapsedMilliseconds} ms): field {layout.FieldElevation:0.0} m, OSM {(osm is null ? "none" : osm.Timestamp)}");
        foreach (var r in layout.Runways)
        {
            Console.WriteLine($"  {r.Runway.Name}: hdg {r.Runway.Heading * 180 / Math.PI:000.0}°T {r.Runway.Length:0} × {r.Runway.Width:0} m {r.Surface} lit {r.Lighted} " +
                              $"{r.Primary.Markings}/{r.Reciprocal.Markings} ALS {r.Primary.Approach}/{r.Reciprocal.Approach} disp {r.Primary.DisplacedThreshold:0}/{r.Reciprocal.DisplacedThreshold:0} " +
                              $"elev {r.PrimaryEndHeight:0.0}/{r.ReciprocalEndHeight:0.0}");
        }
        var f = layout.Features;
        Console.WriteLine($"  taxiways {f.Taxiways.Count} (+{layout.Taxiways.Count} synthesised), aprons {f.Aprons.Count} (+{layout.Aprons.Count}), stands {f.Stands.Count}, holding {f.HoldingPoints.Count}, buildings {f.Buildings.Count}, boundary {f.Boundary.Count}");
        Console.WriteLine($"  surface: {layout.Surface.Pieces.Count} pieces, {layout.Surface.Vertices.Count} vertices, {layout.Surface.Indices.Count / 3} triangles, fillets {layout.Surface.Fillets.Count}, holding bars {layout.Surface.HoldingBars.Count}");
        Console.WriteLine($"  lights: {lights.Count} ({string.Join(", ", lights.GroupBy(l => l.Function).Select(g => $"{g.Key} {g.Count()}"))})");
        return 0;
    }
    default:
        Console.WriteLine($"Unknown command {args[0]}");
        return 1;
}
