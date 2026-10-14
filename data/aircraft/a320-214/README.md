# Airbus A320-214 (CFM56-5B4, SWISS HB-JLS)

WingSim's primary aircraft, in progress. The model, the animations and the flight deck are converted from the
FlightGear A320 family (GPL-2.0-only, see `CREDITS.md`) by `tools/blender/a320/build.sh` (research 14 E1); the systems
logic is the FlightGear aircraft's JSBSim systems and property rules, imported by `tools/fgimport` (research 14 A2).

**The flight model is a skeleton**: `flight_model.json` loads the aircraft and sits it on its gear (mass and tanks of
the FlightGear JSBSim model, gear from the 3D model, provisional engines and wing beam) but has **no aerodynamics**.
It does not fly and is kept out of the flight validation tests until the A320 flight model (A3) and the calibrated wing
structure (S1) land.

## Files

| File | What |
|---|---|
| `model/model.json` | The parted model: `airframe.glb` (wings skinned on the flexible-wing rig), `engine_<type>.glb` (CFM56, V2500, LEAP-1A, PW1100G; `package.json` `modelVariants` picks one), `flightdeck.glb` (drawn within 25 m) |
| `animations.json`, `model/engine_<type>.animations.json` | Surfaces, gear, doors, lights, options and the cockpit's moving parts on bus variables |
| `cockpit.json` | 598 controls with pick volumes, 314 annunciators by light ID, 14 display surfaces (placeholders until E3), eye points |
| `model/CONVERT.md` | Conversion report: everything left at rest or not converted, and why |
| `systems/`, `import/` | The imported systems graph and the FlightGear property map (`systems/IMPORT.md`) |

## Dimensions (published vs model)

Published: Airbus *A320 Aircraft Characteristics – Airport and Maintenance Planning* §2-1-1 (wing-tip fences). Measured
on the rendered rest pose by `tests/WingSim.Tests/AircraftScaleTests.cs`.

| Item | Published | Model |
|---|---|---|
| Span | 34.10 m | 34.099 m |
| Length | 37.57 m | 37.606 m |
| Main gear track | 7.59 m | 7.588 m |
| Wheelbase | 12.64 m | 12.525 m |
| Height on the ground | 11.76 m | 11.95–12.02 m (63–55 t), known deviation (backlog 08 §11) |
