# WingSim.Engine

Everything that needs MonoGame: the frame renderer and its passes, glTF models with skinning and package
animation, terrain/airport/city GPU data, sky, clouds, atmosphere and weather particles, lights, post-processing,
cameras, input and bindings, user settings, the immediate-mode UI toolkit, and the audio device and session sound
(`Audio/`, over `WingSim.Audio`). **Nothing below this project may
reference MonoGame**; nothing here decides physics (it reads the bus and the rigid-body state).

It runs on MonoGame's **Native platform with Vulkan** (`MonoGame.Framework.Native`; docs/research/12). The shaders are
the SM 6.0 library in `src/WingSim.Shaders`, compiled by MGCB (DXC) in the Game build. Rendering changes are accepted
against real reference photographs (CLAUDE.md, the MSFS 2024 bar); `tools/parity` only guards against regressions
from the previous `main`.

## Main types

**Frame** (`Graphics/`)

| Type | Role |
|---|---|
| `FrameRenderer` | The frame graph: lighting → sky → celestial → opaque (+ motion vectors, + compute over the opaque scene) → volumetrics/atmosphere → transparents → TAA → light sprites/overlays/lens flare → render scale → post. Pass list in its XML summary. |
| `IFrameScene`, `IVolumetricRenderer`, `ISceneOverlay`, `ISceneCompute` | Seams the world plugs into (implemented today by `WingSim.Game/WingSimGame`, `CloudRenderer`, `AtmosphereRenderer`, particle renderers, `ComputeProbe`). `ISceneCompute` (`FrameRenderer.SceneCompute`, null by default) runs compute work after the opaque scene, before the clouds: the seam of the ray-traced effects (research 14 R2). |
| `RenderContext`, `RenderSpace`, `AircraftPose`, `SceneUniforms` | Per-frame camera, jittered/unjittered matrices, ENU render anchor with the camera at the origin (double → float at the edge), shared shader constants. |
| `SkyLighting`, `SkyRenderer`, `CelestialRenderer`, `SkyglowModel` | Sky radiance tables (and in the same texture the aerial-perspective slices: the sky march out to 250 m·2^k, read by `ApplyAtmosphere`) and drawing, stars and Moon, city skyglow. The sun, Moon and stars are refracted by the table traced through the weather's column at the camera (`SkyLighting.AirColumn`, `RefractionTable`; re-traced on the thread pool after the first by `Graphics/Atmosphere/RefractionCache`): the low sun flattened (`RenderContext.SunDiscAspect`), the stars lifted per vertex (`StarRefraction`). `SkyLighting.GeoidUndulation` (set by the game) makes `RenderContext.CameraAltitude` a height above MSL, the datum of the weather. |
| `GpuProfiler`, `GpuSection` | GPU time per frame section (`--gpu-timing`, benchmarks): the MonoGame fork's `GpuTimestampPool` (timestamps in the frame's own command buffer, `monogame/issues/004`), read back four frames late. |
| `TemporalStability`, `GhostTrailCheck`, `HazeVeilCheck`, `NightColourCheck`, `LampStabilityCheck` | Capture-time image checks used by `--check-*` options (`LampStabilityCheck`: each lamp's energy in the HDR image, frame to frame, `--check-lamps`). |
| `FrameGlitchCheck` | `--check-glitches`: presented frames read back without synchronising (the MonoGame fork's `GraphicsDevice.BeginFrameCapture`/`TryPopFrame`, `monogame/issues/003`) and judged for black frames and regions that jump and come back. |

**Subsystems**

| Folder | Main types | Role |
|---|---|---|
| `Graphics/Lighting` | `SceneLighting`, `ShadowCascades`, `LocalShadows`, `LocalLightGrid`, `EnvironmentLighting`, `IEnvironmentLights`, `AmbientOcclusion`, `SphericalHarmonics`, `Octahedral`, `LightingSettings` | CSM/PCSS sun shadows, IBL (SH irradiance + prefiltered octahedral atlas; at night a second atlas for the aircraft with the lamp pools and the airport lights beyond 60 m), GTAO, Forward+ tiled culling of the local lights against the pre-pass depth (`LightCull.fx`), local-light shadows. |
| `Graphics/Lights` | `FrameLights`, `ExteriorLights`, `LocalLightBudget`, `LightSpriteRenderer`, `LightSpriteMath`, `LightGlare`, `LampVisibility`, `LampSlotAllocator` | Aircraft exterior lights from `lights.json`, the per-frame local-light table (lamps, floodlights, pool bounces ranked apart), photometric sprites with CIE glare, and the occlusion history of every lamp drawn after the resolve (one texel per lamp, the mean over the TAA jitter cycle; airports claim slot ranges). |
| `Graphics/Models` | `GltfModelLoader`, `ModelComposer`, `ModelData`, `ModelBatch`, `ModelPart`, `ModelInstance`, `BlockCompressor`, `MaterialOverrides`, `GltfRestPose`, `TangentGenerator`, `MipChainBuilder`, `CabinVisibility` | glTF 2.0 loading (SharpGLTF), materials, skinning data; parted models (`model.json`: parts composed into one node tree, attachments, per-part visibility by camera-distance band: a far LOD takes over where a detailed part stops), rigid nodes batched per material and part (`VertexModelBatched`: node index and light ID per vertex), BC1/BC3 texture compression at load; the cabin map of a model with `interior` parts (what the flight deck sees of the outdoors through its windows, rendered once from the pilot's eye). |
| `Graphics` | `ModelRenderer` | Draws models (opaque, glass, shadows, motion vectors, depth pre-pass); batched parts read their node palette (a texture per instance and part) and the cockpit lamp buffer, whose rows 1–64 hold the own aircraft's cabin map; counts its draw calls by pass (`DrawCalls`). |
| `Graphics/Cockpit` | `CockpitLamps` | The flight deck's annunciators (`cockpit.json`): show conditions and brightness evaluated on the bus each frame into the lamp buffer by light ID (`--lamp-test` lights them all). |
| `Animation` | `PackageAnimator` | `animations.json` bindings: node rotate/translate/spin, clips scrubbed by variables, beam bones, visibility, look-at (one- and two-link, with slaves); part-scoped bindings for parted models. |
| `Graphics/Terrain` | `GlobeTerrainRenderer`, `TerrainLod`, `TerrainMeshBuilder`, `TerrainMeshCache`, `TerrainLayerTextures`, `OceanWaves`, `TerrainRenderer` (flat world) | CDLOD globe terrain from `World` tiles, surface layers, ocean. |
| `Globe` | `GlobeCamera`, `GlobeView`, `GlobeRenderer`, `GlobeImagery`, `GlobeRelief`, `GlobeMarkerLayout`, `GlobeOverlay`, `GlobeAirportScene`, `GlobeDrawState` | The flight setup's globe airport selector (`Globe.fx`): the relief around the selected airport from the world's own terrain tiles (faded out by 150 km; patches with slope normals and skirts, depth-tested), an orbit camera with direct manipulation and van Wijk–Nuij fly-to, all in double (`GlobeView`: projection, picking and the camera-relative GPU matrix, with an off-centre optical axis for the free part of the screen); the Earth as geographic patches draped with a level-0 base map (built once from the level-4 imagery, cached in `data/cache/globe`) and the streamed imagery tiles; single-scattering atmosphere and the session's Sun; the airports the marker layout shows this frame (by class and range, horizon, on the drawn surface) as one instanced draw (float high + low positions), the same list the labels and picking use, decluttered labels, and the selected airport's close-up (runways to scale with their numbers, runway in use, wind, start point) drawn with the `UiBatch`. |
| `Graphics/Airport` | `AirportScenery`, `AirportGpu`, `PavementRenderer`, `AirportLightRenderer`, `FurnitureRenderer`, `RunwayMarkingAtlas` | Airports from `World/Airports`: pavement with markings, ground lights (sprites with CIE glare, wet-runway mirror, IBL layer; the ones within 60 m of the aircraft as local lights), furniture, buildings. |
| `Graphics/City` | `CityRenderer`, `CityMeshBuilder`, `CityLodRanges`, `NightWindows` | City tiles with LOD and night windows. |
| `Graphics/Clouds` | `CloudRenderer`, `CloudNoise` | Volumetric clouds (weather map, shadow map, ¼-res march, temporal reconstruction at ½ resolution, depth-aware composite, the clouds' TAA motion). `CloudRendererSettings.ResolutionDivisor`, `DetailRows` and `TemporalHistory` make the full-resolution reference (`--cloud-reference`). |
| `Graphics/Atmosphere`, `Graphics/Particles` | `AtmosphereRenderer`, `WeatherVisuals`, `RefractionCache`, `PrecipitationRenderer`, `TrailRenderer` | Fog, precipitation, light shafts and beams; the refraction table at the camera, re-traced off the render thread; rain/snow particles, contrails, smoke. |
| `Graphics/Compute` | `ComputeProbe`, `ComputeProbeResult` | The check of the MonoGame fork's compute path in a real frame (`--check-compute`, `Passes/ComputeCheck.fx`): a dispatch reads the frame's linear depth and a `StructuredBuffer` and writes a storage image that a draw samples, all compared bit for bit. |
| `Graphics/Post` | `PostProcessor`, `TemporalAntiAliasing`, `Smaa`, `HdrTargets`, `HdrResampler`, `FsrUpscaler`, `Upscaler`, `DisplayTransform`, `LensFlare`, `PostSettings` | Bloom, exposure, tonemap/white balance, TAA/SMAA/FXAA, render scale and its upscaler (TAAU or AMD FSR 1). |
| `Cameras` | `IAircraftCamera`, `CockpitCamera`, `ChaseCamera`, `TailCamera`, `AircraftOrbitCamera`, `AircraftViewGeometry` | Views sized from the package's published dimensions. |
| `Input` | `FlightInput`, `CockpitLayout`, `ThrustLeverLayout`, `EngineControl`, `Bindings/InputAction`, `InputBinding`, `AxisBinding`, `FlightAxis`, `FlightAxes`, `InputBindings`, `InputFrame` | Keys/buttons/axes → standard `controls.*` variables. Thrust levers per engine: engine selection (E, 1..4), per-lever actions and axes, the package's detents with capture and axis calibration, reverse interlock, start-control bindings (research 14 A1 §2). `InputFrame.UpdateScripted` drives the path headless. |
| `Audio` | `AudioEngine`, `AircraftSounds`, `AudioOutput` | Sound (research 14 E2): `AudioEngine` owns the session's mixer and scene, takes the aircraft's interpolated pose, the listener (`ListenerFromCamera`: position, orientation, velocity, whether it is inside the cockpit or cabin volume, ground height and flow resistivity) and the air once per frame, and feeds either the device or an `OfflineRecorder` (`--audio-capture`); `AircraftSounds` is one aircraft's merged sound set, emitter and sample bank, built on the loader thread; `AudioOutput` is the only MonoGame point of the path (one `DynamicSoundEffectInstance`, 48 kHz stereo, fed from its own thread, 3 blocks of 10 ms queued; blocks, underruns, mix time and peak counted; a device lost while playing leaves the game silent with a log line). A camera listener carries the aircraft's velocity (zoom and orbit add no Doppler). `AudioEngine.CalibrationGainDb` + the listening level is the playback gain (cockpit cruise at −20 LUFS). Volumes per category and the playback compressor come from `UserSettings.Audio`. |
| `Settings` | `UserSettings`, `GraphicsPresets`, `UnitSystem`, `AudioSettings` | `settings.json` in the user folder, quality presets, display units, sound volumes (master, listening level in dB, engines, environment, cockpit, warnings, ATC; compressor; play while paused). |
| `UI` | `UiContext`, `UiBatch`, `SdfFontSet`, `UiTheme`, `FlightDataHud`, `DebugHud` | Immediate-mode UI (one shader, SDF text, zero allocation per frame) and HUDs. `UiContext` also exposes the right mouse button, the gamepad and whether a text field has the keyboard (views that take input themselves: the globe). |

## Dependencies

`WingSim.Core`, `Physics`, `Environment`, `World`, `Packages` (the package format; never the FDM directly),
`Simulation`, `Sdk`, `Audio`; MonoGame.Framework.Native, SharpGLTF.Core, StbImageSharp, StbTrueTypeSharp.

## Where to start reading

`Graphics/FrameRenderer.cs` (the pass list), then `Graphics/RenderContext.cs` and the subsystem you need. Lighting
and colour design: `docs/ARCHITECTURE.md`. Tests (render math, shaders, capture checks): `SceneLightingMathTests`,
`TemporalAntiAliasingMathTests`, `ColorPipelineTests`, `ShaderInterpolantTests`, `EffectConstantBufferTests`,
`GltfMaterialTests`, `Audio/AudioOutputTests`, `InputBindingsTests`, `CockpitLayoutTests`, `UiTextTests`, `ModelPartsTests`, `A320/A320ModelTests`.
