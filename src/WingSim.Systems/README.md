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
| `SystemInterfaceDocument`, `VariableType`, `Enumeration` | `Document/SystemInterface.cs` | `systems/interface.json`: inputs computed from WingSim variables (affine, unit conversion), exports to WingSim, pending inputs (what Nasal produced in FlightGear) with their declared values, the source's node types (`int`, `long`, `bool`) and the string properties carried as codes. |
| `SystemJson` | `Document/SystemJson.cs` | Deterministic reading and writing (one line per expression, condition, table). |
| `SystemGraph` | `Runtime/SystemGraph*.cs` | The runtime: `Register` (refuses a graph output on a variable another producer registered) → `Bind` → `Initialize` → `Step(dt)`; blocks are structs in one array, rate groups per channel, zero allocation per step; event-driven: a deterministic block (no noise, no delay line, no update interval) runs only when a variable it reads changed (every graph write goes through `Store`, which marks the readers; what the rest of the aircraft writes is compared once per step) or when its last run still moved its state or outputs; otherwise running it would rewrite the same bits. `.Jsbsim.cs`: every FGFCS component. `.FgRules.cs`: filter, flip-flop, logic, PID, PI, predictor. |
| `ExpressionProgram` (internal) | `Runtime/ExpressionProgram.cs` | Expressions and conditions compiled to a stack bytecode with JSBSim's and SimGear's arithmetic. |
| `FgPropertyPath`, `FgPropertyNamer` | `Naming/FgPropertyPath.cs` | The FlightGear/JSBSim property path → bus name rule (`engines/engine[0]/n2` → `engines.1.n2`, JSBSim's relative paths under `fdm.`) and units from name suffixes. Shared by every converter of FlightGear data. |

## Semantics kept from the sources

- JSBSim: `RunIC` runs every channel twice before the first step; a channel with `execrate` r runs on frames r, 2r…
  with `dt = r/120` (`FGFCSChannel::Execute`); `simulation/channel-dt` is the running channel's dt (0 in the IC passes).
- Filters start from their previous input (0 after a reset), actuators and sensors pass their first frame through,
  rate limits and hysteresis act from the second; Tustin coefficients as `FGFilter`/`FGActuator`/`FGSensor`.
- FlightGear rules run in a rate group (60 Hz by default; FlightGear runs them per frame), with
  `update-interval-secs` accumulated like `SGSubsystemGroup`.
- Writes into a variable whose source node is an `int`, `long` or `bool` (the `-set.xml`'s `type=`, `interface.json`
  `types`) convert as `SGPropertyNode::setDoubleValue` (`int(x)`/`long(x)` toward zero, `bool` 0/1); comparisons follow
  the declared type too. String properties are numbers on the bus: the map's enumerations give each string its code.
- Known approximations (reported by the importer): a string comparison against a property without an enumeration is
  not imported; random sources use WingSim's deterministic generator; `waypoint_*` uses Vincenty instead of
  GeographicLib; JSBSim's exceptions on malformed booleans or switch indices do not stop the graph.

## Dependencies

`WingSim.Core` (tables: `LookupTable2D`, `LookupTableNd`), `WingSim.Sdk` (the bus; its frozen storage is visible to
this project). Referenced by `WingSim.Simulation` (`AircraftInstance` loads a package's graphs: `package.json`
`systems`), `tools/fgimport` and the tests.

## Where to start reading

`Runtime/SystemGraph.cs` (life cycle and rates), then `Runtime/SystemGraph.Jsbsim.cs`. Format: `docs/AIRCRAFT_PACKAGES.md`
"Systems". Tests: `tests/WingSim.Tests/Systems/`.
