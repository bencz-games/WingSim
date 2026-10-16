# WingSim.Game

The executable: MonoGame lifecycle, the session state machine (Setup → Loading → Flying ⇄ Paused), menus, world and
aircraft loading in the background, weather and time transitions, command-line automation and capture, and the MGCB
content (shaders, fonts, textures).

**Backend:** MonoGame's Native platform on Vulkan (research 12), from WingSim's fork (`monogame/README.md`): the
framework project `monogame/framework/MonoGame.Framework/MonoGame.Framework.Native.csproj`, the fork's native runtime,
and `MonoGame.Content.Builder.Task` with `MonoGamePlatform=DesktopVK`. No official `MonoGame.Runtime.*` package.
- **Runtime fork:** the build copies `monogame/runtime/bin/<rid>/` next to the executable (target
  `WingSimForkedRuntime`; `WingSimForkedRuntimePublish` for publishes): independentBlend, render targets kept across
  frames, GPU timestamps, the frames-in-flight fixes, the frame capture, compute and storage resources
  (`monogame/runtime/README.md`). The library is
  built from source (`build.sh`, or the CI artifact on Windows), never committed. Without it the build fails with
  instructions (`WingSimRuntimeRequired`). An agent worktree uses its own build, else the main checkout's.
- **Content** (`Content/Content.mgcb`): the effects of `src/WingSim.Shaders` compiled by DXC to SPIR-V
  (`vs_6_0`/`ps_6_0`/`cs_6_0`) under the names the engine loads (`Shaders/<Name>`), the HUD font and the ground textures;
  the UI fonts (Inter, Material Icons) are copied as files. Every effect uses the fork's `SpirvEffectProcessor`
  (`monogame/pipeline`, loaded with `/reference` from `monogame/pipeline/bin`), which the project builds first through a
  project reference without an assembly reference.
- Every capture reads an off-screen target (`LoadContent`). Validation layers in debug runs:
  `VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation`.

`WingSimGame` is a large class over several partial files; `docs/research/09-architecture-review.md` §3.2 and
steps D1–D4 split it: the simulation loop moved to `SimulationSession` (D1), the render scene to `FlightScene` (D3),
capture runs to `CaptureController` and thumbnails to `ThumbnailService` (D4).

## Main types

