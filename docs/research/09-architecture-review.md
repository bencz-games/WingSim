# 09 — Architecture review of the code organisation (2026-10-13)

> **Paths are as of the review.** Since step C2 `src/WingSim.Aircraft` is `src/WingSim.FlightDynamics`: `FlightModel/AircraftFlightModel` → `Executive/FlightDynamicsModel`, `FlightModel/{FlightComponent,ComponentRegistry,FlightModelDocument}` → `Executive/`, `MassModel` → `MassBalance/`, `TrimSolver` → `Initialization/`, `Gear/` → `GroundReactions/`; `Packages/` and `Lighting/` moved to `src/WingSim.Packages` (C1). `docs/CODEMAP.md` has the current map.

Workstream ARCH. Read-only review of `src/` and `tests/` at commit `2d4ff4a`, written so the owner can approve or
reject each proposed change separately. Nothing here changes behaviour; every migration step in §5 is meant to build
and pass `dotnet test` on its own.

Companion documents: `docs/research/10-jsbsim-parity.md` (what physics is missing against JSBSim),
`docs/CODEMAP.md` (where everything lives) and the per-project `README.md` files written in the same round.

---

## 0. Summary

The code is **better organised than it feels**: the flight physics is complete enough to pass a large validation
suite, the variable bus is allocation-free, components are data-driven and hot paths are mostly clean. What makes it
hard to navigate is a mismatch between **names and responsibilities**:

- The project called **`WingSim.Physics` (208 lines) holds only the rigid-body equations of motion**. The flight
  dynamics model (aerodynamics, engines, gear, mass, trim, air data, weather coupling) lives in
  **`WingSim.Aircraft` (11.3 k lines)**, a name that suggests "aircraft data", not "the FDM".
- The **executive of a physics step is split across three places**: `Simulation/AircraftEntity.Step` (order of the
  step), `Aircraft/FlightModel/AircraftFlightModel` (environment sampling, the load loop, air-data publication) and
  `Physics/RigidBody/RigidBodyIntegrator` (RK4). The **simulation loop itself** (clock, stepping, crash freeze,
  runway-condition feed) runs inside the MonoGame class `WingSimGame.Update`.
