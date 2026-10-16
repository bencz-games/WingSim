# WingSim.Packages

The **aircraft package format**: everything in `data/aircraft/<id>/` except the flight model and the scripts, parsed
into typed documents. Data only, no physics and no rendering: the flight model (`WingSim.FlightDynamics`), the simulation
and the renderer (`WingSim.Engine`) all read it, and the renderer needs nothing else from the aircraft side. Format
reference: `docs/AIRCRAFT_PACKAGES.md`.

## Main types

| Type | File | Role |
|---|---|---|
| `AircraftPackage`, `PackageException` | `AircraftPackage.cs` | Loads a package folder (manifest, variables, animations, lights, performance, failures, the model manifest and the flight deck; the `sounds` files are checked to exist and listed in `SoundFiles`, read by `WingSim.Audio`); `FindInstalled` lists the packages under `data/aircraft`; `EngineControlVariables`, `FlightDeckVariables` and `ExteriorAnimationVariables` (exterior animations must read WingSim-produced variables) for the load-time bus check; `LoadModelParts(variants)` resolves the glTF parts of the chosen variants and `AnimationDocuments` the animation files they add. Every malformed file raises a `PackageException` naming it. |
| `Model/ModelManifestDocument`, `ModelPartDefinition`, `ModelVariantGroup`, `ModelVariantOption`, `ModelPartVisibility`, `ResolvedModelPart` | `Model/ModelManifest.cs` | `model/model.json` (`wingsim.model/1`): the glTF parts of a model (airframe, engines per type, flight deck), variant groups, attachments onto an earlier part's node, camera-distance visibility bands (`cameraWithin`, `cameraBeyond`: a far LOD), batching, texture compression. |
| `Cockpit/CockpitDocument`, `CockpitControl`, `CockpitPickVolume`, `CockpitAnnunciator`, `CockpitDisplay`, `CockpitCondition`, `CockpitValue` | `Cockpit/CockpitDocument.cs` | `cockpit.json` (`wingsim.cockpit/1`): the flight deck's controls (interaction kind, bus variable or named action, oriented pick volume), annunciators by light ID (show condition, brightness, luminance, colour), display surfaces, eye points, and the cockpit's own state variables. |
| `PackageManifest` (+ `CockpitSection`, `ThrustLeverSection`, `ThrustLeverDetent`, `EngineControlDefinition`, `CameraSection`, `DimensionsSection`, `HudItem`, `StartConditionsSection`, `ApproachStart`, `CruiseStart`, `SystemsSection`) | `PackageDocuments.cs` | `package.json`: id, files, cockpit layout (thrust lever detents, engine start controls), cameras (incl. `cockpitEye`), HUD, start conditions, published dimensions, the systems graph files and their interface (paths only: `WingSim.Systems` reads them; `AircraftPackage.SystemsPaths`). |
| `Failures/FailureCatalog`, `FailureCatalogDocument`, `FailureItem`, `FailureKind` | `Failures/FailureCatalog.cs` | `failures.json`: the failure catalogue for the instructor station, scenarios and tests (ATA groups, labels, values, cockpit effects, repairable), `{n}` expanded per engine. |
| `VariableDefinition` | `PackageDocuments.cs` | `variables.json`: the package's own bus variables. |
| `AnimationDocument`, `AnimationBinding` (+ `RotateBehaviour`, `SpinBehaviour`, `TranslateBehaviour`, `KeyframeBehaviour`, `BeamBehaviour`, `VisibleBehaviour`, `LookAtBehaviour`) | `PackageDocuments.cs` | `animations.json`: nodes and clips driven by variables; a binding may name the model part its node belongs to. |
| `Lighting/LightsDocument`, `LightDefinition` | `Lighting/LightsDocument.cs` | `lights.json`. |
| `Lighting/ExteriorLight`, `ExteriorLightSet`, `ExteriorLightKind` | `Lighting/ExteriorLight.cs` | Exterior lights resolved for rendering: position, colour, intensity, beam, flash. |
| `Lighting/AngularDistribution`, `ShadingLobe`, `FlashPattern`, `AviationColor` | `Lighting/` | Photometric distributions (FAR 25.1385–1401 sectors, measured beams), flash timing, FAR 25.1397 aviation colours. |
| `Performance/PerformanceDocument`, `TakeoffPerformanceDefinition`, `TakeoffFlapDefinition` | `Performance/TakeoffPerformanceDefinition.cs` | `performance.json`: the take-off data the calculator (`WingSim.FlightDynamics/Performance/TakeoffPerformanceModel`) uses, incl. the take-off trim per flap or by the CG alone (`TrimByCg`). |
| `PackageJsonContext` (internal) | `PackageDocuments.cs` | System.Text.Json source generation for every document (no reflection at load). |

## Dependencies

`WingSim.Core`, `WingSim.Environment` (colorimetry for the light colours). Referenced by FlightDynamics, Simulation, Engine.

## Where to start reading

`AircraftPackage.Load`, then `PackageDocuments.cs` next to `data/aircraft/b737-max8/package.json`.