| Type | File | Role |
|---|---|---|
| `Program`, `AircraftList`, `NativeEnvironment` | `Program.cs`, `NativeEnvironment.cs` | Entry point: parses `CommandLineOptions`, lists packages (`--list-aircraft`) or runs `WingSimGame`; hides the window of automation runs (`--hidden-window`, through `MG_HIDDEN_WINDOW`, which `NativeEnvironment` sets where native `getenv` sees it). |
| `WingSimGame` | `WingSimGame.cs` | `Update` (input → menus → background work → **sim stepping via `SimulationSession.Advance`** → pose/animation/cameras) and `Draw` (`FrameRenderer.Render` with the `FlightScene`). |
| ↳ `FlightScene` | `WingSimGame.FlightScene.cs` | The `IFrameScene`: what each pass draws (pavement, terrain, city, buildings, furniture, aircraft and companions, aeronautical lights), lighting focus, per-frame constants, pavement wetness. Nested in the game so it reads the current world and aircraft. |
| ↳ `.Session` | `WingSimGame.Session.cs` | Setup/preview, world build (`GameWorld`), aircraft load and placement (runway, approach, cruise), take-off plan (in the weather in force; re-applied to the aircraft whenever it changes, until the take-off roll), load sheet, weather/time transitions; the load profile of each aircraft load (`StartLoadProfile`, `ProfileFrame`: a `LOAD PROFILE` table after the first 5 flying frames, research 14 P1 §4). |
| ↳ `.Shell` | `WingSimGame.Shell.cs` | `ISimulatorShell` for menus, settings application, UI screenshot automation (the globe's settle, frame-time and GPU report). |
| ↳ `.Globe` | `WingSimGame.Globe.cs` | The flight setup's globe: while the Location tab shows it, it is rendered (`Engine/Globe/GlobeRenderer`) into the menu backdrop instead of the 3D preview, timed as the `Globe` and `Menus` GPU sections. |
| ↳ `CaptureController` | `WingSimGame.Capture.cs` | Capture runs (`--screenshot`, `--dump-frames`, `--benchmark`, `--check-*`): fixed frame step, terrain settle, counted frames and statistics, the one output read-back (`ReadOutput`), reports and exit codes; the ColorChecker analysis. |
| ↳ `.GlitchCheck` | `WingSimGame.GlitchCheck.cs` | `--check-glitches`: presented frames read back without synchronising, in normal play. |
| ↳ `.ComputeCheck` | `WingSimGame.ComputeCheck.cs` | `--check-compute` (flies, with GPU timing): the MonoGame fork's compute path in the frame (`Engine/Graphics/Compute/ComputeProbe` as `FrameRenderer.SceneCompute`, checked bit for bit) and 64 MB `StructuredBuffer` uploads from a worker thread, with the frame intervals, draw/`Update`/`Present` CPU and GPU times before, during and after; exit code 9 on a mismatch or a stall. `EndDraw` is timed for it (`_presentMs`). |
| ↳ `.Weather`, `.Skyglow`, `.Companions` | | Weather renderers and real weather, skyglow, companion aircraft. |
| ↳ `.Radio` | `WingSimGame.Radio.cs` | The radio navigation environment of the installed world (research 14 A4 §6): OurAirports' `navaids.csv` read once per run (`World/Navigation/NavaidDatabase`), an ILS synthesized for every landing runway end of the world's airport, line of sight over the world's ground (`RadioEnvironment`); every aircraft's receivers are bound to it and its magnetic sensors get the session's date (`BindAvionicsEnvironment`). |
| ↳ `.Audio` | `WingSimGame.Audio.cs` | Sound (research 14 E2): `InitialiseAudio` opens the device (automation runs stay silent unless `--sound`) or the offline recorder of `--audio-capture PATH` (a 32-bit float WAV on the simulation clock, then a per-second LAeq/LZeq with the loudest sounds playing, the model's CPU, and exit); `UpdateAudio` each frame after the cameras: the aircraft's interpolated pose and air, the listener from the camera or a fixed ground microphone (`--audio-listener ground:ALONG,SIDE,HEIGHT`: metres down the runway from the take-off point, to the side, above the ground), muted in the setup and in pause (unless the setting says otherwise). The aircraft's sounds are built with the rest of the aircraft (`LoadedAircraft.Sounds`), installed and reset with it. |
| `ThumbnailService` | `ThumbnailService.cs` | Aircraft thumbnails in one atlas: package image or cached capture, else a capture of the live preview; GPU work only at the frame's work point. |
| `GameWorld` | `GameWorld.cs` | Terrain (globe or flat), airports (`AirportSession`), city; renderers; render anchor; the session's geoid (`Geoid`, `GeoidUndulation`, `FieldElevationMsl`: the weather is laid out above MSL). |
| `AirportSession`, `AirportServices` | | Airport streaming around the aircraft, runway selection/line-up, the runway condition under a point (pavement wetness); the shared airport data (OurAirports database, OSM client, catalog, airport packages). |
| `WeatherEffectsDriver`, `WeatherSetup` | | What the aircraft leaves in the air (contrails per running engine by Schmidt–Appleman, tyre smoke at spin-up); the initial weather from the command line (`--metar`, `--clouds`, scripted changes). |
| `MainThreadWork` | | Budgeted GPU uploads from background loads (6–12 ms per frame). |
| `CommandLineOptions`, `FlightTrace`, `ColorCheckerScene` | | Automation flags (`--start`, `--fly`, `--keys`, `--trace` (with a `wx` line: the air at the aircraft against the weather field's own column), `--real-weather`, `--weather-field gfs\|ecmwf\|off`, `--scenario FILE` (a scenario's start, time, weather and load, running from the placement), `--screenshot`, `--dump-frames`, `--check-*` (`--check-lamps` with `--still-lights`: flash clocks held; `--ghost-background` for ghosts on clouds or fog), `--benchmark`, `--cold-and-dark` (engines shut down, systems off), `--set-at T:VAR=VALUE,…` (bus writes at simulated times: an engine start), `--audio-capture`, `--audio-listener camera\|ground:…`, `--audio-sweep zoom\|orbit:X,Y,Z`, `--sound`, `--check-audio-device [S]` (window hidden unless `--show-window`; fails above 50 ms per frame)…), one-line flight trace, colour test scene. |
| `Menus/*` | `MenuSystem`, `SetupScreen`, `AircraftPage`, `LocationPage`, `TimePage`, `WeatherPage`, `PauseScreen`, `EnginesPage`, `FailuresPage`, `FuelPage`, `ScenariosPage`, `FuelLoadView`, `SettingsScreen`, `LoadingScreen`, `LocationGlobe`, `TakeoffPlanner`, `AircraftCatalog`, `ISimulatorShell` | Menus edit `FlightSetup` (in `WingSim.Simulation/Setup`, a global using here)/`UserSettings` and request actions through `ISimulatorShell`. The Location page is the globe airport selector (`LocationGlobe`: camera, markers, mouse/keyboard/gamepad input, labels and the selected airport's close-up, drawn under the panels) or the 3D view on the runway; a search result and a pick on the globe select through `LocationPage.SelectAirport`; the card lists the runways (with the runway in use from the weather in force) and the frequencies. The pause menu's Engines page (the package's start controls per engine) Failures page (the instructor station over the package's `failures.json`, the aircraft's `InstructorStation` and `FailureScheduler`, with the freezes), Scenarios page (the installed and the user's `*.scenario.json`; fly one, save the flight as one: `WingSimGame.Scenarios.cs`, `--scenario FILE`) and Fuel & load page (every tank and payload station live on the bus) act on `ISimulatorShell.SceneAircraft`; `FuelLoadView` is the load sheet both the aircraft page and the Fuel & load page draw (tanks with the package's names and capacities, presets Standard/Balanced/Custom, ZFW/TOW/LW with the CG in % MAC against the limits and the envelope, lateral imbalance against the manufacturer's limit), over the FDM's `LoadSheet`; Settings → Controls → Joystick axes records thrust lever detent calibrations; Settings → Sound sets the listening level, the volumes per category, the compressor and play-while-paused. |
| Content | `Content/Content.mgcb` (the effects of `src/WingSim.Shaders`), fonts, textures | Built by MGCB with the DXC of the `dotnet-mgcb` tool, natively. |

## Dependencies

`WingSim.Engine` (and through it every other project), the MonoGame fork (`monogame/framework`, the runtime library of
`monogame/runtime/bin`, the effect processor of `monogame/pipeline`), MonoGame.Content.Builder.Task.
`data/**` is linked into the output except the generated scenery (`WingSimGeneratedData` in `Directory.Build.props`).

## Where to start reading

`WingSimGame.Update` (`WingSimGame.cs`), then `WingSimGame.Session.BeginFly`/`PlaceForFlight`. Run:
`dotnet run --project src/WingSim.Game -- --start runway|approach|cruise`.
