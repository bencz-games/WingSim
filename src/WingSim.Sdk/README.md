# WingSim.Sdk

The **public API for aircraft packages**: the variable bus every component, script, animation, light, HUD item and
input binding talks through, and the base class of package scripts. Keep it small and stable: package scripts
(`data/aircraft/<id>/scripts/*.cs`) compile against this assembly and `WingSim.Core` only.

## Main types

| Type | File | Role |
|---|---|---|
| `VariableBus` | `Variables/VariableBus.cs` | Named `double` variables with unit, owner and description. Register during load, `Freeze`, then read/write by handle (array index, no dictionary, no allocation). The equivalent of the JSBSim property tree / MSFS SimVars / X-Plane datarefs. |
| `VarHandle`, `VariableInfo` | `Variables/VariableBus.cs` | Resolved index; metadata. |
| `AircraftScript` | `Scripting/AircraftScript.cs` | Base class: `OnLoad` (declare/resolve, before freeze), `OnStart`, `OnSimulate(dt)` (240 Hz, deterministic, no allocation), `OnFrame(dt)` (render rate, visual only). |
| `IAircraftContext` | `Scripting/AircraftScript.cs` | What a script gets: `PackageId`, `Variables`, `DefineVar`, `GetVar`, `Log`. |
| `VarRef` | `Scripting/AircraftScript.cs` | Resolved variable for scripts: `.Value`, `.AsBool`. |
| `ExteriorLightSwitches`, `LightingPhase` | `Variables/ExteriorLightSwitches.cs` | Standard exterior-light switch names (`lights.*`) shared by input, start-up presets and packages, with per-phase defaults. |

Standard variable names (`controls.*`, `airdata.*`, `attitude.*`, `motion.*`, `engines.N.*`, `gear.*`, `surfaces.*`,
`weather.*`, `damage.*`) are registered by their producers (see `docs/CODEMAP.md` "Variable bus"); there is no central
catalogue yet (proposed in `docs/research/09-architecture-review.md` step C3).

## Dependencies

`WingSim.Core` only. Referenced by Scripting, FlightDynamics, Simulation, Engine, Game, tests and every package script.

## Where to start reading

`Variables/VariableBus.cs`, then one script: `data/aircraft/b737-max8/scripts/FlightControls.cs`. Package format:
`docs/AIRCRAFT_PACKAGES.md`. Tests: `VariableBusTests`. Planned: a control-block library (`Sdk/Control`: actuator,
kinematic, filter, PID, switch, sensor), doc 09 step F1 / doc 10 P0-5.
