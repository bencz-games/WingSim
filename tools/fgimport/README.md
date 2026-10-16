# tools/fgimport

Imports the **systems of a FlightGear aircraft** into a WingSim package (research 14 A2 §3.5): the JSBSim `<system>`
files its FDM loads and the property-rule files (`<autopilot>`, `<property-rule>`) its `-set.xml` lists become
`systems/*.json` graphs (`WingSim.Systems`), named on the bus by `FgPropertyPath`, joined to WingSim through the
package's property map. Nothing runs Nasal: the report lists every input that only Nasal (or the FlightGear core)
produced, by file and workstream, for the C# rewrite.

```bash
dotnet run --project tools/fgimport -- systems assets/aircraft/FlightGear/A320-family \
    --fdm FDE/A320-200-CFM.xml --set A320-200-CFM-set.xml \
    --map data/aircraft/a320-214/import/fg-property-map.json \
    --out data/aircraft/a320-214/systems --validation tests/WingSim.Tests/Data/A320Systems
```

Output: one `<file>.json` per source file, `interface.json` (inputs and exports through the map, pending inputs with
FlightGear's initial values and their writers), `IMPORT.md` (coverage by component and construct, what was not
translated, the Nasal list) and, with `--validation`, the manifest of the JSBSim comparison. Deterministic: the same
sources give byte-identical files (`FgImportTests.ImportIsIdempotent`). Exit code 1 when the import has errors (a graph
write onto a property the map computes from WingSim, a graph write whose bus name is a variable the map names as
WingSim's without a rename, a bus-name collision, a string comparison against an unknown enumeration value).

## Sounds (research 14 E2 §4.2)

`fgimport sounds` reads the aircraft's sound XML as SimGear does (`SGXmlSound::init`: condition, property, modes,
volume and pitch lists, position, cone, distances, `delay-sec`) and writes `wingsim.sounds/1` files into the package
(`sounds/fg/*.json`), its WAV files as FLAC, `SOUNDS-IMPORT.md` and `CREDITS.md`. Property names come from the systems
import's namer, so a sound reads the same bus variable as the graph; FlightGear's view logic becomes WingSim's spaces
(exterior, cockpit, cabin); a sound whose input only Nasal or the FlightGear core produced is imported disabled and
listed. `--overlay` names the package's own sound file: sounds it disables or replaces are counted as superseded and
their files are not copied. `--datum-x/--datum-z` move FlightGear's model origin to the package datum.

```bash
dotnet run --project tools/fgimport -- sounds assets/aircraft/FlightGear/A320-family \
    --fdm FDE/A320-200-CFM.xml --set A320-200-CFM-set.xml \
    --map data/aircraft/a320-214/import/fg-property-map.json --package data/aircraft/a320-214 \
    --datum-x 18.8029 --datum-z 0.181 --spaces exterior,cockpit,cabin --overlay sounds/a320.json
```

`fgimport convert <aircraft> --package <dir> files…` copies recordings of an aircraft whose sound XML is not imported
(the 737 MAX 8 uses a few of the FlightGear 737-800's) as FLAC with the same credits and source hash.

## Main types

| Type | File | Role |
|---|---|---|
| `AircraftImporter`, `ImportOptions`, `ImportResult` | `AircraftImporter.cs` | Orchestration: FDM and `-set.xml` reading, two passes (observe, then name), interface and pending analysis, output. |
| `JsbsimImporter` | `JsbsimImporter.cs` | JSBSim XML → blocks, as `FGFCS::Load` and the component constructors read it (including what JSBSim silently ignores). |
| `FgRuleImporter` | `FgRuleImporter.cs` | FlightGear rules → blocks, routed as FlightGear's `configure` chain routes each element. |
| `PropertyListReader` | `PropertyList.cs` | FlightGear PropertyList reading (`include`, `n`, `type`) for initial values, node types (`int`, `long`, `bool` → `interface.json` `types`) and the rule list. |
| `PropertyMapDocument` | `PropertyMap.cs` | `import/fg-property-map.json`: inputs, outputs (one FlightGear property may feed several WingSim variables, e.g. one flap actuator → `surfaces.flap.L.deg` and `.R.deg`; the model's surface and gear animations read these exports), constants, physics subtrees, `renames` (a FlightGear property whose natural bus name belongs to another producer gets its own, e.g. `/engines/engine[0]/state` → `fg.engines.1.state`; listed in `IMPORT.md`), `enumerations` (a string property carried as declared codes, e.g. the FMGC vertical mode). |
| `ImportReport` | `ImportReport.cs` | `IMPORT.md`. |
| `SoundImporter`, `SoundImportOptions` | `SoundImporter.cs` | `fgimport sounds` and `fgimport convert`: sound XML → `wingsim.sounds/1`, WAV → FLAC (`WingSim.Audio.Codecs.FlacEncoder`), spaces, overlay superseding, report and credits. |
| `ScriptConverter`, `ScriptOptions`, `ScriptConversion` | `ScriptConverter.cs` | `fgimport script`: a JSBSim script → a WingSim scenario, with the list of what was not converted. |
| `WriterScan` | `AircraftImporter.cs` | Who wrote a pending input in FlightGear (Nasal `setprop`/node handles, cockpit XML, C++ instruments, core). |

Validation against JSBSim: `tools/validation/jsbsim/systems/run_jsbsim.py` (PyPI `jsbsim`, offline).

## JSBSim scripts → scenarios (`fgimport script`)

```bash
dotnet run --project tools/fgimport -- script path/to/script.xml --package data/aircraft/b737-max8 \
    [--jsbsim-root references/jsbsim] [--air-start approach|cruise] --out my.scenario.json
```

Converts a JSBSim script (`FGScript`) into a `wingsim.scenario/1` file (research 14 A1 §4.2, FECHA 3.3;
`ScriptConverter`, `ScriptOptions`, `ScriptConversion` in `ScriptConverter.cs`). Kept from `FGScript::RunScript`: an
event fires on its condition's rising edge (once, or again after a falling edge when `persistent`), `delay` becomes
`after` the event with the same condition (or an action-less trigger event), FG_STEP is `set`, FG_RAMP is `ramp`, the
run's end is the end condition, `<output>` properties are the record. JSBSim's own properties map to WingSim's
host-standard variables (elevator and rudder change sign: JSBSim's are nose down and nose left; an engine's start lever
is `propulsion/cutoff_cmd` on `propulsion/active_engine`; `gear/unit[i]/WOW` matches the JSBSim aircraft's contacts to
the package's `gear.strut` legs by position). The initial condition at rest on the ground is the package's `runway` start
state (JSBSim has no parking brake, so the scenario releases WingSim's); in the air, `--air-start` names the state. What
has no equivalent (FG_EXP, FG_DELTA, `<function>` values, `continuous`, tests against properties, time upper bounds,
unmapped or script-local properties, `<output>` groups) is left out and listed in the file's header and on the console.
Test: `JsbsimScriptConverterTests` (the V1 cut written for JSBSim's 737 flies bit for bit like the hand-written scenario).

## Dependencies

`WingSim.Systems`, `WingSim.Audio` (the sound format and the FLAC encoder). A tool, not part of the simulator; the tests
reference it.

The FlightGear **3D model** (AC3D, model XML, cockpit) has its own converter: `tools/blender/fgconvert`
(`tools/blender/README.md`), which reads the same property names through the package's bus.
