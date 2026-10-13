# WingSim code map

Where every responsibility lives. **Read this before searching the code; update it in the same commit as any change
that adds, moves or removes a responsibility, project, public type or data file** (hard rule, see `CLAUDE.md`).

## Projects

| Project | Lines | Responsibility |
|---|---|---|
| `src/WingSim.Core` | ~1 k | Doubles-precision maths (`Vec3d`, `Quatd`, `Mat3d`), WGS-84 and EGM2008 geodesy, the world magnetic model (WMM2025), units, data paths (`IO/DataPaths`). No dependencies. |
| `src/WingSim.Physics` | ~0.2 k | The rigid-body core only: `RigidBodyState` (ECEF position/velocity, attitude quaternion, body rates), `MassProperties`, `RigidBodyIntegrator` (RK4 in rotating ECEF: gravity, Coriolis, centrifugal) and the ground-contact contract `IGroundProvider`. It knows nothing about aircraft. |
| `src/WingSim.Environment` | ~9 k | The air the aircraft flies in: US-1976 atmosphere, humidity and visibility, the weather state (`WeatherScenario` → `WeatherSnapshot`), wind profile and shear, Dryden/von Kármán and cloud turbulence, gusts, microbursts, METAR parsing, sun/moon, ocean waves, and **`AircraftWindCoupling`** (the wind, gust and turbulence velocity seen by an aircraft). |
| `src/WingSim.World` | ~18 k | The ground: global terrain tiles and streaming, satellite imagery and land-cover layers, airports (OurAirports, OSM, packages, layouts, pavement geometry, lighting, furniture), city buildings, and `GlobalWorld` (the `IGroundProvider` the physics queries). |
| `src/WingSim.Sdk` | ~0.2 k | Public API for aircraft packages: the variable bus (`VariableBus`) and `AircraftScript`. |
| `src/WingSim.Scripting` | ~0.2 k | Roslyn compilation and hosting of package scripts (`ScriptCompiler`, `ScriptHost`). |
| `src/WingSim.Aircraft` | ~11 k | **The flight dynamics model (FDM)**: package loading, the component registry, aerodynamics, propulsion, landing gear, structure, mass, trim and performance. This is where the flight physics is. |
| `src/WingSim.Simulation` | ~1 k | Orchestration: the 240 Hz fixed-step clock, `AircraftEntity` (one simulated aircraft: flight model + rigid body + ground), weather director and the real-weather source. |
| `src/WingSim.Engine` | ~26 k | MonoGame: the frame renderer and every render pass, glTF models and skinning, cameras, input and bindings, settings and presets, the UI toolkit. |
| `src/WingSim.Game` | ~9 k | The executable: game loop, menus, capture/automation options, MGCB content (shaders, fonts, textures). |
| `tests/WingSim.Tests` | | xUnit: unit tests, flight validation against published data, render/capture checks. |
| `tools/worldgen` | | Offline scenery generation into `data/world` (terrain, imagery, surface, city, base map). |
| `tools/blender` | | Reproducible aircraft model pipeline. |

Dependencies point one way: Core ← Physics ← Environment/World ← Sdk ← Aircraft ← Simulation ← Engine ← Game.

## Where is…

### Flight physics (one 240 Hz step)

1. `Simulation/FixedStepClock` advances fixed 1/240 s steps; `Simulation/AircraftEntity.Step(dt)` runs one.
2. `Aircraft/FlightModel/AircraftFlightModel.BeginStep` samples the environment: atmosphere at the aircraft,
   `Environment/Weather/AircraftWindCoupling` (mean wind + shear + gusts + turbulence → wind in NED and the gust
   rates in body axes).
3. Every component adds forces and moments in body axes (`FlightComponent` subclasses, built from the package's
   `flight_model.json` through `ComponentRegistry`):
   - aerodynamics: `Aircraft/Aerodynamics/AeroSurfaceComponent` (lifting surfaces split into strips: local
     velocity incl. rotation and wind, airfoil polars from `AirfoilModel`, stall with Goman–Khrabrov lag, flaps,
     slats, spoilers, ground effect, Mach), `AeroBodyComponent` (fuselage, nacelles);
   - propulsion: `Aircraft/Propulsion/TurbofanComponent`, `TurboshaftComponent`, `PistonComponent`,
     `PropellerComponent` (+ `PropellerSlipstream`) — each engine applies its thrust at its own position and line, so
     asymmetric thrust produces yaw and roll by itself;
   - ground: `Aircraft/Gear/LandingGearComponent` (oleo strut with metering pin, `TyreModel`, `BrakeModel` with
     anti-skid, `SurfaceFriction` by runway condition), `ContactPointsComponent` (airframe scrape points);
   - structure: `Aircraft/Structures/StructureBeamComponent` (flexible wing, modal beam).
4. `Aircraft/FlightModel/MassModel` gives mass, CG and inertia (fuel burn moves them).
5. `Physics/RigidBody/RigidBodyIntegrator` integrates the sum in rotating ECEF (RK4).
6. `AircraftFlightModel.EndStep` publishes outputs on the variable bus; package scripts
   (`data/aircraft/<id>/scripts/*.cs`, e.g. `FlightControls.cs` for the 737 column feel) run against the bus.

Related: `Aircraft/FlightModel/TrimSolver` (trims the aircraft for starts and tests),
`Aircraft/Performance/` (take-off performance calculator, `performance.json`).

### Weather and wind

`Environment/Weather/WeatherScenario` (what the user or METAR asked for) → `WeatherScenarioMapper` →
`WeatherSnapshot` (one physical state: atmosphere column, wind layers, turbulence, clouds, precipitation, runway) →
used by both the physics (`AircraftWindCoupling`) and the renderer. `Simulation/Weather/WeatherDirector` blends
transitions; `Simulation/Weather/AviationWeatherSource` fetches real METAR/TAF.

### Rendering (one frame)

`Engine/Graphics/FrameRenderer.Render`: lighting setup (shadow cascades, IBL, GTAO) → sky → stars → opaque scene
(pavement `Graphics/Airport`, terrain `Graphics/Terrain`, city `Graphics/City`, aircraft `ModelRenderer`) → motion
vectors → clouds (`Graphics/Clouds`) → atmosphere and weather (`Graphics/Atmosphere`, `Graphics/Particles`) →
transparents, light sprites (`Graphics/Lights`) → post (`Graphics/Post`: TAA, bloom, exposure, tonemap). Shaders live in
`src/WingSim.Game/Content/Shaders` (ps_3_0 limits: 224 constants; see `docs/ARCHITECTURE.md`).

### Airports (workstream W3)

Data → layout (all in `World/Airports`):
- **Sources:** `Database/AirportCatalog` (OurAirports runways, frequencies, the stand list for the menus),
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

Curated, versioned: `data/aircraft`, `data/airports`, `data/weather`, `data/world/landmarks.json`.
Generated, git-ignored: `data/world/{tiles,imagery,surface,city,sources,airports,osm}` and `data/cache`, located by
`Core/IO/DataPaths`.

## To be expanded

This first version maps projects and the main flows. Each project gets a `README.md` with its main types; every
workstream extends this file as it touches an area.
