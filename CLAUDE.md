# WingSim — guidance for Claude

Realistic flight simulator (not arcade) in **C# / .NET 10 + MonoGame 3.8 DesktopGL**, cross-platform
(Linux, Windows, macOS). Primary aircraft: **Boeing 737 MAX 8** with physically flexing wings.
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
native/mgruntime/build.sh                      # rebuild the MonoGame Vulkan runtime fork (built one committed in bin/)
dotnet build src/WingSim.Game.Vulkan           # the Vulkan build (executable also named WingSim)
tools/parity/capture.sh BIN OUT [scene…]       # backend parity captures; compare with tools/parity/compare.py
```

**Graphics backend move (docs/research/12-monogame-backend.md):**
- The renderer is moving from DesktopGL (MonoGame 3.8.6, SM3/MojoShader) to **Vulkan** (MonoGame Native, SM 6.0 via
  DXC).
- `WingSim.Engine`/`WingSim.Game` and `src/WingSim.Game/Content/Shaders` are the frozen DesktopGL reference (tag
  `desktopgl-reference`). Rendering work goes to the Vulkan build: `src/WingSim.Engine.Vulkan`,
  `src/WingSim.Game.Vulkan` and the SM 6.0 library in `src/WingSim.Shaders`, with no compatibility layer.
- Every rewritten pass must match the reference captures or be measurably better (`tools/parity`).
- DesktopGL stays the default until every check passes on Vulkan, then it is deleted. The `*.Vulkan` projects that
  link the sources are transitional: at the switch-over `WingSim.Engine`/`WingSim.Game` become the Vulkan projects
  with the real files, and no linked-source project remains (research 12 §9.1).
- MonoGame accepts no AI-written contributions: runtime fixes live in `native/mgruntime`, never as upstream PRs.

**Machine load (the owner's PC hard-freezes under sustained full load):** parallel agents serialise heavy work.
Every build/test runs as `flock /tmp/claude-1000/wingsim-build.lock dotnet build … -m:2 -nodeReuse:false
-p:UseSharedCompilation=false` (without the last two flags a reused MSBuild node or VBCSCompiler inherits the lock
and holds it forever); tests with `-- RunConfiguration.MaxCpuCount=2`. GPU timing runs only under
`flock /tmp/claude-1000/wingsim-gpu.lock`.

Shaders (`.fx`) are compiled by MGCB during the Game build: DesktopGL through Wine (fxc, already set up), Vulkan with the
native DXC that ships with `dotnet-mgcb`.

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
src/WingSim.Engine       MonoGame: rendering, glTF/skinning, terrain, sky, input, cameras, UI (DesktopGL build, frozen)
src/WingSim.Game         executable + MGCB content (shaders, fonts) (DesktopGL build, frozen)
src/WingSim.Engine.Vulkan  the engine sources on MonoGame Native/Vulkan (+ files that differ: *.Vulkan.cs)
src/WingSim.Game.Vulkan    the Vulkan executable (game sources linked; DesktopVK content)
src/WingSim.Shaders      SM 6.0 shader library of the Vulkan build (Placeholders/ until each pass is rewritten)
native/mgruntime         MonoGame native runtime fork: vendored source (src/), committed libraries (bin/), build.sh
tests/WingSim.Tests      xUnit
data/aircraft/<id>/      aircraft packages (JSON + model.glb + scripts/*.cs)
assets/                  source art (not shipped); assets/**/work is generated and git-ignored
tools/blender/           reproducible Blender pipeline (python, headless)
```

Dependencies point one way (project references, see docs/CODEMAP.md):
Core ← Physics, Environment, Sdk; Physics ← World; Core+Environment ← Packages; Core+Physics+Environment+Sdk+Packages ←
FlightDynamics; Sdk ← Scripting; FlightDynamics+World+Scripting ← Simulation ← Engine ← Game; the Engine reads Packages,
never the FDM directly. **Nothing below Engine may reference MonoGame.** Physics never touches rendering types. `tests/WingSim.Tests/ArchitectureTests` enforces the graph: a new project or edge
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

## Assets and licences

WingSim is open source under **GPL-2.0-or-later** (`LICENSE`). GPL-compatible third-party material (e.g.
FlightGear aircraft, JSBSim data) may be used, with attribution; non-commercial (NC) licences may not.
Every third-party asset keeps a `CREDITS.md` next to its source and an entry in the root `CREDITS.md`.
The 737 MAX 8 model is CC-BY-4.0 (SAIMON584Models) — attribution is mandatory.
