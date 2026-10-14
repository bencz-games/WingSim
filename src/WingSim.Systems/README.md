# WingSim.Systems

**Data-defined aircraft systems** (research 14 A2): the `wingsim.systems/1` graph format a package keeps in
`systems/*.json`, and the runtime that executes it on the variable bus at the fixed step. The graphs are imported from
JSBSim `<system>` files and FlightGear property rules by `tools/fgimport`; the runtime reproduces JSBSim's and
FlightGear's discrete laws operation by operation, so the imported A320 systems give the same bits as JSBSim
(`tests/WingSim.Tests/Systems/A320ImportValidationTests`).

## Main types

| Type | File | Role |
|---|---|---|
| `SystemDocument`, `ChannelSpec`, `BlockSpec` | `Document/SystemDocument.cs` | One systems file: channels with their `execrate`, blocks in source order (JSBSim components and FlightGear rules), declared properties. |
| `Param`, `Expr`, `TableSpec`, `JsbCondition`, `FgValue`, `FgCondition` | `Document/Values.cs` | Parameters (number or variable), expressions (JSBSim functions, FlightGear expressions), JSBSim tables (1D/2D/nested), JSBSim and FlightGear conditions, FlightGear value lists. |
| `SystemInterfaceDocument` | `Document/SystemInterface.cs` | `systems/interface.json`: inputs computed from WingSim variables (affine, unit conversion), exports to WingSim, pending inputs (what Nasal produced in FlightGear) with their declared values. |
| `SystemJson` | `Document/SystemJson.cs` | Deterministic reading and writing (one line per expression, condition, table). |
| `SystemGraph` | `Runtime/SystemGraph*.cs` | The runtime: `Register` → `Bind` → `Initialize` → `Step(dt)`; blocks are structs in one array, rate groups per channel, zero allocation per step. `.Jsbsim.cs`: every FGFCS component. `.FgRules.cs`: filter, flip-flop, logic, PID, PI, predictor. |
| `ExpressionProgram` (internal) | `Runtime/ExpressionProgram.cs` | Expressions and conditions compiled to a stack bytecode with JSBSim's and SimGear's arithmetic. |
| `FgPropertyPath`, `FgPropertyNamer` | `Naming/FgPropertyPath.cs` | The FlightGear/JSBSim property path → bus name rule (`engines/engine[0]/n2` → `engines.1.n2`, JSBSim's relative paths under `fdm.`) and units from name suffixes. Shared by every converter of FlightGear data. |

## Semantics kept from the sources

- JSBSim: `RunIC` runs every channel twice before the first step; a channel with `execrate` r runs on frames r, 2r…
  with `dt = r/120` (`FGFCSChannel::Execute`); `simulation/channel-dt` is the running channel's dt (0 in the IC passes).
- Filters start from their previous input (0 after a reset), actuators and sensors pass their first frame through,
  rate limits and hysteresis act from the second; Tustin coefficients as `FGFilter`/`FGActuator`/`FGSensor`.
- FlightGear rules run in a rate group (60 Hz by default; FlightGear runs them per frame), with
  `update-interval-secs` accumulated like `SGSubsystemGroup`.
- Known approximations (reported by the importer): FlightGear string comparisons are numeric; property types (int,
  bool) are applied to comparisons only; random sources use WingSim's deterministic generator; `waypoint_*` uses
  Vincenty instead of GeographicLib; JSBSim's exceptions on malformed booleans or switch indices do not stop the graph.

## Dependencies

`WingSim.Core` (tables: `LookupTable2D`, `LookupTableNd`), `WingSim.Sdk` (the bus; its frozen storage is visible to
this project). Referenced by `WingSim.Simulation` (`AircraftInstance` loads a package's graphs: `package.json`
`systems`), `tools/fgimport` and the tests.

## Where to start reading

`Runtime/SystemGraph.cs` (life cycle and rates), then `Runtime/SystemGraph.Jsbsim.cs`. Format: `docs/AIRCRAFT_PACKAGES.md`
"Systems". Tests: `tests/WingSim.Tests/Systems/`.