- **"Flight conditions" (air data) are computed several times**: each component derives its own Mach/q̄ (engines
  from `StepContext.TrueAirspeed`, surfaces from the stage's air velocity), and `AircraftFlightModel.PublishAirData`
  recomputes TAS, Mach, CAS, α, β after the step.
  There is no single `AirData` object (JSBSim's `FGAuxiliary`).
- **Wind is applied in one line** (`AircraftFlightModel.ComputeLoads`, `AircraftFlightModel.cs:234-237`), after
  `AircraftWindCoupling` (in `WingSim.Environment`) has sampled mean wind + Dryden turbulence at the CG once per step.
  It is correct, but nothing in the names points there.
- The **flight-control system is C# script code copied per package** (`data/aircraft/*/scripts/FlightControls.cs`,
  each with its own `Drive` rate limiter), not a reusable library of control blocks (JSBSim's `FGFCS`).
- **`WingSimGame` is a 3 533-line god class** across 7 partial files: application lifecycle, the simulation loop,
  session/world building, weather, the render scene (`IFrameScene`), menus, capture/benchmark automation,
  thumbnails and companion aircraft.

The fix is mostly **moving and renaming**, not rewriting. §4 proposes a target structure that mirrors JSBSim's split
inside one FDM project (`WingSim.FlightDynamics`, renamed from `WingSim.Aircraft`), keeps `WingSim.Physics` as the
equations-of-motion kernel (with a technical reason: §4.2), extracts the package format into its own project, and moves
the simulation loop out of the game class. §5 is the step-by-step plan.

### Top 10 findings

| # | Finding | Where | Severity |
|---|---|---|---|
| F1 | The FDM lives in `WingSim.Aircraft`; `WingSim.Physics` is only the RK4 rigid body. Names hide where physics is. | `src/WingSim.Aircraft`, `src/WingSim.Physics` | High (navigation) |
| F2 | The simulation loop (clock, stepping, crash freeze, runway feed) runs in the MonoGame `Game` class. | `WingSimGame.cs:275-347` | High (layering) |
| F3 | `WingSimGame` god class: 3 533 lines, 7 partials, ~10 responsibilities. | `src/WingSim.Game/WingSimGame*.cs` | High |
| F4 | No single air-data object; Mach/q̄/CAS computed in several places, CAS formula duplicated. | `AircraftFlightModel.cs:272-315`, `TrimSolver.cs:377-378`, each engine `PreStep` | Medium (correctness risk) |
| F5 | The input layer moves **all thrust levers together**; there is no way to advance one throttle, cut one engine or inject a failure from the game. | `FlightInput.cs:177-197`, `InputAction.cs`, `FlightAxis` | High (realism) |
| F6 | FCS is per-package script code with duplicated helpers; no actuator/filter/PID library, no hysteresis, no failure modes. | `data/aircraft/*/scripts/FlightControls.cs` (5 copies of `Drive`) | High (realism, maintainability) |
| F7 | The package format (manifest, animations, lights, cameras, HUD) lives in the FDM project, so the renderer depends on the FDM. | `Aircraft/Packages`, `Aircraft/Lighting`; `Engine.csproj` → `Aircraft` | Medium (layering) |
| F8 | Runway condition reaches the tyres by three routes, one written from the render loop at frame rate. | `AirportSession.cs:307-320`, `AircraftFlightModel.cs:203-206`, `LandingGearComponent.cs:431-444` | Medium (determinism) |
| F9 | Hot paths allocate almost nothing, but nothing is vectorised: ≈ 75 aero strips × 4 RK stages × 240 Hz run as scalar AoS code; the only `Vector<T>` in `src/` is cloud-noise generation. | `AeroSurfaceComponent.cs:399-525`, `CloudNoise.cs:234` | Medium (performance headroom) |
| F10 | Docs and enforcement drift: dependency graph in CLAUDE/CODEMAP/ARCHITECTURE is wrong, `AIRCRAFT_PACKAGES.md` lists component types and script APIs that do not exist, and XML docs are not enforced (`GenerateDocumentationFile=false`). | `Directory.Build.props:15`, `docs/*.md` | Medium (documentation rule) |

---

## 1. Measurements

Line counts (`*.cs`, excluding `obj/`/`bin/`), files, and the declared vs actual project references.

| Project | Files | Lines | References (actual `csproj`) |
|---|---:|---:|---|
| `WingSim.Core` | 12 | 1 143 | — |
| `WingSim.Physics` | 4 | 208 | Core |
| `WingSim.Environment` | 47 | 8 896 | Core |
| `WingSim.World` | 83 | 18 169 | Core, Physics, StbImageSharp |
| `WingSim.Sdk` | 2 | 186 | Core |
| `WingSim.Scripting` | 2 | 202 | Core, Sdk, Microsoft.CodeAnalysis.CSharp |
| `WingSim.Aircraft` | 41 | 11 272 | Core, Physics, Environment, Sdk |
| `WingSim.Simulation` | 6 | 1 218 | Core, Physics, Environment, World, Aircraft, Sdk, Scripting |
| `WingSim.Engine` | 123 | 25 599 | Core, Physics, Environment, World, Aircraft, Simulation, Sdk, MonoGame, SharpGLTF, Stb* |
| `WingSim.Game` | 31 | 8 994 | Engine (all others transitively), MonoGame + MGCB |
| `tests/WingSim.Tests` | 120 | 19 945 | every `src` project incl. Engine, MonoGame |
| Shaders (`Game/Content/Shaders`) | 37 | 9 628 | — |

The declared chain "`Core ← Physics ← Environment/World ← Sdk ← Aircraft ← …`" (CLAUDE.md, CODEMAP, ARCHITECTURE)
is **not** the real graph: `Environment` and `Sdk` depend only on `Core`; `Aircraft` does not reference `World`; `Engine`
references `Aircraft` directly (for `Packages` and `Lighting`). The real graph is a DAG, not a chain:

```
Core ─┬─ Physics ─┬─ World ──────────────────────┐
      │           └───────────────┐              │
      ├─ Environment ─────────────┼─ Aircraft ───┼─ Simulation ── Engine ── Game
      └─ Sdk ─┬───────────────────┘              │       ▲
              └─ Scripting ──────────────────────┘───────┘
```

Largest files (god-class candidates):

| File | Lines | Comment |
|---|---:|---|
| `Game/WingSimGame*.cs` (7 partials) | 3 533 | see §3.2 |
| `World/Airports/PavementGeometry.cs` | 1 228 | one class: strips, fillets, holding bars, triangulation |
| `Engine/Graphics/Clouds/CloudRenderer.cs` | 1 072 | 21 fields, 26 methods: weather map, shadow map, march, temporal, near medium, environment, sun LUT |
| `Game/WingSimGame.Session.cs` | 1 078 | world building, aircraft load, placement, preview, weather/time transitions |
| `Aircraft/Gear/LandingGearComponent.cs` | 899 | strut, tyres, steering, brakes, retraction, damage, WOW; `PreStep` alone is 165 lines (315-480) |
| `Aircraft/Aerodynamics/AeroSurfaceComponent.cs` | 891 | strip geometry builder (656-866) + runtime loads + devices + downwash + ground effect + stall dynamics |
| `Engine/Graphics/City/CityMeshBuilder.cs` | 888 | |
| `Engine/Graphics/City/CityRenderer.cs` | 811 | 27 fields, 23 methods |
| `Aircraft/Propulsion/TurbofanComponent.cs` | 721 | state machine + spool + EEC rating + EGT + reverser |
| `Engine/Graphics/Terrain/GlobeTerrainRenderer.cs` | 663 | 27 fields, 23 methods: CDLOD selection, draw passes, light reach, airport map, horizon culling |
| `Game/CommandLineOptions.cs` | 591 | automation/capture flags |
| `Engine/Graphics/FrameRenderer.cs` | 460 | **not** a god class: 13 fields, 10 methods, a clean pass list |
| `Aircraft/FlightModel/AircraftFlightModel.cs` | 316 | small, but it is three JSBSim models in one (§3.1) |

---

## 2. Where the flight physics actually is (one 240 Hz step)

This answers "where are the flight physics, wind application and flight conditions computed". Paths are relative to
`src/`.

| Order | What | Where | JSBSim equivalent |
|---|---|---|---|
| 0 | Clock: real time → whole 1/240 s steps; crash and pause freeze | `Game/WingSimGame.cs:319-323` → `Simulation/FixedStepClock.Accumulate` | `FGFDMExec::Run` caller |
| 1 | Package scripts (`OnSimulate`): flight controls, gear sequencing, autobrake, warnings | `Simulation/AircraftEntity.cs:51` → `Scripting/ScriptHost.Simulate` → `data/aircraft/<id>/scripts/*.cs` | `FGFCS` + `<system>` |
| 2 | Mass, CG, inertia from the bus (payload/fuel edits, pumps) | `AircraftFlightModel.BeginStep` → `FlightModel/MassModel.SyncFromBus` | `FGMassBalance` |
| 3 | Ground below the CG, local NED frame | `AircraftFlightModel.cs:215-221` → `IGroundProvider.Query` (`World/GlobalWorld`) | `FGInertial`/`FGGroundCallback` |
| 4 | **Atmosphere and wind at the CG** (mean wind + shear + gusts + Dryden linear and rotational turbulence + F-factor) | `AircraftFlightModel.SampleWeather` (`:171-187`) → `Environment/Weather/AircraftWindCoupling.Update` → `WeatherSnapshot` | `FGAtmosphere`, `FGWinds` |
| 5 | Slow dynamics, once per step: engine spool/EEC/EGT/thrust, **gear strut and tyre forces (held constant over RK stages)**, control-surface lags, downwash lag, stall state | `FlightComponent.PreStep` overrides (`TurbofanComponent.cs:268`, `LandingGearComponent.cs:315`, `AeroSurfaceComponent.cs:341`, …) | `FGPropulsion`, `FGGroundReactions` |
| 6 | RK4: 4 × `ComputeLoads`; **wind removed from the velocity** (`:234-237`), rotational gust subtracted from body rates; each component `AddLoads` adds body-axis force/moment about the CG | `Physics/RigidBody/RigidBodyIntegrator.Step` (`:28`) → `AircraftFlightModel.ComputeLoads` (`:232-244`) → `FlightComponent.AddLoads` | `FGAerodynamics`, `FGAccelerations`, `FGPropagate` |
| 7 | Equations of motion in rotating ECEF: J2 gravity, Coriolis, centrifugal, gyroscopic `ω × (Iω + h)` | `RigidBodyIntegrator.Evaluate` (`:55-75`) | `FGAccelerations`, `FGPropagate` |
| 8 | Fuel burn, component outputs, **air data** (TAS, CAS, Mach, α, β, altitude, Euler angles, nz, rates, TAT, wind) | `AircraftFlightModel.EndStep` (`:258-270`) → `PublishAirData` (`:272-315`) | `FGAuxiliary` |

Things that are *not* in the step loop but are physics: trim (`Aircraft/FlightModel/TrimSolver`), placement on ground
and in air (`Simulation/AircraftEntity.PlaceOnGround/PlaceInAir`, including system settling and control inversion),
take-off performance (`Aircraft/Performance`), and the numerical wind tunnel used for stability derivatives, which
only exists in the test project (`tests/WingSim.Tests/AeroProbe.cs`).

---

## 3. Findings

### 3.1 Misplaced responsibilities

1. **Simulation loop in the game class (F2).** `WingSimGame.Update` (`WingSimGame.cs:275-347`) owns the clock, decides
   when the simulation is frozen (crash variable looked up by name every frame, `:320`), steps the entity, publishes the
   runway condition into the bus (`:315`) and advances UTC. A headless session (tests, a future replay or a server)
   has to re-implement this; the tests already do (`SimHarness`, `PackageHarness`, `Boeing707FamilyHarness`,
   `TakeoffHarness`). Belongs in `WingSim.Simulation` as a `SimulationSession`.
2. **`AircraftFlightModel` is three models in one**: the executive (component loop, `IForceModel`), the
   atmosphere/wind coupling (`SampleWeather`, `PublishWeather`) and the auxiliary/air-data publisher
   (`PublishAirData`). Each is small, but the name says none of them. The atmosphere/wind forwarders
   (`Atmosphere`, `Wind` properties, `:77-88`) are a legacy second API next to `WeatherSystem`.
3. **Initial conditions and trim orchestration in `Simulation`**: `AircraftEntity` (402 lines) contains ground placement
   with slope, quasi-static settling, `SettleSystems`, secant inversion of the package control law, gear geometry read
   from raw JSON (`GearBase`, `LowestGearBelowCg` re-parse `FlightModel.Document.Components`). This is JSBSim's
   `FGInitialCondition` + `FGTrim` driver and belongs next to `TrimSolver` in the FDM.
4. **Package format inside the FDM (F7).** `Aircraft/Packages` (manifest, cameras, cockpit, HUD, animation bindings,
   start conditions) and `Aircraft/Lighting` (exterior-light photometry) have nothing to do with flight dynamics, but
   their location forces `WingSim.Engine` to reference `WingSim.Aircraft`.
5. **Runway condition through the bus from the render loop (F8).** Three routes reach the tyres: the weather snapshot
   (`AircraftFlightModel.PublishWeather` → `weather.runway_*`), the airport under the aircraft
   (`Game/AirportSession.PublishRunwayCondition` writes `runway.rwycc` / `runway.contaminant_depth_mm` once per
   *frame*, not per step) and `LandingGearComponent` merging both (`:431-444`). Surface condition is a property of
   the ground point and belongs in `GroundSample` (`Physics/Contact/IGroundProvider.cs`), which already carries
   `SurfaceType`.
6. **Landing report and runway-threshold distances in the collision component.** `ContactPointsComponent` registers
   `runway.threshold_*`, `damage.hard_landing` and touchdown reporting (`:185-207`) next to its contact physics.
   JSBSim separates contact (`FGLGear`) from the landing report.
7. **Test-only engineering tools.** `AeroProbe` (numerical wind tunnel) and the harness autopilots live in
   `tests/`. JSBSim ships these as `FGTrim`, `FGLinearization` and scripts; WingSim needs them for linearization,
   tuning and the in-game take-off planner.
8. **Generic maths in feature folders.** `Aircraft/Structures/DenseLinearAlgebra.cs` (Cholesky/eigen helpers) belongs in
   `Core/Mathematics`; `Environment/Celestial` contains colour science (`ColorChecker`, `CieLab`, `Colorimetry`,
   `Photometry`) that is not celestial.
9. **Network I/O in `Simulation`.** `Simulation/Weather/AviationWeatherSource` (462 lines, `HttpClient`) is a data
   source like the World's `OverpassClient`; it would sit better behind `IRealWeatherSource` in a data/services area.
10. **Game-level physics glue.** `Game/WeatherEffectsDriver` (engine/wheel spots for spray and smoke),
    `WingSimGame.CockpitBuffet` and `RunwayWetness` read bus variables by string every frame. Harmless, but these are
    "aircraft effects" that a scene layer should own with resolved handles.

### 3.2 God classes

- **`WingSimGame` (F3)**: 1 077 + 1 078 + 839 + 204 + 153 + 130 + 52 = 3 533 lines; ~40 fields in the main partial
  alone. It is simultaneously the MonoGame `Game`, the `IFrameScene` (`DrawOpaque`, `DrawTransparent`,
  `DrawShadowCasters`, `DrawMotionVectors`, `BeginFrame`…), the `ISimulatorShell` for menus, the simulation loop, the
  session state machine (Setup → Loading → Flying ⇄ Paused), world building and streaming, weather application,
  capture/benchmark/flicker checks, thumbnail rendering and read-back, and companion aircraft. Split proposal in §5
  (steps D1-D4).
- **`LandingGearComponent`** and **`AeroSurfaceComponent`** (~900 lines each) are cohesive physically but mix
  build-time geometry with runtime. Extract `StripGeometry` (the builder, `AeroSurfaceComponent.cs:656-866`) and
  `StrutModel`/`WheelSet` from the gear; keep the component as the orchestrator.
- **`CloudRenderer`**, **`GlobeTerrainRenderer`**, **`CityRenderer`**: large but each one feature. Worth splitting the
  CPU-side, testable parts (CDLOD node selection, light-reach classification, layer upload) from GPU drawing when they
  are next touched; not a priority.
- **`FrameRenderer` is fine** (460 lines, pass orchestration only). **`AircraftFlightModel` is small** (316 lines) but
  mis-named (§3.1.2).

### 3.3 Layering violations and awkward dependencies

- Real graph ≠ documented graph (§1). Fix the docs (done in CODEMAP this round) and add a test that asserts the
  `csproj` reference graph, so it cannot drift again.
- `Engine → Aircraft` exists only for `Aircraft.Packages` and `Aircraft.Lighting` (5 files:
  `Animation/PackageAnimator`, `Cameras/AircraftViewGeometry`, `Input/CockpitLayout`, `UI/FlightDataHud`,
  `Graphics/Lights/ExteriorLights`). Moving those namespaces to a `WingSim.Packages` project removes the edge.
- `Engine/Input/FlightInput` depends on `WingSim.Simulation` only for `ExteriorLightSwitches` (a list of standard
  variable names). Standard names belong with the bus (`Sdk`).
- The FDM base types (`FlightComponent`, `StepContext`) depend on `Sdk.VariableBus` and `Environment.AtmosphereSample`,
  both of which sit *above* `Physics`. This is why the "FDM layer" cannot simply move into `WingSim.Physics` (§4.2).
- `tests/WingSim.Tests` references every project including MonoGame; a physics-only test run still builds the
  renderer. Splitting tests by layer (§5 step A5) makes flight-model iteration faster.

### 3.4 Naming that hides where physics lives

| Current | Why it misleads | Proposed |
|---|---|---|
| `WingSim.Aircraft` | sounds like "aircraft data"; it is the FDM | `WingSim.FlightDynamics` |
| `WingSim.Physics` | sounds like "all the physics"; it is the EOM kernel | keep, with README; or `WingSim.Physics` → namespace `WingSim.Physics.EquationsOfMotion` |
| `Aircraft/FlightModel/AircraftFlightModel` | the executive + weather coupling + air data | `FlightDynamicsModel` (+ `AtmosphereCoupling`, `AirData`) |
| `Aircraft/FlightModel/` folder | holds executive, mass, trim, registry | `Executive/`, `MassBalance/`, `Initialization/` |
| `Simulation/AircraftEntity.Step` | the FDM run order hidden in an entity | keep `Step`, delegate to `FlightDynamicsModel.Run` |
| `Aircraft/Gear/` | contains airframe contact points too | `GroundReactions/` |
| `Environment/Celestial/ColorChecker` etc. | colour science, not celestial | `Environment/Light/` or `Core/Colour/` |
| `AviationColor` (Aircraft) vs `AviationColour` (World) | two spellings, two models of the same FAR/ICAO concept | one `AviationColour` in a shared photometry namespace |

### 3.5 Duplicated logic

- **CAS from Mach/pressure**: `AircraftFlightModel.cs:281-282` and `TrimSolver.cs:377-378`, with the sea-level speed of
  sound hard-coded as `340.294` in both and in `PistonComponent.cs:231`; `AirDataRelations` exists
  (`Environment/Atmosphere/Humidity.cs:51`, a file named after something else) but has no CAS function.
- **Mach and q̄ per component**: `TurbofanComponent.PreStep:277-279`, `AeroSurfaceComponent.AddLoads:401-405`,
  `TurboshaftComponent`, `PistonComponent`, `PropellerComponent`, `PublishAirData` — each from slightly different
  inputs (CG TAS vs body air velocity).
- **Five copies of the surface rate limiter** (`private static void Drive`) and five per-package copies each of `LandingGear.cs`,
  `StallWarning.cs`, `TakeoffConfigWarning.cs` and `ExteriorLights.cs` across `data/aircraft/*/scripts`, largely the
  same logic with different constants. These are data, not code; JSBSim expresses them as `<actuator>`, `<kinematic>`, `<switch>`.
- **Simulation harnesses**: `SimHarness`, `PackageHarness`, `Boeing707FamilyHarness`, `TakeoffHarness`, and the game
  session each assemble world + weather + entity + loop differently.
- **Two light-source models**: aircraft `ExteriorLight`/`AngularDistribution` (`Aircraft/Lighting`) and airport
  `AirportLight` with Gaussian beams (`World/Airports/AirportLighting.cs`), plus the two aviation-colour types.
- **Gear geometry parsed from raw JSON** in `AircraftEntity.GearBase/LowestGearBelowCg` instead of asking the gear
  components.

### 3.6 Dead code and stale documentation

Dead or near-dead (verify with an IDE "find usages" before deleting):

- `RigidBodyIntegrator.SpecificForceBody` (`RigidBodyIntegrator.cs:47`): unused; `AircraftFlightModel` computes the same
  value itself (`:242`).
- `AircraftFlightModel.Atmosphere` / `.Wind` forwarders: kept for `AircraftEntity.Create` and tests; superseded by
  `WeatherSystem`.
- `Engine/Graphics/Terrain/TerrainRenderer` (flat-world renderer): only used by `GameWorld` for the flat fallback and
  as the owner of the palette `GlobeTerrainRenderer` reads (`GlobeTerrainRenderer.cs:182-185`). Decide whether the flat
  world is still a product feature.
- `IWindField` is implemented only by `WeatherSnapshot`; the per-strip spatial gust it was created for is not wired.

Stale documentation (fixed in CODEMAP/READMEs this round; the rest listed for the doc owners):

- CLAUDE.md, CODEMAP and ARCHITECTURE dependency chain (§1). ARCHITECTURE "Pipeline de assets" names
  `aircraft.json`; the file is `flight_model.json`.
- CODEMAP said Core holds EGM2008 geodesy; the geoid is `World/Terrain/IGeoid.cs` (`Egm2008Geoid`). CODEMAP put
  package scripts at the *end* of the step; they run *first* (`AircraftEntity.cs:51`).
- `AIRCRAFT_PACKAGES.md` §2 lists `mass.point`, `mass.tank`, `propulsion.turbojet`, `rotor`, `buoyancy.envelope`,
  `float`, `gear.strut`/`contact.point` as types; the registry has nine: `aero.surface`, `aero.body`,
  `propulsion.turbofan|propeller|turboshaft|piston`, `gear.strut`, `contact.points`, `structure.beam`
  (`ComponentRegistry.cs:14-28`); mass is a separate `mass` block. §3 shows `VarRef<double>`, `IAircraftContext`
  passed to `OnLoad`, and `OnEvent`; the SDK has `VarRef` (non-generic), `Context` as a property and no `OnEvent`.
- `B737EngineOutTests.cs:6-8` says the engine has no fuel-cut input; `controls.engine.N.fuel_control` exists.

### 3.7 Hot paths: allocation and SIMD

Allocation: the step and the render loop are essentially allocation-free (the UI measures 0 B/frame; the gear, engines
and strips use preallocated arrays). Remaining per-step or per-frame waste is lookups, not allocations:

- Bus lookups by **string** in per-frame code: `WingSimGame.cs:320, 853-857, 1073-1074`, `WingSimGame.Weather.cs:167`,
  `AirportSession.cs:315-317` (dictionary hashing every frame). Resolve once.
- `EcefToGeodetic` is evaluated at least twice per step (`AircraftFlightModel.cs:215` and `:289`) plus inside ground
  queries. Cache the step's geodetic position in `StepContext`.
- Weather `Synchronize` allocates a snapshot only on change (by design).

SIMD: **none in the physics.** The aero strip loop (`AeroSurfaceComponent.AddLoads`, `:399-525`) is the dominant cost
of a step: ≈ 75 strips on the 737 (estimate from `stripLength` 0.75/0.8 m), 4 RK stages, 240 Hz ≈ 72 k strip
evaluations per simulated second, each with `Atan2`, a branchy polar (`AirfoilModel.Evaluate`), a cross product and a
slipstream loop. Data are already structure-of-arrays *per field* but each field is an array of `Vec3d` (AoS inside),
and each surface is processed separately. In real time this is a few percent of one core; it matters for
**faster-than-real-time** (the test suite flies hours of simulated time: take-off matrix, VMCA sweeps, landing
distances), AI traffic and multiple aircraft. Measure before deciding (§5 step A4).

### 3.8 Opportunities with .NET 10

| Feature | Where | Expected gain | Notes |
|---|---|---|---|
| SoA `double[]` per component (`px, py, pz…`) + `Vector<double>` / `Vector256<double>` / `Vector128<double>` kernels with scalar tail | strip kinematics, polar evaluation, force accumulation across **all** surfaces in one batch | 2–4× on the strip loop (AVX2: 4 doubles; NEON: 2) | keep a scalar reference path and a test that both agree to 1e-12 relative; `Vector.IsHardwareAccelerated` gate; never `Avx2.*` directly (Apple Silicon) |
| `System.Numerics.Tensors.TensorPrimitives` | span-wide `Atan2`, `Sqrt`, `MultiplyAdd`, `Max` over strip arrays | portable SIMD (x64/ARM64) with scalar fallback, no intrinsics code | check the exact API set of the package version at implementation time |
| Source generator for the variable bus | a `StandardVariables` catalogue generated from one schema (name, unit, owner, description) → typed constants and handles; `[Var("controls.pitch")]` fields in scripts bound by generated code | no stringly-typed names in C#; compile-time errors for typos; generated docs table | scripts are compiled at runtime by Roslyn: the generator can run in `ScriptCompiler` too |
| `FrozenDictionary<string,int>` | `VariableBus` after `Freeze`, `ComponentRegistry`, input bindings | faster name lookups for UI/tools | trivial once the bus is frozen |
| `ref` returns into the bus storage | `VariableBus` (`ref double this[VarHandle]` via `MemoryMarshal.GetArrayDataReference`) | removes bounds checks on hot reads | keep the checked indexer in Debug |
| `[InlineArray(N)]` structs | fixed small buffers: spoiler panels, wheels per strut, RK stage derivatives | fewer heap arrays, better locality | |
| `ref struct` contexts | already used for `LoadContext`; extend to an `AirData` view | | |
| Generic math (`INumber<T>`) | `LookupTable1D/2D/3D` for `float` (render) and `double` (physics) | one implementation | |
| ReadyToRun + script cache | app startup; Roslyn script compile is 10–15 s (`08-lacunas`, §1) | cache compiled script assemblies by content hash | NativeAOT is **not** compatible with runtime Roslyn compilation |
| `GenerateDocumentationFile` + CS1591 | every project (enforces the documentation rule) | doc coverage becomes a build error, not a review comment | enable per project, smallest first (§5 A2) |
| BenchmarkDotNet project | `tests/WingSim.Benchmarks` | "measured before and after" for every perf change | run on request only (machine load) |
| Dedicated simulation thread with double-buffered render snapshots | `SimulationSession` | frame-time independence, uses a second core | after D1; determinism unaffected (fixed step) |

What **not** to do: vectorising `Vec3d` itself (3 lanes waste a `Vector256` and add shuffles), `Parallel.For` over 75
strips (overhead > work), or replacing RK4 with JSBSim's single-evaluation multistep schemes.

---

## 4. Target structure

### 4.1 Projects

```
src/WingSim.Core            maths (Vec3d/Quatd/Mat3d, dense linear algebra, FFT), tables (1D/2D/3D), WGS-84, WMM,
                            units, data paths, deterministic RNG                                — no dependencies
src/WingSim.Physics         equations of motion kernel (JSBSim FGPropagate + FGInertial + FGAccelerations):
                            RigidBodyState, integrators, Earth model, Wrench/MassProperties, IForceModel,
                            contact contracts (IGroundProvider, GroundSample incl. surface condition),
                            later: constraint/friction solver, hold-down                   — Core
src/WingSim.Environment     atmosphere, weather, winds, turbulence, gusts, shear (FGAtmosphere + FGWinds),
                            celestial, ocean                                                  — Core
src/WingSim.World           terrain, airports, cities; implements IGroundProvider             — Core, Physics
src/WingSim.Sdk             variable bus, standard variable catalogue, script API,
                            control-block library (actuator, kinematic, filter, PID, switch…)   — Core
src/WingSim.Scripting       Roslyn compile/host (+ compiled-script cache)                       — Core, Sdk
src/WingSim.Packages  (new) package format: manifest, variables, animations, lights + photometry,
                            cameras, HUD, start conditions, dimensions                          — Core, Sdk
src/WingSim.FlightDynamics  (renamed from WingSim.Aircraft) the FDM, folders after JSBSim:      — Core, Physics,
                            Executive/       FlightDynamicsModel (FGFDMExec), StepContext,       Environment, Sdk,
                                             FlightComponent, ComponentRegistry                  Packages
                            Auxiliary/       AirData (FGAuxiliary)
                            Atmosphere/      AtmosphereCoupling (calls Environment's AircraftWindCoupling)
                            Aerodynamics/    strips, bodies, airfoil polars, (later) coefficient build-up
                            Propulsion/      engines, propellers, slipstream, fuel system/tanks (FGPropulsion, FGTank)
                            GroundReactions/ gear, tyres, brakes, contact points, surface friction (FGGroundReactions)
                            MassBalance/     MassModel (FGMassBalance)
                            Systems/         JSON-defined FCS/systems channels on Sdk control blocks (FGFCS),
                                             later electrical/hydraulic/pneumatic
                            Structures/      flexible beam
                            Initialization/  trim (FGTrim), placement & settling (FGInitialCondition)
                            Analysis/        AeroProbe, linearization (FGLinearization)
                            Performance/     take-off calculator
src/WingSim.Simulation      SimulationSession: clock, entities, weather director, sim time/UTC,
                            crash/pause policy, (later) record/replay and sim thread           — all above
src/WingSim.Engine          MonoGame rendering, input, cameras, UI                              — + Packages
src/WingSim.Game            executable: lifecycle, menus, automation; a thin WingSimGame
tests/WingSim.Tests.Core | .FlightDynamics | .World | .Rendering   (split of today's single project)
tests/WingSim.Benchmarks    BenchmarkDotNet
```

### 4.2 Why the FDM does not move into `WingSim.Physics`

The owner asked whether to move the generic FDM pieces into `WingSim.Physics`. Technically they cannot go below
`Environment` and `Sdk`: `FlightComponent.Bind` takes a `VariableBus` (Sdk) and `StepContext.Air` is an
`AtmosphereSample` (Environment). Moving them into `Physics` would force `Physics` to reference `Environment` and `Sdk`,
and then `World` (which must reference `Physics` for `IGroundProvider`) would transitively see the weather and the bus.
The clean split is the one JSBSim itself has: a small, aircraft-agnostic propagation kernel (`FGPropagate`,
`FGInertial`, `FGAccelerations` ⇒ `WingSim.Physics`) and the models that compute forces (`FGAerodynamics`,
`FGPropulsion`, `FGGroundReactions`, `FGMassBalance`, `FGAuxiliary`, `FGFCS` ⇒ `WingSim.FlightDynamics`). The kernel
should *grow* (integrator choice, contact/friction constraint solver, hold-down, the NASA EOM check cases), not absorb
the force models.

### 4.3 Alternatives the owner may prefer

- **Minimum churn:** keep project names, add the JSBSim-named folders inside `WingSim.Aircraft`, write READMEs (done).
  Solves navigation without renaming 11 k lines. Steps A1–B5 and D1–D4 apply unchanged.
- **Single FDM project including the kernel** (merge `Physics` into `FlightDynamics`): rejected, because `World` would
  then depend on the FDM.
- **Rename `Physics` too** (e.g. `WingSim.Dynamics`): possible, low value; the README makes the role explicit.

---

## 5. Migration plan

Rules for every step: one commit (or one small branch), `dotnet build` with zero warnings and `dotnet test` green
before and after, no behaviour change unless the step says so, CODEMAP and the affected READMEs updated in the same
commit. Effort: **S** ≤ ½ day, **M** 1–2 days, **L** 3–5 days. Risk: **Low** (mechanical), **Med** (logic moves,
numerics identical), **High** (numerics or game behaviour may change). Renames touch many files: schedule them when no
other workstream has open branches in the same projects, to avoid merge conflicts.

### Phase A — guardrails and visibility (no code moves)

| Step | Change | Effort | Risk | Approve? |
|---|---|---|---|---|
| A1 | Project READMEs and CODEMAP corrections (this round). | S | none | done |
| A2 | `GenerateDocumentationFile=true` with CS1591 as error, project by project: Physics, Sdk, Core, Scripting, Simulation first; then Environment, Aircraft; Engine/World/Game last. Each project is one commit that adds the missing `///` summaries. | S each (L total) | Low | done (2026-10-13) for Core, Physics, Sdk, Scripting, Simulation, Environment; FlightDynamics, Packages, World, Engine and Game still to do. |
| A3 | Architecture test: parse the `csproj` graph and assert the allowed edges (no MonoGame below Engine, Physics knows no aircraft, etc.). | S | Low | done (2026-10-13): `ArchitectureTests`. |
| A4 | `tests/WingSim.Benchmarks` (BenchmarkDotNet): one 737 step, strip loop, gear step, bus read/write. Baseline numbers into `docs/research/07` or a new perf note. Run on request only. | S | none | ☐ |
| A5 | Split `tests/WingSim.Tests` into `.FlightDynamics` (no MonoGame), `.World`, `.Rendering`; keep a shared harness library. | M | Low | ☐ |

### Phase B — make the FDM explicit (inside today's projects)

| Step | Change | Effort | Risk | Approve? |
|---|---|---|---|---|
| B1 | `AirData` (FGAuxiliary): one struct computed in `BeginStep` and refreshed in `EndStep` (air velocity body, TAS, Mach, q̄, CAS, EAS, α, β, α̇, β̇, γ, TAT, geodetic position); components read it; `PublishAirData` writes it; `AirDataRelations.CalibratedAirspeed` replaces the two CAS copies; file `Humidity.cs` split so `AirDataRelations` has its own file. | M | Med (tiny numeric differences if components switch from CG TAS to the shared value: rerun the flight matrix) | done (2026-10-13): `AirData` in `StepContext`; EAS, α̇/β̇, γ, load factors and pilot-eye accelerations published; `AirDataTests`. |
| B2 | Split `AircraftFlightModel` into `FlightDynamicsModel` (executive), `AtmosphereCoupling` (`SampleWeather`/`PublishWeather`) and `AirDataPublisher`. Remove the `Atmosphere`/`Wind` forwarders after migrating `AircraftEntity.Create` and the harnesses to `WeatherSystem`. | M | Low | done (2026-10-13): executive + `AtmosphereCoupling` + `AirDataPublisher`; forwarders removed. |
| B3 | Move placement/settling/control inversion out of `AircraftEntity` into `Initialization/AircraftPlacement` next to `TrimSolver`; gear geometry from the gear components, not raw JSON. | M | Med | done (2026-10-13) as `Simulation/AircraftPlacement`, not in the FDM: placement runs the package scripts (systems settle, control-law inversion), which the FDM does not host. Gear geometry now comes from the gear components. |
| B4 | Move `AeroProbe` from tests to `Analysis/` in the FDM; add a linearization entry point (state-space A, B at a trim point). | S | Low | done (2026-10-13) for the move (`Analysis/AeroProbe`); linearization not yet. |
| B5 | Small moves: `DenseLinearAlgebra` → Core; colour science → `Environment/Light`; one `AviationColour`; delete `RigidBodyIntegrator.SpecificForceBody`. | S | Low | done in part (2026-10-13): the linear algebra moved and the dead method is gone. The colour-science move is deferred until the render workstream (RQ) is not editing the same files: a namespace change under its feet costs more than it saves. `AviationColor` (aircraft chromaticities and FAR 25.1397 checks) and `AviationColour` (an enum of airport light colours) turned out to be different things; only the spelling differs, so they stay. |
| B6 | `TouchdownReporter` component (landing report, threshold distances, hard-landing flags) split from `ContactPointsComponent`; same bus names. | S | Low | done (2026-10-13) as an internal `TouchdownMonitor` owned by `ContactPointsComponent` (same bus names). |

### Phase C — project restructure

| Step | Change | Effort | Risk | Approve? |
|---|---|---|---|---|
| C1 | New `WingSim.Packages`: move `Aircraft/Packages` and `Aircraft/Lighting`; Engine drops its `Aircraft` reference; `ExteriorLightSwitches` → Sdk standard names. | M | Low | done (2026-10-13). |
| C2 | Rename `WingSim.Aircraft` → `WingSim.FlightDynamics` and reorganise folders to the JSBSim names (§4.1). Package scripts are unaffected (they reference only `Sdk` and `Core`). | M | Low (mechanical, but touches every consumer: do it in a quiet window) | done (2026-10-13). |
| C3 | Standard variable catalogue (`Sdk/Variables/standard_variables.json` → source-generated constants + docs table); replace string literals in Engine/Game/Simulation. | M | Low | ☐ |

### Phase D — thin game, explicit session

| Step | Change | Effort | Risk | Approve? |
|---|---|---|---|---|
| D1 | `Simulation/SimulationSession`: clock, entity stepping, crash/pause freeze, UTC, weather director, runway feed; `WingSimGame.Update` calls `session.Advance(dt)`. Harnesses use the same session. | M | Med (game behaviour; add a headless session test) | done (2026-10-13): `SimulationSession.Advance`/`StepOnce`; the runway feed went to D2; `SimulationSessionTests`. |
| D2 | Runway/surface condition through `GroundSample` (per contact point, per step) instead of bus writes from `AirportSession`; gear stops merging two bus routes. | M | Med (touches `IGroundProvider` contract, World and gear; `B737GearTests`/`LandingDistanceTests` guard it) | done (2026-10-13): `GroundSample.Rwycc`/`ContaminantDepth` per wheel and step; the game no longer writes `runway.*`; `GroundConditionTests` shows the ground route equals the bus override bit for bit. |
| D3 | Extract the `IFrameScene` implementation from `WingSimGame` into a `FlightScene` (aircraft model, companions, airport/terrain/city draws, light focus). | M | Med (render; check with screenshots) | done (2026-10-13): `WingSimGame.FlightScene` (nested, so it reads the game's current world and aircraft without widening their visibility); the game no longer implements `IFrameScene`. |
| D4 | Extract capture/benchmark/flicker/ghost checks and thumbnails into `CaptureController` / `ThumbnailService`. | M | Low | done (2026-10-13): `WingSimGame.CaptureController` (nested, like `FlightScene`) with one output read-back for all checks and screenshots; `ThumbnailService` standalone (device, aircraft list, cache directory). |

### Phase E — performance (measured)

| Step | Change | Effort | Risk | Approve? |
|---|---|---|---|---|
| E1 | Strip kernel: all surfaces' strips in one SoA batch, `Vector<double>`/`TensorPrimitives` with scalar fallback; scalar reference kept under a flag; acceptance: identical results within 1e-12 relative on a recorded state set, ≥ 2× on the strip benchmark, flight suite green. | L | High (numerics) | ☐ |
| E2 | Bus: `FrozenDictionary` after freeze, `ref` accessor, resolved handles in Game/Engine. | S | Low | ☐ |
| E3 | Compiled-script cache (hash of sources + SDK version). Acceptance: second load of the 737 < 2 s for scripts. | S | Low | ☐ |
| E4 | Simulation on its own thread with render snapshots (after D1). | L | High | ☐ |

### Phase F — systems library (bridges to the parity roadmap, doc 10)

| Step | Change | Effort | Risk | Approve? |
|---|---|---|---|---|
| F1 | `Sdk/Control`: `Actuator` (rate limit per direction, lag, hysteresis, deadband, bias, fail-zero/hardover/stuck), `Kinematic` (detents and transit times), `Filter` (lag, lead-lag, washout, 2nd order, integrator, Tustin/exact), `Pid` (anti-windup), `Switch`, `Gain`/`Schedule`, `Sensor` (lag, noise, quantisation, drift). Unit tests against analytic responses. | M | Low | done (2026-10-13): `Actuator`, `Kinematic`, `LagFilter`, `WashoutFilter`, `FirstOrderFilter`, `SecondOrderFilter`, `Integrator`, `Pid`, `Sensor`, `SurfaceDrive`; `ControlBlockTests`. `Switch` and `Gain`/`Schedule` are plain C# (`if`, `LookupTable1D`) and were not wrapped. |
| F2 | Migrate the five `FlightControls.cs` scripts to the library (same behaviour; tests unchanged). | M | Med | ☐ |
| F3 | JSON `systems` channels (data-only FCS), scripts only for logic that is not a block diagram. | L | Med | ☐ |

Recommended order: A1–A3, B1, B2, B5, C1, D1, F1, then C2 in a quiet window, then the rest by need.

---

## 6. Things to keep

- RK4 in rotating ECEF at 240 Hz with `double` state; the `IForceModel` contract with side-effect-free stages.
- The integer-handle variable bus and its freeze phase.
- Strip aerodynamics as the base model (it is what makes the flexible wing, asymmetric stall and emergent engine-out
  roll possible).
- Data-driven components through `ComponentRegistry`.
- `FrameRenderer` as a pass list; `IFrameScene` as the seam between renderer and world.
- The habit of documenting *why* in XML comments with references: the code is unusually well commented; the gap is the
  map, not the comments.
