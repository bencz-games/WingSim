# WingSim — guidance for Claude

Realistic flight simulator (not arcade) in **C# / .NET 10 + MonoGame 3.8 (Native platform, Vulkan)**, cross-platform
(Linux, Windows, macOS). Primary aircraft: the **Airbus A320 family**, built from FlightGear's GPL-2.0 A320
(systems imported, Nasal rewritten as C# package scripts, our own flight model; docs/research/13 §30.4 and
docs/research/14-specs). The **Boeing 737 MAX 8** with physically flexing wings stays the validated reference aircraft.
The project owner speaks Portuguese: reply in Portuguese; code, identifiers, comments and commit
messages in English.

## The standard: a real flight simulator

WingSim aims at the realism of the best study-level simulators: **flight physics on par with JSBSim** (the FDM behind
FlightGear) **and visuals on par with MSFS 2024**. Nothing is "good enough" because it looks plausible:
- **Physics:** every aircraft, engine, gear, system and weather effect is modelled from first principles or
  certified/published data and validated against it (FAR/CS-25, Boeing FCOM/AFM/airport-planning documents,
  NASA/ESDU, MIL-HDBK-1797, JSBSim's models and test cases). Cause and effect must emerge from the model: one engine
  at full thrust yaws and rolls the aircraft; a gust in a crosswind weathervanes it; a hot, high airfield lengthens the
  take-off roll. `references/jsbsim` is the baseline to understand fully and match or exceed. A feature JSBSim models
  and WingSim lacks is a gap: track it in `docs/research/08-lacunas-e-backlog.md`.
- **Visuals:** physically based (photometric units, measured albedos, real atmosphere and cloud microphysics),
  temporally stable (no flicker, ghosting or blocky reconstruction) and fast (60 fps at the High preset on a
  GTX 1050 Ti class GPU at 1600×900). Clouds, light and weather must read like photographs of the real thing; compare
  against reference photos, not against our previous build.
- **Performance and portability:** .NET 10 at its best: structs, `Span<T>`, SoA, `System.Numerics.Vector<T>` /
  `Vector128/256` with scalar fallbacks (x64 AVX2 and ARM64 NEON: it must run on Apple Silicon), no allocation in hot
  paths, measured before and after.
- **Every claim is measured:** a test, a capture metric or a published reference value, never "looks fine".

## Code documentation is a hard rule

`docs/CODEMAP.md` is the map of the whole code base: where each responsibility lives (physics, aerodynamics, gear,
engines, wind and weather coupling, rendering passes, world streaming, UI), the main types and the data flow of a
frame and of a physics step. **Read it before searching the code, and update it in the same commit as any change that
adds, moves or removes a responsibility, a project, a public type or a data file.** Each project also keeps a short
`README.md` (purpose, main types, dependencies). A change that leaves CODEMAP or a project README stale is not done.

**The status documents are part of "done" too**, in the same commit or merge, for every agent and every workstream:
- the "Estado" column and the execution-order table of `docs/research/14-specs/README.md`;
- the ✅/🟡/🔴 of each `docs/research/13-requisitos-simulador-completo.md` item the work touched;
- `docs/ROADMAP.md` ("Feito");
- the workstream's section of `docs/research/08-lacunas-e-backlog.md`;
- an aircraft package's `README.md` when its files or scripts change;
- `src/WingSim.Shaders/README.md` when a shader is added or changes role.

`tests/WingSim.Tests/DocumentationTests` fails when a project, a project folder, a tool, a specification, a shader or a
package script is undocumented. Passing it is necessary, not sufficient: the agent's report lists which documents it
updated.

Read before non-trivial work:
- `docs/CODEMAP.md` — where everything lives (start here)
- `docs/ARCHITECTURE.md` — layers, frames, simulation loop, flight-model approach
- `docs/AIRCRAFT_PACKAGES.md` — package format, variable bus, components, scripts, animation bindings
- `docs/AEROELASTICITY.md` — flexible wing (modal beam) and bone rig design
- `tools/blender/README.md` — asset pipeline and model-space conventions
- `docs/WORLD_DATA.md` — terrain/airport strategy from open data
- `docs/ROADMAP.md` — what is done and the next phases

## Commands

```bash
dotnet build WingSim.sln                       # whole solution
dotnet test WingSim.sln                        # unit + validation tests (must stay green)
dotnet run --project src/WingSim.Game          # run the simulator (--start runway|approach|cruise, --time 18:30)
tools/blender/b737max/build.sh                 # rebuild the 737 MAX 8 model from source art
monogame/runtime/build.sh                      # build the MonoGame Vulkan runtime fork into bin/ (needed once; never committed)
tools/parity/capture.sh BIN OUT [scene…]       # scene captures (no-regression check); compare with tools/parity/compare.py
```

**Graphics backend (docs/research/12-monogame-backend.md):**
- The renderer runs on **Vulkan**: MonoGame's Native platform (3.8.6), shaders in the SM 6.0 library
  `src/WingSim.Shaders` compiled by DXC.
- **The visual bar is MSFS 2024 as the minimum, measured against reality (owner, 2026-10-16).** A rendering change is
  accepted against real reference photographs of the same condition (`data/cache/reference-photos`, sources recorded):
  luminance ratios, chromaticity, contrast, structure, temporal stability in motion. It is checked on the owner's paths
  (the setup-menu preview, cockpit, chase and flight; clear, overcast, rain, storm, fog, frozen real weather; day, low
  sun, dusk, night). The previous `main` build is only a no-regression check (`tools/parity`), never the target. The
  former DesktopGL build is not a reference for anything.
- `monogame/` is WingSim's fork of MonoGame v3.8.6 (MS-PL), its source versioned here (no submodule, no NuGet for the
  framework; third-party code pinned by commit): `runtime/` (the native runtime, C++: `build.sh` on Linux/macOS, CI
  `.github/workflows/mgruntime.yml` for Windows and the release packages), `framework/` (MonoGame.Framework, C#,
  Native platform only, referenced as a project), `pipeline/` (the effect processor the Game's content uses: compute
  passes, storage resources, SM 6.5 profiles, MGFX 12), `issues/` (one document per change) and `upstream/` (notes the
  owner may file). **No machine-built binary is ever committed** (owner's rule, 2026-10-14); the Game build fails with
  instructions when the runtime library is missing. Generic GPU facilities are public API of the fork; WingSim's own
  logic stays in WingSim. MonoGame accepts no AI-written contributions: fixes live here, never as upstream PRs.

**Machine load (the owner's PC hard-freezes under load):** his i9-11900K reached 94 °C and the PC froze, even with no
agent running, during a build + test + game run (`data/cache/thermal/thermal.log`, 2026-10-15). Hence:
- **At most three agents at once** (owner, 2026-10-16: code work runs in parallel). The locks of `tools/heavy.sh` keep
  every build, test, game run and capture one at a time on the machine, so parallel agents add no load; they queue.
- **Every heavy command goes through `tools/heavy.sh`**: both locks (`/tmp/claude-1000/wingsim-build.lock` and
  `wingsim-gpu.lock`), at most 4 physical cores with their hyper-threads (8 logical CPUs, chosen from the topology,
  never the favoured 5.3 GHz turbo cores), low priority, and no AVX-512 in the .NET runtime. Examples:
  `tools/heavy.sh dotnet build WingSim.sln -m:2 -nodeReuse:false -p:UseSharedCompilation=false`, and
  `tools/heavy.sh dotnet test WingSim.sln --no-build -- RunConfiguration.MaxCpuCount=2`. Without the last two build
  flags, a reused MSBuild node or VBCSCompiler inherits the lock and holds it forever.
- xUnit runs at most 4 test threads (`tests/WingSim.Tests/xunit.runner.json`).
- Game runs, Blender and long Python/ffmpeg analyses also go through `tools/heavy.sh`. Scripts that take the locks
  themselves (`tools/parity/*.sh`, `monogame/runtime/build.sh`) run as `HEAVY_NO_LOCK=1 tools/heavy.sh <script>`.
- `data/cache/thermal/log.sh` logs temperatures every 10 s; read its tail after a freeze.

**Tests: run what the change touches, not the whole suite (owner, 2026-10-16).** The full suite takes ~6 min of the
machine; running it after every edit wastes hours and holds the lock other agents wait on.
- While working: build, then run only the test classes of the code you changed:
  `tools/heavy.sh dotnet test WingSim.sln -c Release --no-build --filter "FullyQualifiedName~A320|FullyQualifiedName~Sensors" -- RunConfiguration.MaxCpuCount=2`
  (`tests/WingSim.Tests/README.md` lists the classes by area). A flight-model change adds `B737FlightTests` and
  `B737GroundTests`; a docs change, `DocumentationTests`; a new project or reference, `ArchitectureTests`.
- The full suite runs **once**, before the agent's report, and once by the lead at the merge. Never in a loop.
- A failing test is fixed at its cause; re-run that class, not the suite.

Shaders (`.fx` in `src/WingSim.Shaders`) are compiled by MGCB during the Game build through the fork's effect processor
(`monogame/pipeline`), with the native DXC that ships with `dotnet-mgcb` (no Wine).

## Layout and dependency rules

```
src/WingSim.Core         math (Vec3d/Quatd/Mat3d), WGS-84, units, tables       — no dependencies
src/WingSim.Physics      6-DOF rigid body (RK4, rotating ECEF), mass properties, contact contracts
src/WingSim.Environment  atmosphere (US-1976), weather, wind, turbulence, sun
src/WingSim.World        terrain, airports, IGroundProvider implementation
src/WingSim.Sdk          public API for aircraft packages: variable bus, script base classes
src/WingSim.Scripting    Roslyn compilation and hosting of package scripts
src/WingSim.Packages     the aircraft package format: manifest, variables, animations, lights, cameras, performance data
src/WingSim.FlightDynamics the flight dynamics model (JSBSim-style split: Executive, Atmosphere, Auxiliary,
                         Aerodynamics, Propulsion, GroundReactions, MassBalance, Structures, Initialization, Analysis)
src/WingSim.Simulation   fixed-step orchestration, entities, render snapshots
src/WingSim.Engine       MonoGame (Native, Vulkan): rendering, glTF/skinning, terrain, sky, input, cameras, UI
src/WingSim.Game         executable + MGCB content (DesktopVK: shaders from WingSim.Shaders, fonts, textures)
src/WingSim.Shaders      the SM 6.0 shader library (DXC)
monogame/runtime         MonoGame fork, native runtime (C++, Vulkan): vendored source (src/), build.sh → bin/ (git-ignored)
monogame/framework       MonoGame fork, MonoGame.Framework (C#, Native platform) from source, a project reference
monogame/pipeline        MonoGame fork, the effect processor of the content build (compute, storage, SM 6.5) → bin/ (git-ignored)
tests/WingSim.Tests      xUnit
data/aircraft/<id>/      aircraft packages (JSON + model.glb + scripts/*.cs)
assets/                  source art, NOT versioned (owner's machine only; only each source's CREDITS.md is in git)
tools/blender/           reproducible Blender pipeline (python, headless)
```

Dependencies point one way (project references, see docs/CODEMAP.md):
Core ← Physics, Environment, Sdk; Physics ← World; Core+Environment ← Packages; Core+Physics+Environment+Sdk+Packages ←
FlightDynamics; Sdk ← Scripting; FlightDynamics+World+Scripting ← Simulation ← Engine ← Game; the Engine reads Packages,
never the FDM directly. **Nothing below Engine may reference MonoGame** (the fork's `monogame/framework` included). Physics never touches rendering types. `tests/WingSim.Tests/ArchitectureTests` enforces the graph: a new project or edge
updates that table, CODEMAP and the READMEs in the same commit.

XML documentation is enforced (CS1591 as an error) in the projects listed in `Directory.Build.props`; a project
joins the list once its public API is documented, and every new public member there needs a `///` summary.

## Non-negotiable conventions

- **Units:** SI internally (m, kg, s, rad, N, Pa, K). Aviation units (ft, kt, inHg) only in data files
  and UI, converted through `WingSim.Core.Units.Units`. Angles in JSON are degrees.
- **Precision:** simulation state is `double` (ECEF positions are ~6.4e6 m). Convert to `float`
  only at the render edge, camera-relative.
- **Frames:** body = X forward, Y right, Z down. ECEF for rigid-body state, local NED for attitude
  and wind. Render space = ENU of an anchor, Y-up, camera at the origin.
- **Quaternions:** `qAToB.Rotate(vA) == vB`, composition `qAToC = qBToC * qAToB`.
- **Model space (glTF/Blender):** origin at nose tip on fuselage centre line, Blender −Y forward,
  +Z up, −X right wing. Movable nodes have their origin on the hinge, local X along the hinge, positive
  rotation = natural deployment. Runtime mapping to body frame: `body = (−Y, −X, −Z)`.
- **No hard-coded aircraft:** anything aircraft-specific belongs in a package (`data/aircraft/<id>`),
  never in engine code. New vehicle kinds = new *component types* registered in the component registry.
- **Hot paths allocate nothing:** physics step, aero strips, render loop. Prefer structs, `Span<T>`,
  SoA arrays, `System.Numerics.Vector<T>` (portable AVX2/NEON). No LINQ in per-frame code.
- **Determinism:** physics runs at a fixed 240 Hz; render interpolates. Never feed frame time into physics.
- **Every warning is an error, in every configuration** (`TreatWarningsAsErrors`, analyzers at
  `latest-recommended`). Fix the cause; never blanket-suppress. A targeted `#pragma`/`NoWarn` is allowed
  only with a comment explaining why. Nullable reference types are on.
- Match the surrounding style: file-scoped namespaces, `_camelCase` private fields, XML doc comments
  on public types explaining *why*, not *what*.

## Verifying work

- Numerical code needs tests against published reference values (US-1976 tables, WGS-84, aircraft
  performance data). Add tests next to new models in `tests/WingSim.Tests`.
- Flight model changes must keep `B737FlightTests` (take-off, cruise, stall) and `B737GroundTests` green;
  `SimHarness` flies the aircraft with a simple autopilot.
- Visual work: render headless and inspect the PNG. Blender: `blender -b file.blend --python script.py`
  (see `tools/blender/b737max/preview_pose.py`). Game: `dotnet run --project src/WingSim.Game -- --screenshot out.png`.
- The owner usually has Blender open with the blender-mcp addon on `127.0.0.1:9876` (raw TCP JSON:
  `{"type": "execute_code", "params": {"code": ...}}`). Use it to *show* results; do heavy work headless.
  Never replace a non-empty scene in the owner's Blender without asking.

## References

`references/jsbsim` holds the JSBSim FDM source (LGPL 2.1) as a reference for algorithms and as
validation data (e.g. its 737 model, CFM56 deck, FGWinds turbulence, FGLGear). Study it and cite it;
do not copy its code verbatim into WingSim. `docs/research/` contains the specialist analyses.

`references/FlightGear` (added by the owner, 2026-10-16; git-ignored like every reference) holds the source of
`flightgear` (GPL-2.0), `simgear` (LGPL-2.0) and `terragear` (GPL-2.0). **It is a reference, not a model to recreate**
(owner): WingSim is not FlightGear. Its architecture is not adopted: no XML pipelines, property trees or Nasal. Look
there only for physics, data and algorithms, then do better and more realistically. Study it, measure against it and
cite file and function; write WingSim's own code. What is worth reading:
- **World:** `terragear/src/Airports/GenAirports850` for runway markings and lights by `apt.dat` type;
  `simgear/scene/tgdb` for vegetation and object placement by land class.
- **Environment:** `flightgear/src/Environment` for ridge lift and the terrain sampler; `simgear/magvar` for WMM;
  `simgear/ephemeris` for the moon and the planets.
- **Avionics:** `flightgear/src/Instrumentation` for receiver behaviour, TCAS, transponder and gyro errors;
  `src/Radio` for the ITM radio propagation over terrain.
- **Traffic and sound:** `src/AIModel` and `src/Traffic` for AI traffic, ships and wake; `simgear/sound` for Doppler
  and attenuation.
- **FGData** (`references/FlightGear/fgdata`, the `next` branch, 2024.2.0, GPL-2.0): the algorithms and physical
  constants are the interest, not the pipeline.
  - `Shaders/HDR`, the newer renderer, for comparison with ours (research 16, N1 §3.7):
    - the atmosphere: transmittance, multiple scattering, sky view and aerial perspective tables, in **spectral form**
      (4 wavelength samples → linear sRGB, `atmos_spectral.glsl`, after F. García's skytracer);
    - histogram exposure, GTAO, the environment map prefilter, clustered lights, WS3.0 terrain, water;
  - `Shaders/` (ALS, the older renderer): sky dome and haze (`skydome-ALS`, `hazes`, `include_fog`), runway and approach lights by angle and
    distance (`surface-light-ALS`, `scenery-lights`, `runway-ALS`), windshield rain and frost (`glass-ALS`), cloud
    layers and 3D clouds, water, thrust flame;
  - `Lighting/`: sun, sky and ambient light tables by sun elevation;
  - `Materials/regions`: regional land-class textures and colours (W5, V1 §8);
  - `Nasal/local_weather`: the physics of convective clouds and thermals (B2, B4, N1), read for the model, not the
    code;
  - `Aircraft/*/Sounds`: which samples follow which engine and airframe variables (E2).

Rendering references (git-ignored, read-only; algorithms, never code to copy):
- `references/Vulkan-Path-Tracer` (Zydak, MIT): an offline Vulkan RT path tracer. It is the algorithm reference for
  R2's path-traced reference mode: energy-conserving BSDF, NEE+MIS, volumes with the approximate Mie phase, Hillaire
  atmosphere. It needs RT hardware and does not run on the GTX 1050 Ti.
- `references/Frostnova` (UPenn CIS 5650 student project, no licence stated): a Nubis³ cloud renderer in Vulkan,
  with a light voxel grid and a near/far march. Read it for N1's cloud cost.

## Assets and licences

WingSim is a **private project** of its owner (private GitHub repository, `LICENSE`: all rights reserved). It is not
sold and its source is not published. Because nothing is distributed, third-party material under any licence that
allows private use may be used, including GPL-2.0-only, GPL-3.0, LGPL, NOSA (NASA) and non-commercial (NC) licences.
Examples are the FlightGear aircraft, JSBSim data, OpenAP, Piper TTS and NASA data packages.
- Every third-party asset, library or dataset keeps a `CREDITS.md` next to its source (or an entry in the package
  README) and an entry in the root `CREDITS.md` with its licence. That way, sharing a build later can be checked:
  **any distribution, even to one person, re-activates those licences' obligations**, so ask the owner before
  producing anything meant to leave the owner's machines.
- Store-bought models ("royalty free") are never committed. Source art stays in the unversioned `assets/`.
The 737 MAX 8 model is CC-BY-4.0 (SAIMON584Models) — attribution is mandatory.
