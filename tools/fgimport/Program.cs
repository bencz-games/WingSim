using System.Globalization;
using WingSim.Audio.Document;
using WingSim.FgImport;

// fgimport systems <aircraft dir> --fdm <FDE file> --set <-set.xml> [--map <map.json>] --out <dir> [--validation <dir>]
//                  [--name <source name>] [--revision <rev>] [--licence <spdx>] [--rules-hz <hz>]
// fgimport sounds  <aircraft dir> --fdm … --set … [--map …] --package <package dir> [--out sounds/fg] [--sound-map <map.json>]
//                  [--datum-x <m>] [--datum-z <m>] [--spaces exterior,cockpit,cabin] [--overlay <package sound file>]…
// fgimport convert <aircraft dir> --package <package dir> [--out sounds/fg] [--name N] [--revision R] [--licence L] <file.wav>…
//                  (recordings of an aircraft whose sound XML the package does not import: FLAC copies and their credits)
// fgimport script <script.xml> --package <data/aircraft/id> [--jsbsim-root <dir>] [--air-start approach|cruise] --out <file>
// A JSBSim script → a WingSim scenario (research 14 A1 §4.2, FECHA 3.3); what has no equivalent is listed.
// Research 14 A2 §3.5 and E2 §4.2. Exit code 0 on success, 1 when the import has errors, 2 on bad arguments.
if (args.Length >= 2 && args[0] == "script")
    return ScriptCommand(args);
if (args.Length >= 2 && args[0] == "convert")
    return SoundImporter.ConvertCommand(args);
if (args.Length < 2 || args[0] is not ("systems" or "sounds"))
{
    Console.Error.WriteLine("usage: fgimport systems <aircraft dir> --fdm FDE/x.xml --set x-set.xml [--map map.json] --out <dir> [--validation <dir>] [--name N] [--revision R] [--licence L] [--rules-hz 60]");
    Console.Error.WriteLine("       fgimport sounds <aircraft dir> --fdm FDE/x.xml --set x-set.xml [--map map.json] --package <dir> [--out sounds/fg] [--sound-map map.json] [--datum-x M] [--datum-z M] [--spaces exterior,cockpit] [--overlay sounds/x.json]");
    Console.Error.WriteLine("       fgimport script <script.xml> --package <data/aircraft/id> [--jsbsim-root <dir>] [--air-start approach|cruise] --out <file.scenario.json>");
    return 2;
}
bool sounds = args[0] == "sounds";
var options = new ImportOptions { AircraftDirectory = args[1] };
var soundOptions = new SoundImportOptions { Systems = options };
for (int i = 2; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
    double Number() => double.Parse(Next(), CultureInfo.InvariantCulture);
    switch (args[i])
    {
        case "--fdm":
            options.FdmFile = Next();
            break;
        case "--set":
            options.SetFile = Next();
            break;
        case "--map":
            options.MapFile = Next();
            break;
        case "--out" when sounds:
            soundOptions.OutputFolder = Next();
            break;
        case "--out":
            options.OutputDirectory = Next();
            break;
        case "--validation":
            options.ValidationDirectory = Next();
            break;
        case "--name":
            options.SourceName = Next();
            break;
        case "--revision":
            options.Revision = Next();
            break;
        case "--licence":
            options.Licence = Next();
            break;
        case "--rules-hz":
            options.RulesRateHz = Number();
            break;
        case "--package" when sounds:
            soundOptions.PackageDirectory = Next();
            break;
        case "--sound-map" when sounds:
            soundOptions.SoundMapFile = Next();
            break;
        case "--datum-x" when sounds:
            soundOptions.DatumX = Number();
            break;
        case "--datum-z" when sounds:
            soundOptions.DatumZ = Number();
            break;
        case "--overlay" when sounds:
            soundOptions.Overlays.Add(Next());
            break;
        case "--spaces" when sounds:
            soundOptions.Spaces.Clear();
            foreach (string s in Next().Split(','))
                soundOptions.Spaces.Add(Enum.Parse<SoundSpace>(s, ignoreCase: true));
            break;
        default:
            Console.Error.WriteLine($"unknown option {args[i]}");
            return 2;
    }
}
if (options.FdmFile.Length == 0 || options.SetFile.Length == 0 || (!sounds && options.OutputDirectory.Length == 0) || (sounds && soundOptions.PackageDirectory.Length == 0))
{
    Console.Error.WriteLine(sounds ? "--fdm, --set and --package are required" : "--fdm, --set and --out are required");
    return 2;
}
if (options.SourceName.Length == 0)
    options.SourceName = Path.GetFileName(Path.GetFullPath(options.AircraftDirectory).TrimEnd('/'));
if (options.Revision.Length == 0 && File.Exists(Path.Combine(options.AircraftDirectory, "revision.txt")))
    options.Revision = File.ReadAllText(Path.Combine(options.AircraftDirectory, "revision.txt")).Trim();

if (sounds)
{
    var soundResult = SoundImporter.Run(soundOptions);
    int total = soundResult.Documents.Values.Sum(d => d.Sounds.Count);
    int enabled = soundResult.Documents.Values.Sum(d => d.Sounds.Count(s => s.Enabled));
    foreach (string file in soundResult.Documents.Keys)
        Console.WriteLine($"wrote {Path.Combine(soundOptions.OutputFolder, file)}");
    Console.WriteLine($"{total} sounds ({enabled} enabled), {soundResult.Files.Count} sound files");
    foreach (string e in soundResult.Errors)
        Console.Error.WriteLine("error: " + e);
    return soundResult.Errors.Count > 0 ? 1 : 0;
}

var result = AircraftImporter.Import(options);
foreach (string file in AircraftImporter.Write(result, options))
    Console.WriteLine($"wrote {file}");
var ctx = result.Context;
Console.WriteLine($"{result.Documents.Count} documents, {result.Documents.Sum(d => d.Document.Channels.Sum(c => c.Blocks.Count))} blocks, " +
                  $"{ctx.Issues.Count} issues, {result.Pending.Count} pending inputs, {result.Errors.Count} errors");
foreach (string e in result.Errors)
    Console.Error.WriteLine("error: " + e);
return result.Errors.Count > 0 ? 1 : 0;

static int ScriptCommand(string[] args)
{
    var options = new ScriptOptions { ScriptFile = args[1] };
    string output = "";
    for (int i = 2; i < args.Length; i++)
    {
        string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
        switch (args[i])
        {
            case "--package":
                options.PackageDirectory = Next();
                break;
            case "--jsbsim-root":
                options.JsbsimRoot = Next();
                break;
            case "--air-start":
                options.AirStart = Next();
                break;
            case "--out":
                output = Next();
                break;
            default:
                Console.Error.WriteLine($"unknown option {args[i]}");
                return 2;
        }
    }
    if (options.PackageDirectory.Length == 0 || output.Length == 0)
    {
        Console.Error.WriteLine("--package and --out are required");
        return 2;
    }
    var conversion = ScriptConverter.Convert(options);
    File.WriteAllText(output, conversion.Json);
    Console.WriteLine($"wrote {output}");
    foreach (string item in conversion.NotConverted)
        Console.WriteLine("not converted: " + item);
    return 0;
}
