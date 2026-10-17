# WingSim code map

Where every responsibility lives. **Read this before searching the code; update it in the same commit as any change
that adds, moves or removes a responsibility, project, public type or data file** (hard rule, see `CLAUDE.md`).
Each project has a `README.md` with its main types (`src/*/README.md`, `tests/WingSim.Tests/README.md`).
The organisation review and the proposed moves are in `docs/research/09-architecture-review.md`; physics gaps against
JSBSim in `docs/research/10-jsbsim-parity.md`; the full requirements inventory (physics, weather, systems, instruments, validation)
and the workstream plan in `docs/research/13-requisitos-simulador-completo.md` (§30.5: where each plan lives; §32: the
external reviews triaged); the engineering specification of every planned workstream, with its status (implemented, in
progress, specified), in `docs/research/14-specs/` (index in its `README.md`): core checks, input and failures, systems
importer, A320 fly-by-wire and systems, sensors and navigation, autoflight, warnings, recorder and replay, extended
envelope, propulsive interactions, dynamic structure, fuel physics, 4D weather field, surface and boundary layer,
terrain flow, convection and radar, wind along the airframe and wakes, icing, QTG, model/cockpit conversion, audio,
displays, external HUD, aurora and high-altitude sky, pilot stimuli, rotorcraft, AI traffic and ground vehicles, air
traffic services, package architecture (P1), ray tracing and the MonoGame fork (R2), the A320 structure (S1), the 4D
field's leftovers (B1.1), runway and sea surface (W4), obstacles, vegetation and signage (W5), high-resolution local terrain and city from free sources (W6), pilot physiology (E7),
atmospheric optics (E8), the complete turbofan (M1), fine aerodynamics (A10), aerosols and electrical phenomena (B6),
fronts and mesoscale (B7), FECHA (the open defects of the workstreams already declared done), the clouds and
participating media rewritten (N1) and visual parity with MSFS 2024 (V1). The graphics backend (MonoGame 3.8.6, the move to Vulkan and the SM 6.0 shader
library) is planned in `docs/research/12-monogame-backend.md`; the render audit against real photographs, with the
evidence per file and the delivery plan, is `docs/research/16-auditoria-do-render.md`.

## Projects

