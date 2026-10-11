# WingSim — guidance for Claude

Realistic flight simulator (not arcade) in **C# / .NET 10 + MonoGame 3.8 DesktopGL**, cross-platform
(Linux, Windows, macOS). Primary aircraft: **Boeing 737 MAX 8** with physically flexing wings.
The project owner speaks Portuguese: reply in Portuguese; code, identifiers, comments and commit
messages in English.

Read before non-trivial work:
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
```

Shaders (`.fx`) are compiled by MGCB during the Game build; on Linux this uses Wine (already set up).

## Layout and dependency rules

```
src/WingSim.Core         math (Vec3d/Quatd/Mat3d), WGS-84, units, tables       — no dependencies
src/WingSim.Physics      6-DOF rigid body (RK4, rotating ECEF), contact contracts
src/WingSim.Environment  atmosphere (US-1976), weather, wind, turbulence, sun
src/WingSim.World        terrain, airports, IGroundProvider implementation
src/WingSim.Sdk          public API for aircraft packages: variable bus, script base classes
src/WingSim.Aircraft     components (aero strips, engines, gear, structure), package loading
src/WingSim.Simulation   fixed-step orchestration, entities, render snapshots
src/WingSim.Engine       MonoGame: rendering, glTF/skinning, terrain, sky, input, cameras, UI
src/WingSim.Game         executable + MGCB content (shaders, fonts)
tests/WingSim.Tests      xUnit
data/aircraft/<id>/      aircraft packages (JSON + model.glb + scripts/*.cs)
assets/                  source art (not shipped); assets/**/work is generated and git-ignored
tools/blender/           reproducible Blender pipeline (python, headless)
```

Dependencies point one way: Core ← Physics ← Environment/World ← Sdk ← Aircraft ← Simulation ←
Engine ← Game. **Nothing below Engine may reference MonoGame.** Physics never touches rendering types.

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
