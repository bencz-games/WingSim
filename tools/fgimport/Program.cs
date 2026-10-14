using System.Globalization;
using WingSim.FgImport;

// fgimport systems <aircraft dir> --fdm <FDE file> --set <-set.xml> [--map <map.json>] --out <dir> [--validation <dir>]
//                  [--name <source name>] [--revision <rev>] [--licence <spdx>] [--rules-hz <hz>]
// Research 14 A2 §3.5. Exit code 0 on success, 1 when the import has errors, 2 on bad arguments.
if (args.Length < 2 || args[0] != "systems")
{
    Console.Error.WriteLine("usage: fgimport systems <aircraft dir> --fdm FDE/x.xml --set x-set.xml [--map map.json] --out <dir> [--validation <dir>] [--name N] [--revision R] [--licence L] [--rules-hz 60]");
    return 2;
}
var options = new ImportOptions { AircraftDirectory = args[1] };
for (int i = 2; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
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
            options.RulesRateHz = double.Parse(Next(), CultureInfo.InvariantCulture);
            break;
        default:
            Console.Error.WriteLine($"unknown option {args[i]}");
            return 2;
    }
}
if (options.FdmFile.Length == 0 || options.SetFile.Length == 0 || options.OutputDirectory.Length == 0)
{
    Console.Error.WriteLine("--fdm, --set and --out are required");
    return 2;
}
if (options.SourceName.Length == 0)
    options.SourceName = Path.GetFileName(Path.GetFullPath(options.AircraftDirectory).TrimEnd('/'));
if (options.Revision.Length == 0 && File.Exists(Path.Combine(options.AircraftDirectory, "revision.txt")))
    options.Revision = File.ReadAllText(Path.Combine(options.AircraftDirectory, "revision.txt")).Trim();

var result = AircraftImporter.Import(options);
foreach (string file in AircraftImporter.Write(result, options))
    Console.WriteLine($"wrote {file}");
var ctx = result.Context;
Console.WriteLine($"{result.Documents.Count} documents, {result.Documents.Sum(d => d.Document.Channels.Sum(c => c.Blocks.Count))} blocks, " +
                  $"{ctx.Issues.Count} issues, {result.Pending.Count} pending inputs, {result.Errors.Count} errors");
foreach (string e in result.Errors)
    Console.Error.WriteLine("error: " + e);
return result.Errors.Count > 0 ? 1 : 0;