| Project | Lines | Responsibility |
|---|---|---|
| `src/WingSim.Core` | ~1.1 k | Double-precision maths (`Vec3d`, `Quatd`, `Mat3d`, `LookupTable1D`, `Fft`, `DenseLinearAlgebra`), WGS-84 with J2 gravity (and its potential, for energy audits), local tangent frames, transverse Mercator, the world magnetic model (WMM2025) and a stored variation table of an epoch (`Geodesy/MagneticVariationTable`), the air data computations of the ICAO standard atmosphere (`AirData/StandardAirData`), the radio navigation contract (`Navigation/IRadioEnvironment`), units, data paths (`IO/DataPaths`), the load profile (`Diagnostics/LoadProfile`). No dependencies. (The EGM2008 geoid is in World.) |
| `src/WingSim.Physics` | ~0.2 k | The **equations-of-motion kernel** only: `RigidBodyState`, `MassProperties`, `Wrench`, `IForceModel`, `RigidBodyIntegrator` (RK4 in rotating ECEF: J2 gravity, Coriolis, centrifugal, gyroscopic; verified against the NASA TM-2015-218675 check cases 1–3), `IIntegrationObserver` (sees each RK stage: energy audits) and the ground-contact contract `IGroundProvider`/`GroundSample`/`SurfaceType`. It knows nothing about aircraft, air or packages. |
| `src/WingSim.Environment` | ~12 k | The air: US-1976 atmosphere with humidity and soundings, latitude-dependent geopotential, visibility, the weather state (`WeatherScenario` → `WeatherScenarioMapper` → `WeatherSnapshot`, owned by `WeatherSystem`), the **4D weather field** (`Weather/Field`: WingSim's own GRIB2/CCSDS decoder, `WeatherField`, the per-aircraft `FieldColumnCache`), wind profile, Dryden and cloud/CAT/mechanical turbulence, discrete gusts, microbursts, METAR, TAF and the METAR/TAF surface analysis, sun/moon/stars, colour references, ocean waves, and **`AircraftWindCoupling`** (wind + turbulence at an aircraft's CG). |
| `src/WingSim.World` | ~18 k | The ground: global terrain tiles and streaming, EGM2008 geoid, imagery and land-cover layers, airports (OurAirports, OSM, packages, layouts, pavement geometry, lighting, furniture), city buildings, the radio navigation stations and their propagation over the terrain (`Navigation/`: `NavaidDatabase`, `RadioEnvironment`), and the `IGroundProvider`s the physics queries (`GlobalWorld`, `AirportWorld`, `FlatAirportWorld`). |
| `src/WingSim.Sdk` | ~0.3 k | Public API for aircraft packages: the variable bus (`VariableBus`, `VarHandle`), the standard exterior-light switch names (`ExteriorLightSwitches`), `AircraftScript`/`IAircraftContext`/`VarRef`, the control blocks (`Control/`: actuators, sensors and switchable sources with their failure modes, filters, PID, kinematics, the triplex monitor, the ARINC 429 link) and the avionics blocks (`Avionics/AirDataComputer`). |
| `src/WingSim.Scripting` | ~0.2 k | Roslyn compilation and hosting of package scripts (`ScriptCompiler`, `ScriptHost`). |
| `src/WingSim.Systems` | ~3 k | **Data-defined systems** (research 14 A2): the `wingsim.systems/1` graph format of a package's `systems/*.json` (`Document/`), imported from JSBSim system files and FlightGear property rules, and `Runtime/SystemGraph`, which runs it on the bus at the fixed step with JSBSim's and FlightGear's discrete laws (bit-identical to JSBSim on the A320), rate groups per channel, zero allocation, event-driven (a deterministic block runs only when a variable it reads changed or its last run still moved its state or outputs: `Store` marks the readers, the variables from outside the graph are compared once per step), one producer per variable (`Register` refuses a graph output on another producer's variable), writes into the source's `int`/`long`/`bool` nodes converted as SimGear does (`interface.json` `types`), string properties as declared codes (`enumerations`); `Naming/FgPropertyPath` (FlightGear path → bus name, shared by every FlightGear converter). |
| `src/WingSim.Packages` | ~2.2 k | The aircraft package format (data only): `AircraftPackage` (manifest, variables, animations, cameras, cockpit with thrust lever detents and engine start controls, HUD, start conditions, dimensions), the model manifest of a parted model (`Model/ModelManifest`: glTF parts, variants, attachments, camera-distance visibility), the flight deck (`Cockpit/CockpitDocument`: controls with pick volumes, annunciators by light ID, displays, eye points), exterior-light definitions and photometry (`Lighting/`), `performance.json` (`Performance/PerformanceDocument`), `failures.json` (`Failures/FailureCatalog`). Read by the FDM, the simulation and the renderer. |
| `src/WingSim.FlightDynamics` | ~11 k | **The flight dynamics model (FDM)**, split like JSBSim: `Executive/` (`FlightDynamicsModel` = FGFDMExec, `FlightComponent`, `StepContext`, `ComponentRegistry`, `flight_model.json` schema), `Atmosphere/` (`AtmosphereCoupling`), `Auxiliary/` (`AirData`, `AirDataPublisher`), `Aerodynamics/`, `Propulsion/` (engines, propellers), `GroundReactions/` (gear, tyres, brakes, contact points, touchdown report), `MassBalance/` (`MassModel`, fuel system), `Structures/` (flexible wing), `Sensors/` (the physics of measurement: pitot-static, AoA vanes, TAT, strapdown inertial units, radio altimeter, compass, magnetometer, radio receivers), `Initialization/` (`TrimSolver`), `Analysis/` (`AeroProbe`), `Performance/` (take-off calculator). |
| `src/WingSim.Audio` | ~5.2 k | **Sound without MonoGame** (research 14 E2): the package sound format (`Document/`: `SoundDocument`, `SoundSet`), the sound model on the bus (`Model/`: `SoundEmitter`, `SoundScene`), propagation (`Dsp/`: ISO 9613-1 absorption, ground reflection, fuselage transmission loss, synthesised signals, third-octave bands), the allocation-free mixer and offline recorder (`Mixing/`), WAV/FLAC codecs (`Codecs/`) and the EPNL of ICAO Annex 16 (`Analysis/Epnl`). |
| `src/WingSim.Simulation` | ~3.2 k | `SimulationSession` (the loop), `FixedStepClock`, `AircraftEntity` (one aircraft: step order, placement on ground/in air, trimmed starts), `AircraftInstance` (bus + systems graph + scripts), the failure scheduler and the instructor station (`Failures/`), JSON scenarios (`Scenarios/`, `Setup/ScenarioSetup`), the take-off plan's inputs (`Performance/`: `TakeoffPlanning`, `TakeoffWeather` from the weather in force: manual, METAR or the 4D field), weather director, real-weather source, weather-field sources (GFS from NOMADS/AWS, ECMWF Open Data) and their cache. |
| `src/WingSim.Engine` | ~26 k | MonoGame (Native platform, Vulkan): the frame renderer and every render pass, glTF models and skinning, package animation, cameras, input and bindings, settings and presets, the UI toolkit, the flight setup's globe airport selector (`Globe/`), the audio device and session sound (`Audio/`, over `WingSim.Audio`). |
| `src/WingSim.Game` | ~9 k | The executable: `WingSimGame` (lifecycle, session state machine, driving `SimulationSession`), its render scene (`FlightScene`), menus, capture/automation options, MGCB content (DesktopVK: the shaders of `src/WingSim.Shaders`, fonts, textures); WingSim's MonoGame fork: the framework project of `monogame/framework`, and the build copies the runtime library (`monogame/runtime/bin/<rid>`, built from source, never committed; the build fails without it) next to the executable. |
| `src/WingSim.Shaders` | | The SM 6.0 shader library (DXC, no Wine): `Core/`, `Atmosphere/`, `Lighting/`, `Materials/`, `Ground/`, `Terrain/` includes and one effect per pass family in `Passes/` (`ComputeCheck.fx`: the first compute effect), built by the Game's content project with the fork's effect processor (`monogame/pipeline`). |
| `monogame/` | | **WingSim's fork of MonoGame v3.8.6** (MS-PL, `monogame/README.md`), source versioned here, nothing machine-built committed: `monogame/runtime` (the native runtime, C++: `src/` = MonoGame's `native/monogame` with WingSim's changes, small externals vendored, SDL2/FAudio fetched at pinned commits, `externals.txt`; `bin/<rid>/` git-ignored, built by `build.sh` locally and by CI for Windows and releases; `monogame-v3.8.6.patch`, the record of the changes, rewritten by `regenpatch.sh`; `repro/` verification programs), `monogame/framework` (MonoGame.Framework, C#, Native platform only, from source: the project `MonoGame.Framework/MonoGame.Framework.Native.csproj` that the Engine and the Game reference; beyond XNA: frame capture, `GpuTimestampPool`, compute (`GraphicsDevice.Dispatch`/`DispatchIndirect`, `EffectPass.IsCompute`), storage images (`Texture2D` with `TextureShaderAccess.ReadWrite`), `StructuredBuffer`, MGFX 12), `monogame/pipeline` (the effect processor the Game's `Content.mgcb` loads, `SpirvEffectProcessor`, over MonoGame's Vulkan effect compiler from source with compute passes, storage resources, the `cs_6_0`/`*_6_5` profiles and MGFX 12; built into `monogame/pipeline/bin`, git-ignored; `tests/WingSim.Tests/EffectCompilerTests` test it), `monogame/issues` (one document per change: need, cause, change, test), `monogame/upstream` (notes for the owner). |
| `tests/WingSim.Tests` | ~20 k | xUnit: unit tests, flight validation against published data, environment/world data, render maths and capture checks. |
| `tools/worldgen` (+ `tools/worldgen/airports/WingSim.AirportTool`) | | Offline scenery generation into `data/world` (terrain, imagery, surface, city, base map; airport data). |
| `tools/blender` | | Reproducible aircraft model pipeline (`tools/blender/README.md`): the 737 MAX 8 from source art (`b737max/`), and the FlightGear model converter (`fgconvert/`: AC3D + model XML → glTF parts, animations, `cockpit.json`; `a320/` drives it for the A320 family). |
| `tools/fgimport` | | `fgimport sounds` (a FlightGear aircraft's sound XML → `sounds/fg/*.json` in the `wingsim.sounds/1` format, WAV → FLAC, `SOUNDS-IMPORT.md`, credits) and `fgimport convert` (single recordings); `fgimport script`: a JSBSim script → a `*.scenario.json` with what has no equivalent listed (`ScriptConverter`); `fgimport systems`: a FlightGear aircraft's JSBSim systems and property rules → `data/aircraft/<id>/systems/*.json`, `interface.json` (map to WingSim, pending inputs, node types from the `-set.xml`, the map's string enumerations) and `IMPORT.md` (coverage, what is not translated, the Nasal-only inputs by file and workstream); `tools/fgimport/README.md`. |
| `tools/validation` | | Offline reduction of published validation data into test references: `nasa_eom/make_envelope.py` (NASA TM-2015-218675 check cases → `tests/WingSim.Tests/Data/NasaEom2015`), `jsbsim/asymmetric_thrust.py` (JSBSim's 737 free response to asymmetric thrust, the reference of `B737EngineOutTests`), `jsbsim/systems/run_jsbsim.py` (JSBSim running the A320's own system files on a stimulus: the traces of `A320ImportValidationTests` in `tests/WingSim.Tests/Data/A320Systems`), `jsbsim/a320_sanity.py` (the FlightGear JSBSim A320 trimmed at the A320 tests' conditions: a sanity comparison, never a data source), `jsbsim/takeoff_roll.py` (the nose-gear load and the lift coefficient against speed on a take-off roll in JSBSim's 737 and the FlightGear A320: the sanity shape of research 14 FECHA 1.8), `weather/make_fixtures.py` (GFS subsets, packing variants with ecCodes reference values, IGRA soundings with the GFS crops: `tests/WingSim.Tests/Fixtures/Weather`). |
| `.github/workflows` | | CI: `mgruntime.yml` (the MonoGame fork from source: the runtime for Windows and a portable Linux build on Ubuntu 22.04 / glibc 2.35, then on both the whole solution with that runtime (framework, effect processor, the game's shaders through it, the effect and architecture tests, the compute repro's build), on every change under `monogame/` or to the shaders, on demand, and the runtime jobs from releases; the macOS job is disabled for now) and `release.yml` (on a published GitHub release tagged `vX.Y.Z`: self-contained `WingSim-<tag>-win-x64.zip` and `-linux-x64.zip` with the versioned `data/`, attached to the release; the Game's `WingSimForkedRuntimePublish` target puts the runtime fork in the publish root). |
| `tools/fgaddon` | | FlightGear's FGAddon repository as an art source: `inventory.py` (ratings, FDM type, status of all 676 aircraft → `docs/research/data/fgaddon-inventory.csv`, summarised in research 15) and `fetch.sh` (resumable per-aircraft `svn export` into the git-ignored `assets/aircraft/FlightGear`, never overwriting the owner's copies). |
| `tools/starcatalog` | | `convert_bsc5.py`: the Yale Bright Star Catalogue (BSC5, CDS V/50) → the compact table embedded in `Environment/Celestial/BrightStarData.cs` (J2000 position, V, B−V); credits in its `CREDITS.md`. |
| `tools/textures` | | `prepare_ground_textures.py`: the ground and pavement material textures from CC0 ambientCG scans (albedo calibrated to measured values, normal, packed AO/roughness/height) → `Game/Content/Textures/Ground` (sources in its `CREDITS.md`). |
| `tools/materials` | | `make_pom_demo.py`: a material-override test scene (paved square and block with parallax occlusion mapping) for `--model` in the viewer, written under the git-ignored `assets/test`. |
| `tools/release` | | The README shipped in the release packages. |
| `tools/parity` | | Scene captures and their checks: `capture.sh` (groups `@regression`, `@core` = the owner's paths with an open defect, `@matrix` = views × conditions × times of the owner's paths, the frozen real weather included), `compare.py` (the no-regression check against the previous main's set: images, check metrics, ColorChecker ΔE, GPU ms per section), `run.sh` (one ad-hoc scene, optionally under the validation layers), `flickmap.py`, `cloudstats.py`, `tiling.py`, `cloudedges.py` (cloud edge stairs, width, grain and error against a supersampled reference), `hatch.py`, `lampstab.py`, `banding.py`. The target of a rendering change is the real reference photographs (`data/cache/reference-photos`), not a previous build. |

Project references (the real graph, from the `csproj` files; it is a DAG, not a chain):

```
Core ← Physics ← World
Core ← Environment
Core ← Sdk ← Scripting
Core, Sdk ← Systems
Core, Environment ← Packages
Core, Physics, Environment, Sdk, Packages ← FlightDynamics
Core, Physics, Environment, World, FlightDynamics, Packages, Sdk, Scripting, Systems ← Simulation
Core, Sdk, Systems, Packages ← Audio
Core, Physics, Environment, World, Packages, Simulation, Sdk, Audio ← Engine (+ monogame/framework: MonoGame Native, Vulkan) ← Game
```

The renderer runs on Vulkan (research 12). Rendering is accepted against real reference photographs at the MSFS 2024
level (CLAUDE.md); the former DesktopGL build is not a reference.

Rules: nothing below Engine references MonoGame; Physics knows no aircraft; FlightDynamics does not reference World (the
ground arrives through `Physics.IGroundProvider`); the renderer reads the package format (`Packages`), never the FDM directly.
`tests/WingSim.Tests/ArchitectureTests` fails on any reference outside this graph. XML docs are enforced (CS1591 as an
error) in the projects listed in `Directory.Build.props`: today Core, Physics, Environment, Sdk, Scripting, Simulation, Systems, Audio.

## Where is…

### Flight physics (one 240 Hz step)

The step order is `Simulation/AircraftEntity.Step`:

0. **Clock**: `Simulation/SimulationSession.Advance` (called by `Game/WingSimGame.Update`; `StepOnce` in headless runs) →
   `FixedStepClock.Accumulate` → `AircraftEntity.Step(1/240)`
   N times; frozen while paused, loading or after `damage.crashed`.
0.5. **Scenario and failures**: `Simulation/Scenarios/ScenarioRunner.Step` (if a scenario runs: rising-edge events,
   delays, ramps, random failures) → `Simulation/Failures/FailureScheduler.Step` (armed failures and their triggers).
   Both only write bus variables (`failures.*`, `controls.*`); not while the aircraft is being placed.
1. **Systems** run first: `AircraftInstance.Simulate` → the package's **systems graph** (`Systems/Runtime/SystemGraph.Step`:
   interface inputs from WingSim variables, the channels whose rate group ends now, FlightGear rules in their 60 Hz group,
   interface exports; `data/aircraft/<id>/systems/*.json`, research 14 A2) → `ScriptHost` → `OnSimulate` of
   `data/aircraft/<id>/scripts/*.cs` (flight controls and surface rate limits, gear sequencing, autobrake, warnings).
   They see the outputs of the previous step.
2. `FlightDynamics/Executive/FlightDynamicsModel.BeginStep` (the executive, JSBSim `FGFDMExec`): `MassModel.SyncFromBus`;
   ground below the CG (`IGroundProvider.Query`); height above MSL (ellipsoidal − `IGroundProvider.GeoidUndulation`,
   EGM2008 in the game); NED frame; **atmosphere and wind** (sampled at the MSL height) (`AtmosphereCoupling.Sample`:
   with a weather field in the snapshot the air and the mean wind come from this aircraft's
   `Environment/Weather/Field/FieldColumnCache.Sample` at its latitude, longitude and height, else from the snapshot's
   column → `Environment/Weather/AircraftWindCoupling.Update`: mean wind + features + Dryden linear/rotational
   turbulence + F-factor, held constant over the step); CG, mass, inverse inertia, TAS and `AirData` into `StepContext`; every
   component's `PreStep`: engine spool/EEC/EGT/**thrust**, gear strut/tyre/brake forces (**computed once and held over
   the RK stages**), control-surface device lags, downwash lag, stall separation state.
3. `Physics/RigidBody/RigidBodyIntegrator.Step` (RK4) calls `FlightDynamicsModel.ComputeLoads` 4 times: **the wind is
   removed from the CG velocity here** and the rotational gust (`AtmosphereCoupling.GustRateBody`) from the body rates;
   every `FlightComponent.AddLoads` adds body-axis force/moment about the CG:
   - aerodynamics: `FlightDynamics/Aerodynamics/AeroSurfaceComponent` (strips: local velocity incl. rotation, wind,
     downwash, body sidewash, slipstream; `AirfoilModel` polars; flaps/slats/spoilers, each device's profile drag by
     its published position and a flap's CLmax share per position (`ClMaxRatioSchedule`); ground effect; Mach;
     Goman–Khrabrov stall), `AeroBodyComponent` (fuselage, nacelles);
   - propulsion: `FlightDynamics/Propulsion/TurbofanComponent` (corrected thrust law F/δ = f(N1c, M), EEC ratings by
     pressure altitude), `TurboshaftComponent`, `PistonComponent`,
     `PropellerComponent` (+ `ActuatorDiscWake` slipstream) — each applies its thrust at its own position along its
     own line, so asymmetric thrust yaws (and, through the aerodynamics, rolls) the aircraft by itself;
   - ground: `FlightDynamics/GroundReactions/LandingGearComponent` (oleo with metering pin, `TyreModel`, `BrakeModel` + `AntiSkid`,
     `SurfaceFriction` by RWYCC), `ContactPointsComponent` (airframe scrape/crash points; its `TouchdownMonitor`
     reports landings);
   - structure: `FlightDynamics/Structures/StructureBeamComponent` (flexible wing driven by the strip loads).
   The EOM (`RigidBodyIntegrator.Evaluate`): J2 gravity, Coriolis, centrifugal, `I ω̇ = M − ω × (Iω + h)` with
   `h` = spinning fans/propellers (`IForceModel.InternalAngularMomentumBody`).
4. `FlightDynamicsModel.EndStep`: fuel burn through `MassModel` feeds, the **sensors' truth** of the step
   (`FlightDynamics/Sensors/SensorFrame.Update`, only with sensor components), component `PostStep` (bus outputs; the
   sensor components measure here), `Mass.Publish`, **air data** (`AirDataPublisher.Publish`), weather variables
   (`AtmosphereCoupling.Publish`). The package's avionics scripts read the sensors at the next step's systems pass.

Related: `FlightDynamics/Initialization/TrimSolver` (longitudinal trim on the full model; a control without grip at its start, e.g. thrust held
at a rating limit above an Airbus lever detent, is moved across its range before the system is declared singular), `Simulation/AircraftPlacement` behind
`AircraftEntity.PlaceInAir` (trim + inversion of the package control law so the cockpit controls hold it) and
`AircraftEntity.PlaceOnGround` (slope-aware placement, quasi-static settle), `FlightDynamics/Performance/` (take-off calculator, `performance.json`; its input for a runway start and the weather in force at the threshold: `Simulation/Performance/TakeoffPlanning`, `TakeoffWeather`, `TakeoffWeatherTracker`; the menu's plan is re-applied to the aircraft until the take-off roll, `Game/WingSimGame.Session.KeepTakeoffPlanCurrent`),
`FlightDynamics/Analysis/AeroProbe` (numerical wind tunnel: frozen condition, aerodynamic coefficients and stability/control derivatives; `SimHarness.Probe()` in tests).

### Flight conditions (air data)

`FlightDynamics/Auxiliary/AirData` (JSBSim `FGAuxiliary`): TAS, Mach, q̄, CAS, EAS, α, β, TAT from the air-relative
velocity, with the formulas in `Environment/Atmosphere/AirDataRelations` (impact pressure, CAS ↔ Mach, EAS, TAT).
Computed at the start of each step into `StepContext.AirData` (engines read Mach and q̄ from it) and after the step by
`AirDataPublisher.Publish` (called by `FlightDynamicsModel.EndStep`): `airdata.*` (TAS, CAS as `ias_kt`, EAS, Mach, α, β, α̇, β̇, indicated and true
altitude, AGL, VS, OAT, TAT, q̄, density altitude, the free-stream static and total pressures `static_pressure_pa`/`total_pressure_pa`:
the **truth**, what perfect probes would read; aircraft systems read the sensors instead, below); `airdata.alpha_valid`: the measured AoA is valid only above 60 kt CAS, which
stall warnings and the HUD honour, while `alpha_deg` stays the true α), `attitude.*`, `motion.*` (track, ground speed, flight-path angle,
nx/ny/load factor at the CG, `motion.pilot.*` at the package's `cameras.cockpitEye`, p/q/r), `position.*`,
`weather.*` (wind at the aircraft, F-factor, runway condition; the weather field's `source`, `field_age_h`, `field_stale`,
ISA deviation and the local QNH). The lifting surfaces compute their local flow per strip
and per RK stage from `LoadContext.AirVelocityBody` and `AngularRateBody`.

### Sensors and avionics (research 14 A4)

The flight model measures; the package computes. `FlightDynamics/Sensors/` components (`sensor.*` in
`flight_model.json`) turn the end-of-step truth (`SensorFrame`) into raw signals with their physics and failures:
`PitotStaticComponent` (probe recovery, drain, position error, Poiseuille lines, blockages → `pitot.<id>.pressure_pa`,
`static.<id>.pressure_pa`), `AoaVaneComponent` (`aoa.N.angle_deg`), `TatProbeComponent` (`tat.N.temperature_k`),
`InertialUnitComponent` (strapdown navigation with navigation-grade errors in `Inertial/`, alignment, ATT → `iru.N.*`
with attitude/heading/navigation validities), `RadioAltimeterComponent` (heightfield ray cast of the beam over
`IGroundProvider` → `ra.N.height_ft`, `.valid`), `StandbyCompassComponent`, `MagnetometerComponent`,
`NavReceiverComponent` (VOR/ILS/DME/ADF over `Core/Navigation/IRadioEnvironment`, implemented by
`World/Navigation/RadioEnvironment` over `NavaidDatabase`; the game builds one per world in `Game/WingSimGame.Radio`).
The avionics are package scripts over `Sdk/Avionics/AirDataComputer` (ADR computation on `Core/AirData/StandardAirData`),
`Sdk/Control/ArincLink` (label rate and transport delay) and `Sdk/Control/TriplexMonitor` (consolidation of three
sources): the A320's `scripts/ata34-navigation/Adiru.cs` (`adr.N.*`, `ir.N.*`, `adr.voted.*`, `ir.voted.*`, ADR/IR
DISAGREE, the ISIS) with its panel and supply in `AirDataInertialReferences.cs` (IR mode commanded to each unit, ADIRS
lights, battery backup); the 737's `scripts/Adiru.cs` (two ADIRUs, the disagree comparators, the ISFD). The A320's
imported FlightGear ADR graph reads the same sensor pressures (`import/fg-property-map.json`). Flight control laws read
only `adr.*`/`ir.*`/`ra.*`, never `airdata.*`/`motion.*` (research 14 A3 §2.6).

### Wind, weather and turbulence

`Environment/Weather/WeatherScenario` (menu, preset, METAR) → `WeatherScenarioMapper` → `WeatherSnapshot` (atmosphere
column, wind profile + `WindFeature`s such as gusts and microbursts, turbulence settings, clouds, medium, runway
condition) → `WeatherSystem.Snapshot`, read by the physics at step boundaries and by the renderer every frame.
`Simulation/Weather/WeatherDirector` runs transitions; `Simulation/Weather/AviationWeatherSource` fetches METAR/TAF.

**4D weather field** (research 14 B1, `docs/research/14-specs/B1-campo-4d.md`): with real weather the director asks a
`Simulation/Weather/GfsFieldSource` (NOMADS grib-filter subsets; AWS Open Data byte ranges for old cycles) or
`EcmwfFieldSource` (ECMWF Open Data, CCSDS) for a ±500 km region around the aircraft, cached in
`data/cache/weather/<model>` (`WeatherFieldCache`; offline: the latest cached cycle, held frozen). The GRIB2 is decoded by
`Environment/Weather/Field/Grib2` (own code: templates 5.0/5.2/5.3/5.42) into a `WeatherField` (SoA float arrays,
lat/lon × 21 isobaric levels × 2–3 times; `WeatherFieldBuilder`), corrected near the stations by
`Environment/Weather/Metar/MetarAnalysis` (METAR innovations, optimal interpolation, age weighting, the nearest TAF as
`TafTimeline`) and published as `WeatherSnapshot.Field` (`WeatherFieldState`). Each aircraft samples it through its
`FieldColumnCache` (`FieldColumnBuilder` column + gradients at ≤ 1 Hz, first-order per step); the snapshot's
`Atmosphere`/`Wind` become the field's column at the reference point for the renderer, blended by `FieldColumnBlend`
when the field or the analysis changes. Heights: the field keeps the model's geopotential; `Atmosphere/Geopotential`
converts the aircraft's geometric MSL height with latitude-dependent gravity.
The clouds' weather field drifts with each layer's wind from an integrated offset (`CloudLayers.FieldOffset`, carried
across transitions by `CloudLayers.ContinueDrift` in the director), at simulation time: physics (`LocalCoverage`,
`CloudTurbulence`) and `CloudRenderer` (`Time` = the session clock in flight) place the same clouds.
The aircraft's wind: `FlightDynamics/Atmosphere/AtmosphereCoupling` (per aircraft, at the CG, through `AircraftWindCoupling`) → applied in `FlightDynamicsModel.ComputeLoads`.

### Engines, throttles and asymmetric thrust

Each engine component reads its own levers from the bus (`throttleVar`, `reverserVar`, `fuelControlVar`,
`startSwitchVar`, `fuelShutoffVar` in `flight_model.json`; 737: `controls.throttle.1/2`, `controls.engine.N.*`) and
publishes `engines.N.*` (N1, N2, EGT, thrust, fuel flow, state, limits). The input layer (`Engine/Input/FlightInput`)
moves the **selected** levers (E, then 1..4; `input.engine_select`) or one lever (per-lever actions and axes), with the
package's detents and reverse interlock (`cockpit.thrustLevers`, `Engine/Input/ThrustLeverLayout`) and the start
controls of `cockpit.engineControls` (`Engine/Input/EngineControl`; the pause menu's Engines page).
A Boeing lever spans idle to the full take-off rating; an Airbus lever (`leverDetents` on the turbofan, the A320) selects
the rating by detent (CL, FLX/MCT, TOGA) in `TurbofanComponent` (`UpdateLeverRatings`, `LeverN1`), with FLX from
`fmc.takeoff.assumed_temp_c`.

### Failures and scenarios

A failure is a bus variable `failures.<system>.<item>.<mode>` registered by the component or script that implements it:
`failures.engine.N.{flameout, seize, fire, thrust_loss}` by every engine component (`FlightDynamics/Propulsion/EngineFailures`,
`TurbofanComponent`, `TurboshaftComponent`), `eec_hang` and `reverser_unlock` by the turbofan; the tyres and brakes of
each leg (`failures.<leg variables>.tyre_burst`, `.brake_loss`) by `GroundReactions/LandingGearComponent`; tank leaks and
(with `mass.pumpFailures`) boost pumps by `MassBalance/MassModel`; the gear uplocks by the packages' `LandingGear.cs`;
scripts with `Context.DefineVar`, reading them into the `Sdk/Control`
blocks with `BindFailure` (`Actuator`, `Sensor`, `Switchable`). The 737's fire protection (detection, warning, fire
switches, bottles) is the package script `data/aircraft/b737-max8/scripts/EngineFire.cs`. The package's catalogue
`failures.json` (`Packages/Failures/FailureCatalog`) tells the instructor station how to present them. Writers:
`Simulation/Failures/FailureScheduler` (armed failures with triggers, on the fixed step), `Simulation/Scenarios/ScenarioRunner`
(`data/scenarios/*.scenario.json`), the instructor station (`Simulation/Failures/InstructorStation`, `AircraftEntity.Instructor`:
fail now, arm, repair, repair all, disarm, the freezes `sim.freeze.position|altitude|fuel` applied by `AircraftEntity.Step`,
gusts as `WeatherSystem.AddEvent` and METARs through the game's `IScenarioWeather`; each action logged with its step, so
`SaveAsScenario` writes a scenario that replays the flight bit for bit; the scenario runner executes the same kinds through
it), the pause menu's Failures page (`Game/Menus/FailuresPage`, over the instructor station) and Scenarios page
(`Game/Menus/ScenariosPage`, `WingSimGame.Scenarios.cs`: lists `data/scenarios` and the user's `<config>/WingSim/scenarios`,
flies one through `Simulation/Setup/ScenarioSetup.Apply` (start, time, weather frozen, load into the `FlightSetup`; the
runner is attached at the placement), saves the flight through `ScenarioSetup.Header` + `InstructorStation.SaveAsScenario`;
`--scenario FILE` on the command line) and tests. The pause menu's Engines page (`Game/Menus/EnginesPage`) shows the package's start controls per engine. A placement
repairs everything (`FailureScheduler.Reset`, `FlightComponent.Repair`) and starts a new flight bit for bit: the flight model first
(`FlightDynamicsModel.Reset`: every `FlightComponent.Reset`, the components' bus outputs to their registered values, the wind
coupling, the mass model's rebuild point), then the systems graph and the scripts (`AircraftScript.OnReset`, with
`VarRef.Reset` for the declared initial values; the high-lift surfaces and the controls are the host's start state and
stay); `DeterminismTests.ReplacingThe*`.

### Flight controls and systems

Data-defined systems: a package's `systems/*.json` graphs (`WingSim.Systems`), imported from a FlightGear aircraft's
JSBSim system files and property rules by `tools/fgimport` (the A320's: `data/aircraft/a320-214/systems/`, with
`IMPORT.md` listing what Nasal produced in FlightGear, to rewrite in C# scripts). Their interface with the physics and the
cockpit is `systems/interface.json`, generated from the package's `import/fg-property-map.json`.
Package scripts, not engine code: `data/aircraft/<id>/scripts/FlightControls.cs` (column feel, surface travel and rate
limits, roll spoilers, speedbrake and auto-speedbrake, stabiliser trim, rudder limiter, yaw damper, flaps/slats),
`LandingGear.cs`, `AutoBrake.cs`, `StallWarning.cs`, `TakeoffConfigWarning.cs`, `ExteriorLights.cs`. The A320 splits the
law from the surfaces: `scripts/FlightControlLaw.cs` (a temporary direct law, stick → `fctl.cmd.*`, rudder travel
limiter, yaw damper; the A3 fly-by-wire laws replace it) and `scripts/FlightControlActuators.cs` (`fctl.cmd.*` →
`surfaces.*` rate-limited, speedbrake and ground spoilers, SFCC flaps/slats with CONF 1+F); its systems graph exports
nothing to the physics yet (`import/fg-property-map.json`). Fuel system:
`FlightDynamics/MassBalance/MassModel` (tanks as point masses, pumps, crossfeed, suction feed, starvation, the imbalance of
each declared tank pair) and `MassBalance/LoadSheet` (the package's fill order, CG envelope, weight and imbalance limits,
shared by the mass model and the menus); the aircraft's own logic is a package script: the A320's
`data/aircraft/a320-214/scripts/FuelSystem.cs` (outer-cell transfer at 750 kg, centre pumps AUTO/MAN, crossfeed, fuel used,
the systems graph's fuel inputs, FlightGear's engine and APU pipe tanks on which the graph's ignition runs an engine), the 737's `scripts/FuelIndication.cs` (IMBAL, LOW).
The A320's electrical, hydraulic and air data networks are still its imported graph (`systems/a320-electrical.json`,
`a320-hydraulic.json`, `a320-adr.json`); the package's scripts, by ATA chapter (research 14 P1 §2), produce what FlightGear's
Nasal and core fed them: `scripts/import/FlightGearCore.cs` (FlightGear's simulator clock, past its power-up inhibits for a
running start), `scripts/ata24-electrical/ElectricalPower.cs` (ELEC and EMER ELEC PWR panels, IDG disconnect latch,
`failures.electrical.*`), `scripts/ata29-hydraulic/HydraulicPower.cs` (HYD panel, reservoir fill, `failures.hydraulic.*`),
`scripts/ata34-navigation/AirDataInertialReferences.cs` (the ADIRS panel and supply: ADR operating flags, the IR mode
commanded to the inertial units, the ADIRS CP lights) and `Adiru.cs` (the ADR/IR avionics over the sensors, above). The RAT
(extended by the imported rule on a dual AC loss above 100 kt) reaches the exterior model as the graph exports
`hydraulic.rat.*` (`import/fg-property-map.json` "outputs"). No bleed or autopilot system yet (doc 10 §3.11-3.12). The building blocks for them (actuators, kinematics,
filters, PID, sensors) are in `Sdk/Control`; the package scripts do not use them yet (doc 09 step F2).

### Variable bus (who writes what)

`Sdk/Variables/VariableBus`. Families and producers: `controls.*` (package `variables.json`, written by
`Engine/Input/FlightInput` and menus), `surfaces.*`, `warnings.*`, `gear.position` (package scripts), `airdata.*`,
`attitude.*`, `motion.*`, `position.*`, `weather.*` (`FlightDynamicsModel`), `engines.N.*` (engine components; feed
and fuel flow also `MassModel`), `mass.*` (incl. `mass.cg_pct_mac` with a `mass.mac`, `mass.zero_fuel_kg`, the constants `mass.empty_kg`, `mass.empty_cg_x_m`, `payload.<station>.x_m`), `fuel.*` (tanks, their capacity, `fuel.imbalance.<pair>.*`; the A320's pumps, valves and fuel used from its `FuelSystem.cs`), `payload.*` (`MassModel`), `fctl.*` (the A320's flight control law and actuators), `aero.<surface>.*`
(`AeroSurfaceComponent`), `gear.<strut>.*` (`LandingGearComponent`), `structure.*` (`StructureBeamComponent`), the sensors' raw signals `pitot.*`,
`static.*`, `aoa.*`, `tat.*`, `iru.*`, `ra.*`, `nav.*`, `adf.*`, `compass.*`, `magnetometer.*` (`FlightDynamics/Sensors`),
the avionics words `adr.*`, `ir.*`, `isis.*`/`isfd.*`, `instruments.<side>.baro_*`, `adirs.*` (package ATA 34 scripts),
`damage.*` (gear, contact points, beam), `hydraulic.rat.*` (the A320 graph's RAT export), `systems.*`, `ecam.*`, `fmgc.*`, `fdm.*` (a package's systems graph:
FlightGear names by `Systems/Naming/FgPropertyPath`, units in the names; `fdm.*` = JSBSim's own properties, fed from
WingSim's by the interface), `failures.*` (registered by components and scripts; written by the
failure scheduler, scenarios, the instructor station), `input.engine_select` (host: the engine-select keys), `runway.*` (runway-condition overrides for scripts and tests; thresholds for the
touchdown report), `lights.*` (package), `fmc.takeoff.*` (take-off plan from the menu, kept current until the take-off roll), `sound.<name>.play`/`.stop`/`.param1–4` (package scripts through `Sdk/Audio/ISoundControl`, read by the sound model), `weather.rain_rate_mmh`/`hail_rate_mmh`/`snow_rate_mmh`/`precip_fall_speed_mps` (`AtmosphereCoupling`), `gear.<strut>.slip_speed_mps`/`.surface` (`LandingGearComponent`). Fuel and payload are also written by
the menus: the flight setup's load (`Game/WingSimGame.Session.ApplyLoad`: payload per station, fuel per tank from
`FlightSetup.FuelTanks` or the standard order) and the pause menu's Fuel & load page (`Game/Menus/FuelPage`, the instructor).

### Packages: loading and runtime

`Packages/AircraftPackage.Load` (manifest and documents) → `Simulation/AircraftEntity.Create` →
`FlightDynamicsModel.Load` (`flight_model.json` through `ComponentRegistry`) → `AircraftInstance.Create` (package
variables → bus, components `Bind`, systems graph `Register` (its outputs), scripts compiled and `OnLoad`, systems graph
`Bind` (its inputs: WingSim, scripts or declared pending values; anything else is an error), animation/light variables
validated — exterior model animations must read WingSim-produced variables, never an imported graph's own state
(`AircraftPackage.ExteriorAnimationVariables`) —, bus `Freeze`, systems `Initialize` (JSBSim's IC passes), `OnStart`). A placement (`AircraftEntity.PlaceOnGround`/`PlaceInAir`)
calls `OnReset` first and `OnPlaced` once its start state is published (`AircraftInstance.Placed`), so avionics links and
law integrators start from the placed state and not from what the placement's system settling left. Render side: `Engine/Graphics/Models/GltfModelLoader` (model), `Engine/Animation/PackageAnimator`
(`animations.json`), `Engine/Graphics/Lights/ExteriorLights` (`lights.json`), `Engine/Cameras` (package cameras and
dimensions). A parted model (`model/model.json`, research 14 E1) loads through `Engine/Graphics/Models/ModelComposer`
(parts marked `interior`, the flight deck, get a cabin map once loaded: `Engine/Graphics/Models/CabinVisibility`, six views
from the pilot's eye resampled into an octahedral map of the directions that leave through a window and its cosine-weighted
SH; `ModelInstance.Cabin`, read by Model.fx `CABIN_VISIBILITY` for the environment light inside the hull)
(one `GltfModelLoader` per part and the chosen variant, attachments re-parented onto an earlier part's node, rigid
nodes batched per material with a node palette, textures block-compressed by `BlockCompressor`); `ModelInstance`
shows a part only within its camera distance band (the flight deck within 25 m, its far LOD beyond); the flight deck's annunciators are evaluated each frame
by `Engine/Graphics/Cockpit/CockpitLamps` into the renderer's lamp buffer (per-vertex light ID `_LIGHTID`), and
`AircraftInstance` registers the cockpit's own state variables (owner `cockpit`). Format: `docs/AIRCRAFT_PACKAGES.md`.
**Load profile** (research 14 P1 §4): `Core/Diagnostics/LoadProfile`, ambient (`LoadProfile.Current`, flows into tasks
and parallel loops); the game starts one when an aircraft is selected (`StartPreview`), when Fly is pressed (continuing
the selection's) and for `--fly` (`WingSimGame.Session.StartLoadProfile`); each layer times its phase with
`LoadProfile.Measure`: package JSON (`LoadAircraft`), flight model (`AircraftEntity.Create`), systems graph read/register/
bind, Roslyn compile, `OnLoad`, initialisation (`AircraftInstance.Create`), glTF parse, texture decode, mipmaps, BC
compression, geometry (`GltfModelLoader`), GPU uploads and the world's GPU install (timed on the main thread by the queuer),
world build (`BuildWorld`), placement (`PlaceForFlight`), the first 5 flying frames (`ProfileFrame`). The console prints a
`LOAD PROFILE` table after them.

### Input

`Engine/Input/Bindings` (`InputAction`, `InputBinding`, `AxisBinding` with its thrust lever detent calibration,
`FlightAxis`, `InputBindings`, `InputFrame`: user-editable in Settings → Controls; `InputFrame.UpdateScripted` for
headless runs) → `Engine/Input/FlightInput.Update` once per frame → `controls.*` on the bus → scripts at the next step.
`Engine/Input/CockpitLayout` adapts to the package (levers, thrust lever detents and reverse interlock in
`ThrustLeverLayout`, engine start controls in `EngineControl`, flap detents, trim).

### Sound (research 14 E2)

A package lists its sound files in `package.json` `sounds` (`wingsim.sounds/1`, `docs/AIRCRAFT_PACKAGES.md` "Sound"):
the FlightGear import (`sounds/fg/*.json`, `tools/fgimport sounds`) and the package's own file (physical engine,
airframe, ground and weather sources from synthesised signals, warnings, patches of the imported sounds).
`Engine/Audio/AircraftSounds` (loader thread: `Audio/Document/SoundSet` merge, `Audio/Model/SoundEmitter` compiled on
the frozen bus, `Audio/Mixing/SampleBank` decoding FLAC and building the generators' signals on a background thread) →
per frame, after the cameras, `Game/WingSimGame.Audio.UpdateAudio` → `Engine/Audio/AudioEngine.Update` (aircraft pose
interpolated, listener from the camera with its space: cockpit, cabin or outside; the air) → `SoundEmitter.Update`
(the bus → each sound's state, gain, pitch; a 20 s history of the exterior sounds) → `Audio/Model/SoundScene.Update`
(retarded time, spreading, directivity, Doppler, the wall from inside, the ground reflection outside, categories, voice
pool) → `MixerParameters` → `Audio/Mixing/Mixer.Render` on `Engine/Audio/AudioOutput`'s thread (the device, 48 kHz
stereo through the runtime fork's FAudio) or on the simulation clock in `Audio/Mixing/OfflineRecorder`
(`--audio-capture`). The device output (`AudioOutput`) counts blocks and underruns and survives a device lost while playing;
playback applies `SoundScene.PlaybackGainDb` (`AudioEngine.CalibrationGainDb` + the listening level of `UserSettings.Audio`: the
A320 cockpit in cruise at −20 LUFS, `Audio/Analysis/Loudness`, ITU-R BS.1770) before the compressor and limiter;
measurements render without it. A camera listener moves with the aircraft (no Doppler from zooming or orbiting); the
runtime's SDL2 carries the PipeWire, PulseAudio and ALSA backends (`monogame/issues/010`). Aural warnings and callouts: package scripts drive `sound.<name>.*` (`Sdk/Audio/ISoundControl`).
Validation: `tests/WingSim.Tests/Audio` (certification EPNL of both packages against their TCDS, cockpit cruise level,
propagation, mixer, codecs, package checks).

### Ground contact

`Physics/Contact/IGroundProvider.Query(pointEcef)` → `GroundSample` (height above ground, elevation, normal, surface
type); `IGroundProvider.GeoidUndulation(lat, lon)` → N, for the MSL height of the air (the world owns the geoid).
Implementations: `World/GlobalWorld` (terrain tiles + airport surfaces + water/land class; `DeterministicPhysics`
reads a ground that does not depend on which tiles have streamed in, for replay), `World/AirportWorld`,
`World/FlatAirportWorld` (tests). The runway condition reaches each tyre through `GroundSample.Rwycc`/`ContaminantDepth`
(filled by the World from the airport under the point), combined in `LandingGearComponent` with the weather's
`weather.runway_*` and the `runway.*` bus overrides: the worst wins.

### Damage and crash

Latched flags on the bus: `damage.<point>` / `damage.crashed` / `damage.hard_landing` (`ContactPointsComponent`),
`damage.<strut>` / `.tyre` (`LandingGearComponent`), `damage.overstress` (`StructureBeamComponent`).
`FlightComponent.Repair` clears them on placement. The game freezes the clock on `damage.crashed`.

### The game session and loop

`Game/WingSimGame` (partials): `Update` (input, menus, background loads, simulation stepping through `Simulation/SimulationSession`, pose, cameras),
`Draw` (`FrameRenderer.Render` with `.FlightScene`, the `IFrameScene`: pass draws, lighting focus, pavement wetness), `.Session` (setup preview, world build with
`GameWorld`, aircraft load/placement, take-off plan, weather/time transitions), `.Shell` (`ISimulatorShell` for
`Game/Menus`), `.Globe` (the setup's globe rendered instead of the preview), `.Weather`, `.Companions`, `.Radio` (the world's radio navigation environment, the avionics' date), `.Skyglow`, `.Capture` (`CaptureController`: capture runs, read-back, acceptance
checks); thumbnails: `Game/ThumbnailService`. Background GPU uploads: `Game/MainThreadWork`.

### Flight setup: choosing the airport (the globe)

The flight being prepared is `Simulation/Setup/FlightSetup` (aircraft and load, airport and start, time, weather); the
setup screen's pages edit it (`Game/Menus`). The Location page (`Game/Menus/LocationPage`) is a globe airport selector:
- `Game/Menus/LocationGlobe`: the camera (`Engine/Globe/GlobeCamera`: grab-and-turn, zoom about the pointer, keys and
  gamepad, van Wijk–Nuij fly-to), the markers (`Engine/Globe/GlobeMarkerLayout` over the catalog's
  `World/Airports/AirportMarkerSet`: large airports from the whole globe, regional ones from 3 000 km, airfields from
  600 km, strips and seaplane bases from 200 km, heliports from 80 km), hover and selection, and the 2D layer
  (`Engine/Globe/GlobeOverlay`: decluttered labels, the selected airport's runways to scale with their numbers, the runway
  in use (`World/Airports/RunwayInUse`) with the wind of the weather in force, the start point), drawn under the panels;
- `Game/WingSimGame.Globe` renders it while shown (`Engine/Globe/GlobeRenderer` + `GlobeImagery`, `Globe.fx`) into the
  menu backdrop (with depth), instead of the 3D preview (still reachable: "View on the runway"), with the relief around the
  selected airport from the world's terrain tiles (`Engine/Globe/GlobeRelief`), which the markers, the close-up and picking share;
- a search result and a marker select through `LocationPage.SelectAirport` → `FlightSetup.SetAirport` (the catalog's
  same record: `IAirportCatalog.MarkerInfo`), so both start the same flight (`tests/.../Globe/GlobeSelectorTests`).
  The card lists the runways and the airport's frequencies (`IAirportCatalog.GetFrequencies`).

### Rendering (one frame)

`Engine/Graphics/FrameRenderer.Render`: lighting setup (shadow cascades, IBL, GTAO, local light culling) → sky → stars → opaque scene
(pavement `Graphics/Airport`, terrain `Graphics/Terrain`, city `Graphics/City`, aircraft `ModelRenderer`: node draws and
batched parts, `Model.fx` `*Batched` techniques reading the node palette and the lamp buffer) → motion
vectors → compute over the opaque scene (`FrameRenderer.SceneCompute`, an `ISceneCompute`; none by default, `Graphics/Compute/ComputeProbe` under `--check-compute`) → clouds (`Graphics/Clouds`) → the solar disc and the Moon over the sky pixels,
times the clouds' exact transmittance towards them (`SkyRenderer.DrawSunDisc`, `CelestialRenderer.DrawMoon`) → atmosphere and weather (`Graphics/Atmosphere`, `Graphics/Particles`: the medium up to the opaque depth, each sample seen through the clouds' transmittance function) → the clouds' TAA depth into the linear depth (`IVolumetricRenderer.MergeDepth`) →
transparents → TAA → light sprites (`Graphics/Lights`), overlays, lens flare → render scale (`HdrResampler`; below 1,
TAAU inside the TAA resolve or AMD FSR 1 in `FsrUpscaler`, chosen by `PostSettings.Upscaler` / `Upscalers.Effective`)
→ post (`Graphics/Post`: bloom, exposure, tonemap, SMAA/FXAA). The pass list is the XML summary of `FrameRenderer`. Shaders live in
`src/WingSim.Shaders` (SM 6.0; see its README).
The TAA (`Post/TemporalAntiAliasing`, `PostTemporal.fx`) keeps, beside its two colour histories, two RGBA8 trust targets:
frames since a pixel's history was last disturbed by a static depth edge sliding by parallax (or a moving object's colour
on the clouds); the rest treatment of still pixels (wide box, longer memory, kept thin features) waits for a full
jitter cycle of trust, so a hill passing the sea leaves no hatched curtain. A camera cut writes full trust (its history
is the current frame alone), so the rest treatment never waits after a cut.
The clouds (`Graphics/Clouds/CloudRenderer`, `Clouds.fx`; research 14 N1 §3.3–§3.5) are one ray per half-resolution
texel through every layer and the cirrus sheet in the order the ray meets them, up to the farthest surface of the
texel's 2×2 block of screen pixels, segments beyond 5 km with up to half the steps (`PS_March`: one texel per 4×2 block
of the history per frame in a rotating order, `CloudRendererSettings.MarchBlockTexels`, on the block grid so every lane
of a warp marches; `PS_MarchNeed` + `PS_MarchExtra`: in place, the texels whose history's first cloud is within 500 m or
whose history cannot stand for them, only in frames where a layer is within reach, the camera jumped or the view turned,
`CloudRenderer.ExtraMarchNeeded`). Each texel keeps the radiance, the total transmittance and the transmittance along the
ray as four node distances (`Atmosphere/CloudNodes.hlsli`); beyond 60 km a stratiform layer is a slab with its column's
optical depth and diffuse light. One history (`PS_Reconstruct`: reprojected along the cloud distance and the wind, a
visit blended at `TemporalBlend` × texels per block / 4 (half at rest) or 1/(n+1), clipped to the YCoCg + T box of the
texels marched this frame that see the same clouds, a near surface's texels apart, and pulled towards them with the
motion between visits). The composite evaluates, at each
pixel's own depth, the function of the four texels around it (no depth matching, no edge march). They write their own
motion for the TAA, blended by their opacity with the background's, and the resolve gives moving cloud pixels at least
0.4 of the current frame (`CloudCurrentWeight`): their reconstruction already averaged them.
`--cloud-reference ROWS[:history]` marches every pixel at full resolution, the reference `tools/parity/cloudedges.py`
measures stairs, grain and edge error against.
The light under the clouds is one model, the column transport (research 14 N1 §3.2, `Environment/Weather/CloudColumnTransport`,
its clouds' diffuse transmission bluer with optical depth, `TransmissionTint`, also on the GPU as `ColumnLayerTint`,
`Graphics/Clouds/CloudColumn`): the camera's column sets the scene's ambient (`CloudRenderer.ApplyAmbient`, after the sky
lighting), a map of columns around the camera (`Clouds.fx` `Column`) puts the layers in front of the clear sky and ground
in the IBL environment (`Ibl.fx`, `Atmosphere/CloudColumn.hlsli`), and its CPU twin
(`Lighting/CloudColumnRadianceField`) gives the diffuse SH. The haze is the clear sky's in-scatter relit by the light at
the camera (`Atmosphere/Sky.hlsli` `RelitInScatter`: the sky-lit part of the clear in-scatter replaced by the diffuse
light there, under a deck what its base sends down, and the sun's part as far as the clouds let it through), in the
scene's aerial perspective, the clouds' and the environment alike.
The sun's beam through the clouds is one model too, the transmittance cascades (research 14 N1 §3.1,
`Graphics/Clouds/CloudShadowCascades`, `Clouds.fx` `ShadowCascade`, `Atmosphere/CloudShadow.hlsli`): per-layer Beer maps
along the sun, near 512² over 60 km and far 256² over 800 km, read by every lit surface, the medium, the exposure meter
and the clouds' own light beyond their cone. The discs' transmittance is marched separately at full detail
(`Clouds.fx` `BodySlices`, 64 slices per disc summed by the disc's pixels, `Atmosphere/BodyTransmittance.hlsli`).
Sky lighting (`SkyLighting.Update`, before the frame) swaps in tables traced off the render thread: the sky and
aerial-perspective tables on its own worker (the environment map is rebuilt with the clouds' column map and with the
weather medium, `IVolumetricRenderer.ApplyMediumParameters`/`MediumVersion`, the medium pass's own field,
`Atmosphere/WeatherField.hlsli`; the clear-sky model `Environment/Celestial/AtmosphericScattering` is
computed at 15 wavelengths, `SpectralSampling`, and converted to sRGB through the CIE functions: the low sun and the
sunrise sky keep the spectrum's colour), the refraction table at the camera on the thread pool
(`Graphics/Atmosphere/RefractionCache`, only the first one traced on the render thread).

### Night lighting (local lights, reflections, shadows)

Every frame `FrameRenderer.Lights` (`Graphics/Lights/FrameLights`) is filled before rendering:
- the aircraft's lamps: `Graphics/Lights/ExteriorLights` (`lights.json`; also one `GroundBounce` light for the lamps'
  pools on the ground);
- apron floodlights: `Graphics/Airport/AirportScenery.AddFloodlights`;
- aeronautical lights within 60 m of the aircraft, grouped into at most 4 local lights with their beams:
  `AirportScenery.AddNearLights`.

`Graphics/Lighting/SceneLighting` then:
- ranks them into the frame's table of at most 40, uploaded as constants of every lit effect
  (`Lights/LocalLightBudget.SelectTable`: up to 22 lamps, then the best 16 apron floodlights, then the best 2 pool
  bounces, each group ranked on its own so the masts never push an aircraft lamp out);
- culls the table per 32-px screen tile on the GPU (`Lighting/LocalLightGrid`, `LightCull.fx`, after the half-resolution
  depth pre-pass): one RGBA32F texel per tile holds two 48-bit masks, the lights reaching the occupied depth slices of
  the tile's surfaces (opaque) and those reaching the camera-to-farthest range (glass), tested against reach sphere,
  shadow plane and cone; `Shading.hlsli` `AddLocalLights` loops over the tile's bits, so every lamp is shaded where it
  reaches and nowhere else. Surfaces of an `interior` model part (the flight deck) and glass seen from behind take only
  the lights with a shadow map (the hull casts, the glass does not: light through the windows);
- gives the two that light the aircraft most a shadow map (`Lighting/LocalShadows`, `LOCAL_LIGHT_SHADOWS` in
  Model.fx and Pavement.fx): apron floodlights and, from Medium up, the aircraft's own lamps over their whole cone
  (without a map a lamp lights through the airframe); the casters leave the `interior` parts out;
- at night builds the aircraft's second IBL atlas (`Lighting/EnvironmentLighting`). It holds the pools of the lights
  on the ground (`Ibl.fx` `GroundPools`) and the airport lights beyond 60 m (`AirportLights.fx` `Environment`, through
  `Lighting/IEnvironmentLights`). `ModelRenderer` binds it only while drawing the aircraft.

The lamps themselves are drawn as sprites with CIE 146 glare: `Lights/LightSpriteRenderer` (aircraft) and
`Airport/AirportLightRenderer` (airport). The latter also draws their wet-runway mirror (`AirportLights.fx` `Mirror`) in
the opaque pass. Both kinds of sprite are drawn after the TAA resolve (after the opaque scene without TAA), unjittered, so
the reconstruction filter does not soften their cores: `FrameRenderer.ResolvedLights` (`IResolvedLightSource`,
implemented by `AirportScenery`) draws the airport's against a copy of the opaque depth (`HdrTargets.OpaqueDepth`,
`HdrResampler.Copy`), dimmed by the clouds and the weather medium through `IVolumetricRenderer.ApplyTransmittanceParameters`
(`Atmosphere/CloudTransmittance.hlsli`, `Atmosphere/Medium.hlsli`).
Their occlusion is `Lights/LampVisibility` (`Lighting/LampVisibility.hlsli`): each frame a `Visibility` technique
(`Lights.fx`, `AirportLights.fx`) measures, per lamp, the share of its sharp image the jittered depth leaves visible
(registered with the jitter, with the depth slope so ground at a grazing angle does not hide a distant light), into one
RGBA32F texel per lamp that keeps the last 8 values (one TAA jitter cycle); the sprites are drawn with the mean, so a lamp
beside a silhouette neither blinks nor pops. Slots: the aircraft's sprites by `LightSprite.Slot` (the lamp's index in the
package), airports by ranges (`LampSlotAllocator`, `AirportGpu.EnsureLampSlots`).
`AirportScenery.AeronauticalIlluminance` measures what the airport's lights deliver at a point; capture runs print it.

### Automation, capture and checks

`Game/CommandLineOptions` (`--start`, `--fly`, `--keys`, `--trace` (+ `wx` weather line), `--real-weather`, `--weather-field`, `--scenario FILE` (a scenario's start, time, weather and load, running from the placement), `--weather-snapshot DIR` (real weather replayed offline from a frozen copy of the weather cache: the sources get `Simulation/Weather/OfflineHttpHandler`, their clock is the simulated time), `--set`, `--screenshot`, `--ui-screenshot` (menus incl. `setup-takeoff-oat` (the take-off page before and after a temperature change),
`setup-globe`, `setup-globe-region`, `setup-globe-close`, `setup-globe-airport`, `setup-globe-terrain`, `setup-globe-pick`, `setup-globe-search`, `setup-globe-keys` (the globe at five ranges, a selection through it and through the search, the reticle and hover card of keyboard/gamepad steering; they wait for the imagery and the relief tiles and print frame time, markers, labels, relief and with `--gpu-timing` the GPU sections; `--globe-all-markers` shows every class at any range, a stress measurement), `setup-location-runway`, `setup-time-change` (a time edit through the time page's path: when the sun reached its elevation and when the exposure caught up with its target), `pause-engines`, `pause-failures`, `pause-fuel`, `pause-loadsheet`, `setup-fuel`, `setup-loadsheet`, `settings-engine-keys`, `settings-lever-axes`, `settings-sound`; with `--dump-frames` a menu screen is recorded as the user sees it once the preview's terrain has settled, `WingSimGame.Shell.RecordMenuFrames`), `--dump-frames`,
`--benchmark`, `--check-flicker|ghosts|haze|exposure|night-colour|lamps` (`--ghost-background M`: ghosts judged on a cloud
base or fog too; `--check-lamps` with `--still-lights`: every lamp's
energy in the HDR image frame to frame, `FrameRenderer.CaptureLampLayer`), `--gpu-timing`, `--aa`, `--render-scale`, `--upscaler`,
`--head` (cockpit camera pose for captures), `--hidden-window`/`--show-window`, `--cold-and-dark` and `--set-at T:VAR=VALUE,…`
(an engine start scripted on the bus), `--audio-capture PATH` with `--audio-listener camera|ground:ALONG,SIDE,HEIGHT`
(the sound on the simulation clock into a float WAV, the LAeq/LZeq of each second with the loudest sounds (`SoundScene.Playing`) and the sound model's CPU printed;
`Game/WingSimGame.Audio.cs`), `--audio-sweep zoom|orbit:X,Y,Z` with `--audio-sweep-tone LO,HI` (a scripted orbit camera during the
capture, reported every 100 ms by `Audio/Analysis/WindowMeter`: level, centroid, tone, block steps), `--sound` (the device in an
automation run), `--check-audio-device [S]` (the real device path: S seconds streamed in normal play with the window hidden, blocks, underruns,
mix time, frame time and the share spent presenting, exit code 6 on a failure or a mean frame above 50 ms)…),
`Game/FlightTrace`,
`Engine/Graphics/{TemporalStability, GhostTrailCheck, HazeVeilCheck, NightColourCheck, LampStabilityCheck, GpuProfiler}`; capture runs also print
the model draw calls per frame by pass (`ModelRenderer.DrawCalls`) and the `MODEL` load report (time, VRAM per part);
`--lamp-test` lights every cockpit lamp. GPU timestamps:
`Engine/Graphics/GpuProfiler.cs` over the MonoGame fork's `GpuTimestampPool` (the Clouds section has sub-sections, Opaque has Buildings and
AirportLights; the report gives the mean and the median per section, the median for comparing builds). The light report
of a capture adds the camera's cloud column (`CloudColumn.DescribeCameraColumn`: optical depth and coverage per layer,
the share of the light on the top that reaches the ground). With `--gpu-timing` a capture holds 150 warm-up frames after the terrain settles
(`WingSimGame.Capture.cs`, `GpuWarmupFrames`) so the GPU times at its boost clock. Capture runs and a recorded setup
preview (`--ui-screenshot` with `--dump-frames`) advance 1/60 s per frame (`CaptureController.FrameStep`), the render's
animation clock too (`RenderContext.Time` sums the frame steps, `WingSimGame._renderClock`), whatever the read-back and
the PNG write cost. Every capture reads its pixels in `Game/WingSimGame.Capture.cs` `ReadOutput`, always through an off-screen target. Rendering
regressions: `tools/parity` against captures of the previous `main` (a no-regression check; acceptance is against real
reference photographs, CLAUDE.md).

