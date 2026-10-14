# WingSim.Tests

xUnit suite: unit tests, flight validation against published data (Boeing APD/AFM/FCOM, FAR/CS-25, MIL-F-8785C,
NASA/ESDU, JSBSim cross-checks), environment and world data tests, and render/shader math and capture checks.
**Must stay green** (`dotnet test WingSim.sln`); flight-model changes must keep `B737FlightTests` and
`B737GroundTests` green. On the owner's machine, run with limited parallelism (`-m:4`; the PC freezes under full load).

## Layout

| Area | Files | What it validates |
|---|---|---|
| Harnesses and rigs | `SimHarness` (737 on `FlatAirportWorld` with simple autopilot loops; `SimHarness(stepHz)` / `StepSeconds` for other step rates), `PackageHarness` (any package), `Boeing707FamilyHarness`, `Performance/TakeoffHarness`, `GearRig` (drop rig, 25.723), `PropulsionRig` (engine stand / wind tunnel), `SimHarness.Probe()` (the FDM's `FlightDynamics/Analysis/AeroProbe` at the current condition), `AllocationAssert`, `TestGeoTiff` | Shared drivers; each assembles world + weather + `AircraftEntity` (see doc 09 §3.5 on duplication). |
| 737 flight model | `B737FlightTests` (take-off, cruise, stall), `B737GroundTests`, `B737AeroCharacteristicsTests`, `StabilityDerivativeTests`, `B737HandlingQualityTests`, `B737EngineTests`, `B737EngineOutTests`, `B737GearTests`, `B737SpeedbrakeTests`, `B737ColumnFeelTests`, `B737WingFlexTests`, `B737StartAndWarningTests`, `B737PackageTests`, `TrimSolverTests`, `FuelSystemTests`, `GroundConditionTests` | Published 737 data and FAR 25 requirements. |
| Flight validation (`FlightValidation/`) | `PitchResponseTests`, `DynamicModesTests`, `ManeuverTests`, `CrosswindApproachTests`, `LandingDistanceTests`, `TakeoffRollTrackingTests`, `GroundOperationsTests`, `NoseGearRollTests`, `BrakeKeyTests`, `KeyboardPitchTests`, `KeyboardHoldModeTests`, `SpeedbrakePlayerTests`, `StepConvergenceTests` (touchdown, maximum braking and take-off roll at 240/480/960 Hz: ≤ 1 % / ≤ 0.5 % against 960 Hz, observed order reported) | Handling qualities and operations through the player's control path; matrix in `docs/research/08` §7. |
| Performance (`Performance/`) | `TakeoffFieldLengthTests`, `TakeoffPerformanceCalculatorTests`, `TakeoffPerformanceFitTests`, `RealAirportTakeoffTests`, `ClimbCruiseDescentTests`, `EnvironmentEffectsTests`, `TurbofanRatingTests`, `AirportPlanningCharts`, `TakeoffMatrixReport` | Boeing D6-38A004 field lengths, climb/cruise/descent, density effects; doc 07. |
| Other aircraft and propulsion | `P3CFlightTests`, `E2DFlightTests`, `E3aTests`, `Kc135rTests`, `Boeing707FamilyLightTests`, `PropAircraftPackageTests`, `PropellerTests`, `PropellerLoadsTests`, `PistonEngineTests`, `TurboshaftTests`, `AircraftScaleTests` | Package-specific data (NATOPS, NACA TR-640…), published dimensions. |
| Failures and scenarios | `ScenarioRunnerTests`, failure tests in `B737EngineTests` (seizure, flame-out, power loss, fire), `B737EngineOutTests` (asymmetric thrust vs JSBSim, V1 cut vs the AFM gradient) | Rising-edge triggers, repeats, durations, seeded randomness; a JSON scenario and the equivalent C# test give bit-identical traces (doc 10 §3.1). |
| Simulation loop | `SimulationSessionTests`, `DeterminismTests` | Fixed steps from frame time, pause/hold/crash freeze, interpolation, `StepOnce` = entity step bit for bit; the same 3-minute flight (turbulence, cloud turbulence, weather transition, engine cut and relight, flexible wing) twice bit for bit, two aircraft interleaved, a reset against a new aircraft, the deterministic ground of `GlobalWorld`. |
| Architecture | `ArchitectureTests` | Project-reference graph and "no MonoGame below Engine" (CLAUDE.md layering). |
| Physics kernel and core | `RigidBodyTests`, `NasaEomCheckCaseTests` (NASA TM-2015-218675 cases 1–3: every variable inside the envelope of the published simulations ± a floor; invariants), `EnergyAuditTests` (Jacobi integral + rotational energy against the RK4-weighted work of the loads: NASA brick, 737 glide with engines cut, ground roll with held gear forces), `GeodesyTests`, `WorldMagneticModelTests`, `BeamTests`, `VariableBusTests`, `DataPathsTests`, `AirDataTests`, `ControlBlockTests` | EOM, WGS-84, WMM, beam FE, bus, air-data relations and outputs (with the geoid: `AltitudeMslUsesTheGeoid`), control blocks (analytic responses). |
| Environment | `AtmosphereTests`, `AtmosphereColumnTests`, `DrydenTurbulenceTests`, `CloudTurbulenceTests`, `WindProfileTests`, `WindShearTests`, `WeatherScenarioTests`, `WeatherSnapshotTests`, `WeatherCouplingTests`, `WeatherPhysicsTests`, `MetarParserTests`, `RealWeatherFixtureTests`, `CelestialTests`, `SunPositionTests`, `SolarDayTests`, `CloudTests` | US-1976, MIL-F-8785C, METAR fixtures, ephemerides. |
| World | `TerrainTests`, `WorldLayerTests`, `AirportDataTests`, `AirportLayoutTests`, `AirportFurnitureTests`, `AirportPackageTests`, `AirportCatalogTests`, `AirportScaleTests`, `CityTests`, `CityAirportTests`, `RunwayLineUpTests`, `HeavyGroundPlacementTests`, `PavementCostTests` | Tile codecs, Annex 14 scale, OurAirports/OSM extraction, city baking. |
| Rendering maths and checks | `SceneLightingMathTests`, `SkyLightTests`, `SkyglowModelTests`, `ColorPipelineTests`, `AtmosphereColorTests`, `TemporalAntiAliasingMathTests`, `TemporalStabilityTests`, `GhostTrailCheckTests`, `HazeVeilCheckTests`, `NightColourCheckTests`, `LightGlareTests`, `LocalShadowTests`, `LocalLightDaylightTests`, `ExteriorLightTests`, `EmissiveHueTests`, `ClearCoatTests`, `GltfMaterialTests`, `GraphicsPresetTests`, `ShaderInterpolantTests`, `ShaderLiteralTests`, `EffectConstantBufferTests`, `EffectParameterSafetyTests` | CPU references of shader maths, ps_3_0 constant limits, capture metrics. |
| Input and UI | `InputBindingsTests`, `CockpitLayoutTests`, `UiTextTests`, `HistorySanitisingTests`, `DebugBreakdownTests` | Default bindings, engine selection, per-lever axes, detents and calibration, reverse interlock, a headless keyboard run that advances lever 2 only; cockpit layouts, text layout. |
| Data | `Data/` (OurAirports extract, WMM test values, `NasaEom2015` envelopes of the NASA check cases with their README), `Fixtures/Weather` (recorded METAR/weather responses) | Offline inputs for the data and weather tests. |

## Dependencies

Every `src` project including `WingSim.Engine` (MonoGame), xunit, StbImageWriteSharp. Package data are copied from
`data/` into the output (`AppContext.BaseDirectory/data`). A split into layer-specific test projects (FDM tests
without MonoGame) is proposed in doc 09 step A5.

## Where to start reading

`SimHarness.cs` (how a test flies the 737), then `B737FlightTests.cs`. Write new numerical tests against a published
reference value and name the source in the test's XML summary.
