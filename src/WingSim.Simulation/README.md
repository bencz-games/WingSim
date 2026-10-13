# WingSim.Simulation

Orchestration of a simulated aircraft: the fixed-step clock, one aircraft's runtime (package + bus + scripts +
flight model + rigid-body state), placement and trimmed starts, and the session's weather director. No MonoGame.

Today the **loop itself** (accumulate frame time, step N times, freeze on crash/pause) is driven from
`WingSim.Game/WingSimGame.Update`; moving it here as a `SimulationSession` is step D1 of
`docs/research/09-architecture-review.md`.

## Main types

| Type | File | Role |
|---|---|---|
| `FixedStepClock` | `FixedStepClock.cs` | Real time → whole 1/240 s steps, interpolation `Alpha`, spiral-of-death cap. |
| `AircraftEntity` | `AircraftEntity.cs` | One aircraft. `Step(dt)` = scripts → `AircraftFlightModel.BeginStep` → `RigidBodyIntegrator.Step` (RK4) → `EndStep`. Also the placement API (`PlaceOnGround`, `PlaceInAir`, `SetColdAndDark`, `GearBase`, `CgForNoseGearAt`). |
| `AircraftPlacement` (internal) | `AircraftPlacement.cs` | Initial conditions (JSBSim `FGInitialCondition` + the `FGTrim` driver): slope-aware ground placement with quasi-static settle; trimmed flight with `TrimSolver`, the package systems settled first and the control law inverted so the cockpit controls hold the trim. In this layer because it runs the package scripts. Gear geometry comes from the gear components. |
| `AircraftInstance` | `AircraftInstance.cs` | Package runtime: registers package variables, lets components bind, compiles/loads scripts, validates animation and light variables, freezes the bus. |
| `ExteriorLightSwitches`, `LightingPhase` | `ExteriorLightSwitches.cs` | Standard light-switch variable names and per-phase defaults. |
| `WeatherDirector` | `Weather/WeatherDirector.cs` | Owns the session's `WeatherSystem`; scenario transitions in sim time; real-weather polling. |
| `AviationWeatherSource` | `Weather/AviationWeatherSource.cs` | `IRealWeatherSource` over aviationweather.gov (METAR/TAF, bulk CSV) and Open-Meteo winds aloft, with disk cache and rate limits. |

## Dependencies

`WingSim.Core`, `Physics`, `Environment`, `World`, `Aircraft`, `Sdk`, `Scripting`. Referenced by Engine, Game, tests.

## Where to start reading

`AircraftEntity.Step` (the whole step in 10 lines), then `AircraftEntity.PlaceInAir`. The test harness that drives an
entity without the game: `tests/WingSim.Tests/SimHarness.cs`.
