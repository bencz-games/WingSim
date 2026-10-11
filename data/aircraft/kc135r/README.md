# Boeing KC-135R Stratotanker

Four-engine jet tanker: CFM F108 (CFM56-2B1) engines, manual (tab-driven) ailerons and elevators, powered
rudder, adjustable stabilizer, double-slotted flaps 0/20/30/40/50°, spoilers, four-wheel main bogies with
anti-skid (no autobrake, no thrust reversers) and a flying refuelling boom.

```
dotnet run --project src/WingSim.Game -- --aircraft kc135r --start runway|approach|cruise
```

Model: tools/blender/kc135r (source by Muhamad Mirza Arrafi, CC-BY-4.0, see CREDITS.md).

## Dimensions (model vs published)

Model space after `tools/blender/kc135r/build.sh` (Blender axes: +X left wing, +Y aft, +Z up; body axes in
`flight_model.json` are X fwd = −y, Y right = −x, Z down = −z). The source wings were 11 % too long relative to
the fuselage: the wing structure is stretched along the span from the side of body (factor 0.887,
`tools/blender/common/planform.py`), engines with their pylons and the main gear moved rigidly with their
attachment points (no oval nacelles or wheels).

| | Model | Published | Source / note |
|---|---|---|---|
| Length | 41.53 m | 41.53 m (136 ft 3 in) | USAF fact sheet; scale factor 1.0214 |
| Span | 39.88 m | 39.88 m (130 ft 10 in) | USAF; source model 44.43 m before the correction |
| Height (gear extended, fin top) | 12.95 m | 12.70 m (41 ft 8 in, on the ground) | parked at OEW the struts and tyres take ~0.2 m |
| Wing area (trapezoidal reference) | 226.9 m² | 226.0 m² (2,433 ft²) | USAF |
| MAC | 6.15 m (LEMAC x = −16.32) | — | from the model planform |
| c/4 sweep, dihedral | 36°, 7.0° | 35°, 7° | USAF / 707 family |
| Fuselage width | 3.87 m | 3.76 m | 707 family (D6-58322); the C-135 body is a little narrower |
| Horizontal tail span | 14.86 m | — | not corrected (no reliable published value) |
| Inboard / outboard engine stations | ±9.18 m / ±14.42 m | ≈ ±8.4 / ±14.2 m | measured on the D6-58322 707-120B drawings (±0.3 m); kept where the corrected wing puts the pylons so the inboard engine stays ahead of the high-speed aileron "thrust gate" |
| Main gear track | 6.65 m | 6.73 m (22 ft 1 in) | D6-58322 (707-120B) |
| Wheelbase | 14.32 m | — | nose wheels x = −4.81, bogie centres x = −19.13 |
| Main tyre / nose tyre radius | 0.534 / 0.383 m | — | model geometry |

## Flight model sources

- **Weights:** OEW 124,000 lb, MTOW 322,500 lb, fuel 200,000 lb (USAF fact sheet). Tank split, CG and
  inertia are estimates (see `flight_model.json`).
- **Engines:** F108-CF-100, 21,634 lbf (96.2 kN) (USAF). Rotor speeds of the CFM56 family (FAA TCDS E2GL,
  CFM56-3) [est], TSFC 0.36 static / ≈ 0.65 cruise (CFM56-2 class values) [est]. JSBSim has no KC-135; its
  generic `engine/CFM56.xml` (Aero-Matic) was only a sanity check.
- **High lift:** 707-family fixed-vane/main double-slotted flaps with little Fowler motion and the inboard
  high-speed aileron between the flaps (NASA CR-4746, Rudolph 1996, §2.1.1). No leading-edge devices on the
  C-135 wing [est].
- **Controls:** take-off flaps 20 (preferred) or 30 (short field), landing flaps 50, ≈ 60 % of the roll
  authority from the spoilers, EFAS rudder assist on outboard-engine failures (KC-135 flight manual study
  material) [est for travel and rates].

## Validation (tests/WingSim.Tests/Kc135rTests.cs)

| Check | Result | Target |
|---|---|---|
| Parked, 110.8 t | nose gear 7 % of the weight, pitch +0.3° | 4–14 % |
| Cruise FL300 M0.78, 110.7 t | α 2.2°, N1 89.6 %, 4,950 kg/h total | M0.78–0.79 at FL300–350 (460 KTAS at 30,000 ft, USAF); 3,600–5,000 kg/h [est] |
| Stall, 100 t, idle, 1 g (clean / 20 / 30 / 50) | 152 / 133 / 128 / 122 KIAS | clean ≈ 150 KIAS; flapped [est] |
| Stick shaker margin | 10 / 9 / 8 / 8 kt | 5–15 % above the stall (FAR 25.207) |
| Take-off 120 t, flaps 20, full thrust | VR 150 kt at 1,150 m, lift-off 168 kt at 1,520 m, 6.6° | ground roll 1.4–2.0 km [est], no tail strike (≈ 9° geometry limit) |
| Climb, 120 t, 5,000 ft, 250 KCAS | 4,490 ft/min | USAF: 4,900 ft/min (weight not stated) |

## Package variables

- Flaps lever `controls.flaps.lever` 0..4 = UP/20/30/40/50; trim `controls.stab_trim` 0..17 units (≈ 1°/unit);
  `controls.rudder_power` (OFF = manual tab reversion).
- **Boom** (`scripts/BoomControl.cs`; input mapping comes later, use `--set` or a UI):
  `controls.boom.hoist` (1 stowed, 0 lowered), `controls.boom.pitch` / `controls.boom.roll` (operator stick,
  rates), `controls.boom.telescope` (extend/retract). Outputs `surfaces.boom.elevation_deg`
  (below the horizontal, contact envelope 20–40°), `surfaces.boom.azimuth_deg` (±15°),
  `surfaces.boom.extension_m` (0–5.8 m), `boom.stowed`, `boom.in_envelope`.
  Example: `--set controls.boom.hoist=0,controls.boom.pitch=1 --sim-seconds 12`.
