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

## Main types

| Type | File | Role |
|---|---|---|
| `AircraftImporter`, `ImportOptions`, `ImportResult` | `AircraftImporter.cs` | Orchestration: FDM and `-set.xml` reading, two passes (observe, then name), interface and pending analysis, output. |
| `JsbsimImporter` | `JsbsimImporter.cs` | JSBSim XML → blocks, as `FGFCS::Load` and the component constructors read it (including what JSBSim silently ignores). |
| `FgRuleImporter` | `FgRuleImporter.cs` | FlightGear rules → blocks, routed as FlightGear's `configure` chain routes each element. |
| `PropertyListReader` | `PropertyList.cs` | FlightGear PropertyList reading (`include`, `n`, `type`) for initial values, node types (`int`, `long`, `bool` → `interface.json` `types`) and the rule list. |
| `PropertyMapDocument` | `PropertyMap.cs` | `import/fg-property-map.json`: inputs, outputs (one FlightGear property may feed several WingSim variables, e.g. one flap actuator → `surfaces.flap.L.deg` and `.R.deg`; the model's surface and gear animations read these exports), constants, physics subtrees, `renames` (a FlightGear property whose natural bus name belongs to another producer gets its own, e.g. `/engines/engine[0]/state` → `fg.engines.1.state`; listed in `IMPORT.md`), `enumerations` (a string property carried as declared codes, e.g. the FMGC vertical mode). |
| `ImportReport` | `ImportReport.cs` | `IMPORT.md`. |
| `WriterScan` | `AircraftImporter.cs` | Who wrote a pending input in FlightGear (Nasal `setprop`/node handles, cockpit XML, C++ instruments, core). |

Validation against JSBSim: `tools/validation/jsbsim/systems/run_jsbsim.py` (PyPI `jsbsim`, offline).

## Dependencies

`WingSim.Systems`. A tool, not part of the simulator; the tests reference it.

The FlightGear **3D model** (AC3D, model XML, cockpit) has its own converter: `tools/blender/fgconvert`
(`tools/blender/README.md`), which reads the same property names through the package's bus.
