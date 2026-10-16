# WingSim.Simulation

Orchestration of a simulated aircraft: the fixed-step clock, one aircraft's runtime (package + bus + scripts +
flight model + rigid-body state), placement and trimmed starts, and the session's weather director. No MonoGame.

The **simulation loop** is `SimulationSession`: the game (`WingSimGame.Update`), the headless `--sim-seconds` runs and
tests drive the same object, so what a step is and when the simulation holds still is defined once.

## Main types

| Type | File | Role |
|---|---|---|
| `SimulationSession` | `SimulationSession.cs` | The loop: frame time → fixed steps of the flown aircraft, hold while paused / held by the host / crashed, `Alpha` for rendering, `StepOnce` for headless runs. |
| `FixedStepClock` | `FixedStepClock.cs` | Real time → whole 1/240 s steps, interpolation `Alpha`, spiral-of-death cap. |
| `AircraftEntity` | `AircraftEntity.cs` | One aircraft. `Step(dt)` = scenario events → failure scheduler → systems graph → scripts → `FlightDynamicsModel.BeginStep` → `RigidBodyIntegrator.Step` (RK4, with the optional `IntegrationObserver` for energy audits) → `EndStep`. Also the placement API (`PlaceOnGround`, `PlaceInAir`, `SetColdAndDark`, `GearBase`, `CgForNoseGearAt`); a placement repairs every failure and starts a new flight bit for bit: `FlightDynamicsModel.Reset` first (the graph's initial-condition pass reads the components' outputs), then the graph and the scripts (`OnReset`); replacing an aircraft reproduces a fresh one (`DeterminismTests.ReplacingThe*`). Holds `Failures` and the optional `Scenario`. |
| `AircraftPlacement` (internal) | `AircraftPlacement.cs` | Initial conditions (JSBSim `FGInitialCondition` + the `FGTrim` driver): slope-aware ground placement with quasi-static settle; trimmed flight with `TrimSolver`, the package systems settled first and the control law inverted so the cockpit controls hold the trim; with no steady flight (above the ceiling, below the stall) the aircraft is placed untrimmed at the nearest condition the solver reached, the reason in `TrimResult.Message`, and nothing non-finite reaches the bus. In this layer because it runs the package scripts. Gear geometry comes from the gear components. |
| `AircraftInstance` | `AircraftInstance.cs` | Package runtime: registers package variables and the host's `input.engine_select`, lets components bind, registers the package's systems graph (`package.json` `systems`, `WingSim.Systems.Runtime.SystemGraph`), compiles/loads scripts, binds the graph (its inputs may come from scripts; an input nobody produces is a `PackageException`), validates animation, light, engine-control and failure-catalogue variables, freezes the bus, runs the graph's initial-condition pass. `Simulate` steps the graph, then the scripts; `Reset` resets the graph and calls the scripts' `OnReset`. |
| `FailureScheduler`, `FailureTrigger`, `ArmedFailure` | `Failures/FailureScheduler.cs` | Failures armed by the instructor station, scenarios and tests (now, at a time, on a condition's rising edge, random in a window, MTBF), with optional durations; runs at the start of each fixed step, randomness from `CounterRng` (seed, failure, step). Only writes `failures.*` variables. |
| `ScenarioDocument` (+ events, conditions, actions) | `Scenarios/ScenarioDocument.cs` | `*.scenario.json` (`wingsim.scenario/1`, research 14 A1 §4.2), JSON source-generated. |
| `ScenarioRunner` | `Scenarios/ScenarioRunner.cs` | Runs a scenario on the fixed step: rising-edge events, delays, repeats, set/ramp/random failure/repair, the recorded trace (CSV), end condition, expectations. |
| `ScenarioCondition`, `VariablePattern` | `Scenarios/` | Conditions compiled to handle arrays (no lookups in the step); `*` patterns over variable names. |
| `FlightSetup`, `StartKind` | `Setup/FlightSetup.cs` | The flight being prepared on the setup screen (aircraft and load, airport and start, time, weather), moved here from the game so its selection rules are tested: `SetAirport` is the one path for a search result and a pick on the globe (with a wind set by hand, the departure runway is the runway in use). |
| `TakeoffPlanning`, `TakeoffWeather`, `TakeoffWeatherTracker` | `Performance/` | The take-off calculator's input for a runway start (distance from the line-up point, pressure altitude from the QNH, wind component, slope, RWYCC, mass, CG) and the weather it is planned with: the weather in force at the threshold (manual; the METAR the director applied; or the 4D field sampled as the aircraft samples it, `FieldColumnCache`), with its source and report for the menu. The tracker re-resolves only when an input changes (allocation-free otherwise). |
| `WeatherDirector` | `Weather/WeatherDirector.cs` | Owns the session's `WeatherSystem`; scenario transitions in sim time; real-weather polling; the 4D weather field (region renewed ahead of the aircraft, METAR analysis refreshed every 10 min, the render column at the reference point with smooth transitions). |
| `AviationWeatherSource` | `Weather/AviationWeatherSource.cs` | `IRealWeatherSource`/`IAreaWeatherSource`/`IStationSource` over aviationweather.gov (METAR/TAF, bulk CSV) and Open-Meteo winds aloft, with disk cache and rate limits. |
| `GfsFieldSource`, `EcmwfFieldSource` | `Weather/` | `IWeatherFieldSource`s (research 14 B1): GFS 0.25° from the NOMADS grib filter (server-side subset) or AWS Open Data byte ranges; ECMWF IFS Open Data (CCSDS). Cached, offline fallback (cached cycle, held frozen), never throw. |
| `OfflineHttpHandler` | `Weather/OfflineHttpHandler.cs` | An HTTP handler that refuses every request: given to the weather sources, they replay a frozen weather snapshot from its cache (the game's `--weather-snapshot`, the frozen real weather of the capture scenes). |
| `WeatherFieldCache`, `FieldDownloader` (internal) | `Weather/` | `data/cache/weather/<model>/<cycle>/f<FFF>_<region>.(grib2\|wsf)`: covering lookup, offline search, trim by age (7 days) and size (500 MB); HTTP with byte ranges. |

## Dependencies

`WingSim.Core`, `Physics`, `Environment`, `World`, `FlightDynamics`, `Packages`, `Sdk`, `Scripting`, `Systems`. Referenced by Engine, Game, tests.

## Where to start reading

`AircraftEntity.Step` (the whole step in 10 lines), then `AircraftEntity.PlaceInAir`. The test harness that drives an
entity without the game: `tests/WingSim.Tests/SimHarness.cs`.
