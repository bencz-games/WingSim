# Boeing E-3A Sentry (AWACS)

Boeing 707-320B airframe with four Pratt & Whitney TF33-PW-100A turbofans (with reversers), manual
(tab-driven) ailerons and elevators, powered rudder, adjustable stabilizer, Krueger leading-edge flaps,
double-slotted trailing-edge flaps, four-wheel main bogies with anti-skid, and the AN/APY radar rotodome.

```
dotnet run --project src/WingSim.Game -- --aircraft e3a --start runway|approach|cruise
```

Model: tools/blender/e3a (source by Muhamad Mirza Arrafi, CC-BY-4.0, see CREDITS.md).

## Dimensions (model vs published)

Model space after `tools/blender/e3a/build.sh` (Blender axes: +X left wing, +Y aft, +Z up; body axes in
`flight_model.json` are X fwd = −y, Y right = −x, Z down = −z).

| | Model | Published | Source / note |
|---|---|---|---|
| Length | 46.61 m | 46.61 m (152 ft 11 in) | USAF fact sheet, Boeing D6-58322 (707-320B); scale factor 1.0038 |
| Span | 44.67 m | 44.42 m (145 ft 9 in) | +0.6 %, left as modelled (no span correction needed) |
| Height (gear extended, fin top) | 12.85 m | 12.60 m (41 ft 4 in, on the ground) | source gear legs shortened by 0.98 m (main) / 0.47 m (nose); ~0.25 m strut + tyre compression on the ground |
| Rotodome | Ø 9.14 m × 1.83 m, centre 6.66 m above the datum | 30 ft × 6 ft | USAF; source 9.64 × 1.67 m, re-proportioned |
| Wing area (strips) / reference | 291 m² / 283.4 m² | 3,050 ft² (283.4 m²) | 707-320B |
| MAC | 6.34 m (LEMAC x = −20.46) | — | from the model planform |
| LE sweep, dihedral | 37.2°, 6.3° inboard / 3.2° outboard | 35° c/4 | the source's outer wing is flatter than the 707's 7° [noted, not corrected] |
| Horizontal tail span | 14.6 m | 13.94 m (45 ft 8 in) | D6-58322; left as modelled |
| Fuselage width | 3.82 m | 3.76 m | D6-58322 |
| Inboard / outboard engine stations | ±10.00 / ±15.80 m | ≈ ±9.7 / ±15.4 m | measured on the D6-58322 707-320B front-view drawing (±0.3 m) |
| Wheelbase | 18.00 m | 17.98 m (59 ft 0 in) | D6-58322 |
| Main gear track | 6.53 m | 6.73 m (22 ft 1 in) | D6-58322; 3 % narrow, not corrected (bogies sit in the modelled wells) |
| Main / nose tyre radius | 0.60 / 0.452 m | — | model geometry |

## Flight model sources

- **Weights:** MTOW 325,000 lb (147,418 kg), zero-fuel 205,000 lb (92,986 kg), fuel 21,000 US gal (79,494 L)
  (USAF fact sheet); empty 185,000 lb (published E-3 data). Tank split, CG and inertia are estimates.
- **Engines:** TF33-PW-100A 21,000 lbf (93.4 kN) (fact sheet: 20,500 lbf). JT3D-class rotor speeds, TSFC
  0.52 static / ≈ 0.78 cruise, low-bypass lapse, reversers [est]. JSBSim has no TF33/JT3D deck.
- **High lift:** 707-320 Krueger flaps inboard plus mid-span/outboard leading-edge devices, fixed-vane/main
  double-slotted flaps, inboard high-speed aileron in the thrust gate (NASA CR-4746 §2.1.1). The 707-320B
  flap selector 0/10/14/20/25/30/40/50° is used for the cockpit detents [est: the E-3 keeps the 707 flight
  deck; not verified against the E-3 flight manual]. Take-off flaps 14, landing flaps 50 [est].
- **Rotodome:** a thick, AR 1.27 lifting disc at −2° [est] with the strut drag in its cd0.
  `controls.rotodome.mode` 0 stop / 1 maintenance (0.25 rpm) / 2 operational (6 rpm) (USAF), driven by
  `scripts/Rotodome.cs` through `systems.rotodome.azimuth_deg`.

## Validation (tests/WingSim.Tests/E3aTests.cs)

| Check | Result | Target |
|---|---|---|
| Parked, 132 t | nose gear 5 % of the weight, pitch +0.7° | 4–14 % |
| On station FL290 M0.74, 131.8 t | α 2.2°, N1 91.3 %, 7,550 kg/h total | operates above 29,000 ft (USAF); 6,000–9,000 kg/h [est] |
| Stall, 120 t, idle, 1 g (clean / 14 / 25 / 50) | 153 / 131 / 125 / 118 KIAS | [est] ranges in the test |
| Stick shaker margin | 12 / 10 / 9 / 8 kt | 5–15 % above the stall |
| Take-off 145 t, flaps 14, full thrust | VR 155 kt at 1,500 m, lift-off 170 kt at 1,860 m, 6.7° | ground roll 1.6–2.8 km [est], no tail strike (≈ 8.5° limit) |
| Climb, 130 t, 5,000 ft, 250 KCAS | 4,490 ft/min | 3,000–5,500 [est] |
| Rotodome | 6 rpm = 36°/s, 0.25 rpm, stop | USAF |
