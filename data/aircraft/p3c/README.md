# Lockheed P-3C Orion

Four Allison T56-A-14 turboprops (4 600 SHP / 4 910 ESHP) with Hamilton Standard 54H60-77 propellers
(4 blades, 4.11 m), `propulsion.turboshaft` + `propulsion.propeller` components. Model: CC-BY-4.0, see
`CREDITS.md`; built by `tools/blender/p3c/build.sh`.

## Dimensions (published vs model)

Published: P-3 Orion Research Group (p3orion.nl), Jane's, NASA WFF *P-3B Experimenter Handbook* 548-HDBK-0001.
Model measured on `model/model.glb` (test `PropAircraftPackageTests.ModelHasThePublishedDimensions`).

| Item | Published | Model |
|---|---|---|
| Length incl. MAD boom | 35.61 m | 35.610 m |
| Span | 30.37 m | 30.369 m |
| Height (tyre to fin tip) | 10.27 m | 10.270 m |
| Propeller diameter (×4) | 4.11 m | 4.110 m |
| Inboard / outboard propeller axis \|y\| | 4.77 / 9.10 m | 4.773 / 9.103 m |
| Inboard propeller tip to fuselage | 1.00 m | 0.996 m |
| Main gear track | 9.50 m | 9.506 m |
| Wheelbase | 9.04–9.07 m | 9.043 m |
| Fuselage width | 3.45 m | 3.445 m |
| Horizontal tail span | 13.06 m | 13.063 m |
| Main / nose tyre radius | 0.508 / 0.356 m | 0.517 / 0.343 m |
| Static pitch attitude | −0.81° | −1.0° (simulated) |

Corrections after scaling to the published length (×0.947): wing span −14 % with a piecewise-linear spanwise
map of slope 1 across each nacelle band (nacelles and propellers move rigidly, undeformed); fuselage
cross-section ×0.93; fin stretched above the crown to the 10.27 m height; propellers rescaled about their hubs;
main legs moved aft to F.S. 621 and out to the 9.50 m track; nose leg moved aft and lengthened; HF wires removed.
The flight model uses the published planform (120.77 m²); the modelled wing is ≈4 % wider in chord.

## Validation (tests/WingSim.Tests)

| Check | Published | Simulated |
|---|---|---|
| T56-A-14 take-off SL static (`TurboshaftTests`) | 4 600 SHP, 4 910 ESHP, 1 077 °C | 4 591 SHP, 4 900 ESHP, 1 077 °C |
| Core airflow (cycle calibration) | 14.7 kg/s | 14.35 kg/s |
| Specific fuel consumption | ≈0.50 lb/ESHP/h | 0.484 |
| Ground idle TIT / rpm (NATOPS) | 445–645 °C / 96.3–99.1 % | 533 °C / 98 % |
| Max reverse TIT / rpm | 580–790 °C / 96.7–104.9 % | 637 °C / 98 % |
| Flight idle TIT | 430–705 °C | in band |
| Ground start: light-off / cut-out / time | 16–33 % / 57–64 % / 30–45 s | 18 % / 60 % / 40 s, peak 797 °C (< 830) |
| NTS on a windmilling engine, no decoupling | −150…−500 SHP | acts, no decoupling |
| Take-off at 142 000 lb (`P3CFlightTests`) | run 1 292 m, 50 ft 1 673 m | 1 106 m, 1 586 m (V_R 132 KIAS) |
| Economical cruise FL250 | 328 KTAS, ≈2 200 SHP/engine | trims, 2 125 SHP, TIT 875 °C, 1 780 kg/h |
| Maximum level speed 15 000 ft | 411 KTAS | 397 KTAS |
| Climb at 1 500 ft | 1 950 ft/min | ≈1 570–1 680 ft/min |
| Stall at 47 t, clean / land flaps | 133 / 112 kt | 127 / 111 kt (warning 135 / 126) |
| Approach 140 KCAS, land flaps, 3° path | 1.35 Vs + 5 | trims hands-off, pitch −3.2°, 31 % TQ |
| Outboard engine out, take-off flaps | controllable above VMC | 40 % pedal at 160 KIAS; full rudder not enough at 130 |

## Systems and cockpit

- Power levers: `controls.throttle.N` = flight range (flight idle → take-off), `controls.reverser.N` = ground
  range on the ground with the lever at idle (ground idle → max reverse). Idle on the ground is ground idle.
- Condition levers `controls.engine.N.condition` 0 FEATHER, 1 GROUND STOP, 2 RUN, 3 AIR START; start buttons
  `controls.engine.N.start`; autofeather switch `controls.autofeather`.
- Flaps UP / MANEUVER / TO-APP / LAND = 0 / 10 / 18 / 40° (indicator 0 / 39 / 78 / 100 %, NATOPS). The task
  brief's 0/18/78/100 mixed the two units: 18 is the degree value of the 78 % detent.
- Pitch trim `controls.stab_trim` = trimmed elevator position (degrees nose up, tab-trimmed boosted elevator);
  rudder and aileron trim; yaw damper.
- Gauges: `engines.N.torque_pct`, `shp`, `prop_rpm_pct`, `tit_c`, `ff_kgph`, `blade_angle_deg`, `nts`, `state`.

## Open points

- Source is a P-3A/B-style airframe in VP-11 markings; propeller ground clearance is 0.94 m (0.555 m
  published) because the wing sits ≈0.4 m high on the fuselage in the source.
- No wing bone rig (stiff wing): `structure.beam` runs for loads only.
- 54H60 blade twist, sections and inertia are estimates; static (stalled-blade) power is below theory at high
  blade angles (NACA TR-640 comparison), calibrated through the take-off run.
