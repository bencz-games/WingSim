# Northrop Grumman E-2D Advanced Hawkeye

Two T56-A-427A turboprops (5 100 SHP) with NP2000 propellers (8 blades, 4.11 m), a 7.32 m rotodome turning at
6 rpm, Sto-Wing fold and an arresting hook. Model: CC-BY-4.0, see `CREDITS.md`; built by
`tools/blender/e2d/build.sh`.

## Dimensions (published vs model)

Published: FAS DOD-101 "E-2 Hawkeye", Northrop Grumman / U.S. Navy fact sheets.

| Item | Published | Model |
|---|---|---|
| Length | 17.60 m | 17.600 m |
| Span | 24.56 m | 24.560 m |
| Folded width | 8.94 m | 9.09 m (thick root fairing of the outer panel) |
| Height (rotodome surface, struts at static compression) | 5.58 m | 5.56 m (simulated) |
| Height, struts fully extended, incl. top fairing | — | 6.13 m |
| Rotodome diameter | 7.32 m | 7.32 m |
| Propeller diameter (×2) | 4.11 m | 4.11 m |
| Main gear track | 5.93 m | 5.88 m |
| Wheelbase | 7.06 m | 7.135 m |
| Wing area | 65.03 m² | ≈64.5 m² |
| Wing root / tip chord | 3.96 / 1.32 m | 3.74 (side of body) / 1.36 m |

Corrections after scaling to the published length (×0.18109): outer panels stretched ×1.046 outboard of
\|y\| 3.72 (nacelles untouched), rotodome ×1.017 and propellers ×1.0946 about their centres, 15 HF wire ribbons
removed. The wing fold is one skewed hinge per side (axis solved from the spread and folded panel attitudes),
113.39°.

## Validation (tests/WingSim.Tests/E2DFlightTests.cs)

| Check | Published | Simulated |
|---|---|---|
| Height at rest | 5.58 m | 5.56 m |
| Take-off run (23 t) | minimum run 564 m (weight not stated) | 461 m at 103 KIAS |
| Cruise | ≈300 KTAS | trims at FL250 300 KTAS, 51 % TQ, 994 kg/h |
| Maximum level speed | 338 kt (E-2C+), ≈350 kt (E-2D) | 329 KTAS at 15 000 ft |
| Approach | 103 kt | 110 KCAS trimmed on a 3° path, land flaps, 15 % TQ |
| Stall at 20 t, flight idle, land flaps / clean | 75 kt (power-on, weight not stated) | 93 / 109 kt (warning 103 / 119) |
| Engine out at 130 KIAS, take-off flaps | controllable | 51 % pedal, heading held |
| Wing fold / hook / rotodome | ground only / — / 5–6 rpm | folds only with weight on wheels; hook 65°; 6 rpm |

## Systems and cockpit

- Same power, condition and start controls as the P-3C; flaps UP / TO / LAND = 0 / 20 / 30° [est] with aileron
  droop; three rudders (both outer fins and the right inner fin) on one rudder signal; directional augmentation.
- `controls.wing_fold`, `controls.tailhook`, `controls.radar` (rotodome 6 rpm, 1 rpm with the radar off).
- Gauges: `engines.N.torque_pct`, `shp`, `prop_rpm_pct`, `tit_c`, `ff_kgph`.

## Open points

- E-2D flap positions, NP2000 blade data, T56-A-427A limits and the gear oleos are estimates (no public NATOPS).
- The published 75 kt stall speed looks like a power-on value; the power-off minimum speed is 93 kt.
- The source livery reads "E-2C 163693"; lamps have no separate lens materials.
- No wing bone rig (folding outer panels): `structure.beam` runs for loads only.