Those read-backs (`GetData`) submit and wait for the frame, so frames never overlap in a capture and CPU–GPU races cannot
show. `--check-glitches N` (`Game/WingSimGame.GlitchCheck.cs`) runs the game as in normal play: back buffer, vsync,
frames in flight. It reads the presented frames through the runtime fork's asynchronous capture
(the MonoGame fork's `GraphicsDevice.BeginFrameCapture`/`TryPopFrame`) and judges them with `Engine/Graphics/FrameGlitchCheck`:
black or undrawn frames, and regions that jump and come back within four frames. Options:
- `--glitch-zoom FAR,NEAR` sweeps the setup screen's orbit camera;
- `--glitch-dump DIR` writes the frames;
- `--glitch-as-user` uses the saved settings;
- keyboard and mouse are ignored during the check.

The regression set is `tools/parity/glitches.sh`.

`--check-compute` (`Game/WingSimGame.ComputeCheck.cs`, research 14 R2.0) is the acceptance of the MonoGame fork's compute
path in normal play: once the scene settles, `Engine/Graphics/Compute/ComputeProbe` (`Passes/ComputeCheck.fx`) joins the
frame as its `ISceneCompute` (a raster copy of the linear depth, a dispatch that reads it and a 64 MB `StructuredBuffer`
and writes a storage image, a draw that samples the image; compared bit for bit), then 16 uploads of 64 MB run on a
worker thread while the frames go on: frame intervals, draw CPU, `Update`, `Present` and GPU time before, during and
after, and the same upload on the render thread for comparison (exit code 9 on a mismatch or a stall).

Automation windows: `--hidden-window` (default for `--screenshot`, `--dump-frames` and `--ui-screenshot`) keeps the window
hidden through the runtime fork's `MG_HIDDEN_WINDOW` (`Game/NativeEnvironment` sets it before the device exists);
`--show-window` overrides it.

### Tests

`tests/WingSim.Tests` (see its README): harnesses (`SimHarness`, `PackageHarness`, `TakeoffHarness`, `GearRig`,
`PropulsionRig`; `SimHarness.Probe()` wraps the FDM's `AeroProbe`), 737 validation (`B737*Tests`, `FlightValidation/`, `Performance/`), environment, world,
rendering maths. The flight setup's globe: `Globe/GlobeSelectorTests` (projection, picking and the GPU matrix agree; drags and zooms keep the ground under the pointer; the fly-to path; markers by class, range and horizon; the runway in use; frequencies; a pick on the globe starts the same flight as the search). The weather field (research 14 B1): `Weather/` (`Grib2Tests` against ecCodes, `WeatherFieldTests`
continuity/cost/allocation, `IgraValidationTests` against radiosondes, `MetarAnalysisTests`, `FieldJumpTests` (a new field after a reposition starts clean), `TafTests`,
`FieldSourceTests` with a fake NOMADS, `FieldFlightTests` = the 737 in the real field), fixtures in
`Fixtures/Weather/{Gfs,Igra,Taf}` built by `tools/validation/weather/make_fixtures.py`. Correctness guards of the core (research 14 A0): `NasaEomCheckCaseTests` (kernel against NASA
TM-2015-218675), `EnergyAuditTests` (work of the loads through `IIntegrationObserver`),
`FlightValidation/StepConvergenceTests` (240/480/960 Hz), `DeterminismTests` (bit-identical repeat, interleaved
aircraft, reset, deterministic ground). Fuel and load: `FuelSystemTests`, `FuelImbalanceTests` (heavy wing → wheel vs an analytic
moment balance), `LoadSheetTests`, `A320/A320FuelSystemTests`; the A320's electrical power: `A320/A320ElectricalTests`
(10 minutes of normal flight with the RAT stowed and AC 1/2 at 115 V, no imported latch or fault light set; the RAT and
the emergency generator on a dual AC loss against FCOM DSC-24-20); air-start robustness: `PlacementRobustnessTests`. Sensors and avionics (research 14 A4): `Sensors/` (`SensorRig`, a
sensor-only model on a prescribed trajectory; pitot-static, air data calibration against CS 25.1323/1325, RVSM and ICAO
cold-temperature, AoA vanes, strapdown navigation and the IRU modes, radio altimeter, compass, radio receivers) and
`A320/A320AdirsTests` (the A320's ADIRS in flight, consolidation and rejection, XL888T, the ADIRS panel and supply, the
radio altimeters, no allocation). The A320 flight model (research 14 FDM-A320, S1): `A320/` (`A320Harness`,
`A320Takeoff` = the A320's `TakeoffProfile` for `TakeoffHarness`; flight, engine, ground, take-off, engine-out, landing,
climb/cruise/descent, handling-quality, wing-flex and performance tests against the Airbus AC, TCDS and ICAO EEDB; matrix
in backlog 08 §12; `tools/validation/jsbsim/a320_sanity.py` is the FlightGear JSBSim sanity check). The converted A320
model: `CockpitControlDirectionTests` (every animated pilot control, posed by the runtime's `PackageAnimator`, moves with
its input: sidesticks, pedals and toe brakes, thrust levers, speed brake and flaps levers, pitch trim wheel, tiller, gear
lever, a sample of switches; the lamps riding animated nodes aim forward, toed out, onto the wing or the fin;
the 737 has no animated cockpit), `A320/A320ModelTests` (parts and variants, every bound
node exists and has a producer, pick volumes, light IDs, the rig follows the beam, eye point), `ModelPartsTests`
(look-at, visibility, block compression), `AircraftScaleTests` (span, length, height, track, wheelbase vs the
manufacturers' documents). Engines without a package in the repository stay validated on the stand from
`Fixtures/Propulsion` (`PropulsionRig.FromFixture`: the T56-A-14 with its 54H60 propeller in `TurboshaftTests` and
`PropellerLoadsTests`). Sound (research 14 E2): `Audio/` (`AircraftSoundRig`: a package flown in the `SimHarness` with its whole sound set rendered
offline at microphones; `CertificationNoiseTests`: the Annex 16 lateral, flyover (with the cutback) and approach EPNL of
both packages against their EASA noise TCDS; `GroundIdleNoiseTests`: the engines at ground idle around the parked aircraft against the taxiway measurements of ACRP 11-02 Task 8; `CockpitNoiseTests`: the A320 flight deck in cruise against measured
levels; `PropagationTests`, `SpaceTests`, `GeneratorTests`, `EpnlTests`, `MixerTests` (with the CPU budget per block),
`CodecTests`, `SoundModelTests`, `PackageSoundTests`, `FgSoundImportTests`, `AudioOutputTests`, `LoudnessTests` (EBU Tech 3341),
`PlaybackLoudnessTests` (cockpit and runway loudness through the playback chain)). The simulator's neutrality: `ArchitectureTests` (the project graph) and
`AircraftNeutralityTests.NoAircraftNamesInEngineCode` (no package id, aircraft type or manufacturer name in the code or
the strings of `src/`; comments excepted; an allow-list with a reason per entry). The documentation rule's structural half: `DocumentationTests` (projects, folders, tools, shaders, package scripts and
specifications must be documented and indexed). The default aircraft is not in the
code: the command line, else the last flight (`UserSettings.LastFlight`), else the first installed package
(`Game/WingSimGame.Session.InitialiseSetup`).

### Airports (workstream W3)

Data → layout (all in `World/Airports`):
- **Sources:** `Database/AirportCatalog` (OurAirports runways, frequencies (stored in the database since format 2), the stand list for the menus, the map markers `AirportMarkerSet`),
  `Osm/OverpassClient` (OSM extract per airport, cached in `data/world/osm`, query version `QueryVersion`; stale
  extracts refresh in the background), `Osm/OsmAirportExtractor` (OSM → `AirportFeatures`: taxiways, taxilanes and
  stand lead-ins, aprons, stands and gates, buildings, signs, windsocks, jet bridges, service roads, fences, light
  masts), packages in `data/airports`.
- **Layout:** `AirportLayoutFactory` → `AirportLayout` (runways, `AirportElevationModel`, `PavementGeometry`: the
  triangulated pavement pieces in depth layers, markings, the physics lookup grid). Stands: `StandEnvelope` (the
  parked aircraft and its Annex 14 clearance, sized from the lead-in line); `ApronInference` paves what the OSM aprons
  leave out around the stands (morphological closing, `PavementGeometry.LayerApronFill`).
- **Lights and furniture:** `AirportLightingGenerator` (runway/taxiway/approach lights), `ApronFloodlighting` (high
  masts: mapped ones, else between stands and along apron edges, never in a stand envelope or a taxilane's object-free
  distance; per-vertex pavement illuminance), `AirportFurniture` (signs, windsocks, ILS, approach structures, fences,
  jet bridges), `RunwayLineUp` (take-off line-up position). `LoadedAirport` holds a streamed airport and its
  flattened-terrain blend; `AirportStreamer` loads them around the aircraft.

Rendering (`Engine/Graphics/Airport`): `AirportScenery` (builds each airport's GPU data on a worker:
`AirportCpuData`/`AirportGpu`), `PavementMesh` + `PavementRenderer` (two passes: a depth+stencil layer pre-pass, then
each layer shaded only where it is visible; skirts on open edges with a flat shader; budget line in the capture
report), `BuildingMesh`/`BuildingMaterials`, `FurnitureMesh`/`FurnitureRenderer` (batched per cell, distance and
frustum culled; windsocks posed by the wind), `AirportLightRenderer` (light sprites), `AirportGroundMap` (the terrain
shader's airport raster). Gate placement: `Simulation/AircraftEntity.CgForNoseGearAt` (nose gear on the stop point).

### World data on disk

Curated, versioned: `data/aircraft` (two packages: `a320-214` and `b737-max8`; the E-2D, E-3A, KC-135R and P-3C are in
the git tag `aircraft-archive-2026-10-15`, research 14 P1 decision 11), `data/airports`, `data/weather`, `data/scenarios` (`*.scenario.json`), `data/world/landmarks.json`.
Generated, git-ignored: `data/world/{tiles,imagery,surface,city,sources,airports,osm}` and `data/cache` (weather:
`data/cache/weather` METAR/TAF responses, `weather/gfs` and `weather/ecmwf` field subsets and crops; validation
downloads in `data/cache/validation`), located by `Core/IO/DataPaths`.
