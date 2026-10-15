# Boeing 737 MAX 8 (CFM LEAP-1B)

WingSim's validated reference aircraft, alongside the primary aircraft, the A320 (research 13 §30.4).
- **Model:** the CC-BY-4.0 "Boeing 737 MAX 8" by SAIMON584Models (`CREDITS.md`; the attribution is mandatory),
  rebuilt by `tools/blender/b737max/build.sh`: re-scaled, split into animated parts, rigged for wing flex and
  re-materialed.
- **Flight model:** WingSim's own (strip aerodynamics, LEAP-1B turbofans, oleo-pneumatic gear, flexible wing),
  validated against Boeing's published data (D6-38A004 airport planning, FCOM/FCTM) by the `B737*Tests`.
- **Systems:** package scripts.
- **Cockpit:** none animated. Flying is through the generic input and the text HUD.

## Files

| File | What |
|---|---|
| `package.json` | Manifest: generic cockpit input (two thrust levers, nine flap detents, stabilizer trim 0–17 u at 0.3 u/s, rudder trim, engine start and fire controls), dimensions (`AircraftScaleTests`), cockpit eye, HUD lines, in-air start conditions, per-start cockpit states, the script order |
| `flight_model.json` | Mass and tanks, wing/stabilizer/fin strips with slats, Krueger flaps, Fowler flaps, ailerons and spoilers, bodies, two LEAP-1B, gear, contact points, the wing beam. Every value carries its source |
| `performance.json` | The take-off "AFM" of the flight-setup calculator: field length and second-segment fits of the simulator's own FAR 25 take-offs (41 conditions; median +3 % against D6-38A004), V-speeds, take-off trim against the CG (`TakeoffPerformanceFitTests`) |
| `variables.json` | The package's bus variables: pilot controls (`controls.*`), surface and system state |
| `animations.json` | Surfaces, gear, doors and lights on bus variables |
| `lights.json` | Exterior lights to FAR 25.1389–25.1401 (`ExteriorLightTests`): position, anti-collision, landing, turnoff, taxi, logo, wing |
| `failures.json` | Instructor-station catalogue: engine fire (`failures.engine.N.fire`) |
| `model/materials.json` | Material roles and texture bindings of the rebuilt model |
| `thumbnail.png` | Aircraft-menu thumbnail |
| `scripts/FlightControls.cs` | Primary and secondary flight controls: hydraulic rate limits, roll spoilers, speedbrakes, stabilizer trim, rudder pressure limiter, yaw damper, flap/slat schedule, column feel (`B737ColumnFeelTests`) |
| `scripts/LandingGear.cs` | Gear lever → doors → gear → doors sequencing |
| `scripts/AutoBrake.cs` | RTO / 1 / 2 / 3 / MAX: decelerations 4, 5, 7.2, 14 ft/s² held by a PI loop; RTO above 90 kt; disarm logic |
| `scripts/ExteriorLights.cs` | Light interlocks (the taxi light is on the nose strut and goes dark as the gear retracts) |
| `scripts/StallWarning.cs` | Stick shaker: flap-dependent α onset below the measured stall angles (FAR 25.207) |
| `scripts/TakeoffConfigWarning.cs` | Take-off configuration horn: flaps, stabilizer green band, speedbrake, parking brake (FCOM 15.20) |
| `scripts/EngineFire.cs` | Fire detection, warning, fire switches, two bottles (FCOM 8.20); deterministic outcome |
| `scripts/FuelIndication.cs` | IMBAL and LOW fuel alerts with the FCOM hysteresis |

## Validation

The tests are in `tests/WingSim.Tests/B737*Tests.cs`: flight, ground, gear, engine, engine-out, handling qualities,
aerodynamic characteristics, speedbrake, column feel, wing flex, start and warnings, package. `ExteriorLightTests`,
`LoadSheetTests` and the take-off performance fits complete them. The data the package was built from is in
`docs/research/02-dados-737-max8.md`; the matrix against JSBSim's 737 is in `docs/research/10-jsbsim-parity.md`.
