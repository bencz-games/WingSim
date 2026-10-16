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
| `package.json` | Manifest: the sound files (`sounds`), generic cockpit input (two thrust levers, nine flap detents, stabilizer trim 0–17 u at 0.3 u/s, rudder trim, engine start and fire controls), dimensions (`AircraftScaleTests`), cockpit eye, HUD lines, in-air start conditions, per-start cockpit states, the script order |
| `flight_model.json` | Mass and tanks, wing/stabilizer/fin strips with slats, Krueger flaps, Fowler flaps, ailerons and spoilers, bodies, two LEAP-1B, gear, contact points, the wing beam, and the sensors (research 14 A4): CAPT, F/O and auxiliary pitots, CAPT, F/O and alternate static sources with their position error [est], two AoA vanes, a TAT probe, the left and right IRS (selectors OFF/ALIGN/NAV/ATT, alignment 10 min to 70°12', 17 min to 78°15' [verificar]), the ISFD's attitude sensors, two radio altimeters, the standby compass, two VHF NAV receivers and an ADF. Every value carries its source |
| `performance.json` | The take-off "AFM" of the flight-setup calculator: field length and second-segment fits of the simulator's own FAR 25 take-offs (41 conditions; median +3 % against D6-38A004), V-speeds, take-off trim against the CG (`TakeoffPerformanceFitTests`; re-fitted from the TrimSolver on 2026-10-16 after the derived Fowler flap moment of research 14 FECHA 1.8: flaps 1/5/10/15/25 at the reference CG 6.92/4.40/3.41/2.60/1.76 → 7.08/4.83/3.98/3.28/2.59 u, CG slopes unchanged at 5.3–6.8 u/m, the FCOM tables' ≈ 6) |
| `variables.json` | The package's bus variables: pilot controls (`controls.*`), surface and system state |
| `animations.json` | Surfaces, gear, doors and lights on bus variables |
| `lights.json` | Exterior lights to FAR 25.1389–25.1401 (`ExteriorLightTests`): position, anti-collision, landing, turnoff, taxi, logo, wing |
| `failures.json` | Instructor-station catalogue: engine failures (fire, flame-out, seizure, partial power loss, EEC hung, reverser unlocked), gear uplocks, burst tyres and lost brakes, fuel pumps and tank leaks, air data probes (pitot inlet and drain, static ports, AoA vanes, TAT), ADIRUs, IRS, ISFD and its attitude sensors, radio altimeters, VHF NAV and ADF |
| `model/materials.json` | Material roles and texture bindings of the rebuilt model |
| `thumbnail.png` | Aircraft-menu thumbnail |
| `sounds/b737.json` | The sound (research 14 E2), the same generic model as the A320's with the 737's data: the LEAP-1B's fan tone (18 blades, 100 % N1 = 4 397 rpm), buzzsaw, fan broadband, jet and combustion noise, the core compressor and core stream by N2, starter and light-off; airframe, ground and weather sources; the stick shaker, the take-off configuration horn and the fire bell from the package's warning scripts; the fuselage and the flight deck volume; reference distances by source size (inlets and nozzles 3 m, jet 10 m, gear 3 m, flaps 8 m). Calibrated against the EASA noise TCDS of the 737-8 (LEAP-1B25, 82 644 / 69 308 kg): EPNL lateral 89.7 / flyover 84.7 / approach 95.1 EPNdB against 87.4 / 84.5 / 94.2; ground idle within 1.9 dB of the taxiing 737-700 (CFM56-7B) directivity of ACRP 11-02 Task 8 (no LEAP-1B data published); 76.7 dB(A) at the captain's ear at FL350 M0.78 (737-300 measured 77.3) |
| `sounds/fg/` | Seven recordings of the FlightGear 737-800 (fire bell, flaps, gear, reverser, rumble, stall, trim) converted by `tools/fgimport convert`, with their `CREDITS.md` (GPL-2.0) |
| `scripts/Adiru.cs` | The air data and inertial avionics (research 14 A4): ADR of each ADIRU over its own pitot, static source and vane (`Sdk/Avionics/AirDataComputer` with an SSEC [est]), `adr.N.*` and `ir.N.*` at ARINC 429 label rates with their sign/status, magnetic heading by a stored variation table (epoch 2025), wind; IAS, ALT and AOA DISAGREE comparators (5 kt / 5 s, 200 ft / 5 s, 10° / 10 s [verificar]); the ISFD on the auxiliary pitot and alternate static; the crew's altimeter settings at a new flight (STD above FL180, else the reported QNH) |
| `scripts/FlightControls.cs` | Primary and secondary flight controls: hydraulic rate limits, roll spoilers, speedbrakes, stabilizer trim, rudder pressure limiter, yaw damper, flap/slat schedule, column feel (`B737ColumnFeelTests`) |
| `scripts/LandingGear.cs` | Gear lever → doors → gear → doors sequencing, each leg's position for its strut (`gear.nose|main.L|main.R.position`, the overall `gear.position` is the least extended), the uplock failures (`failures.gear.<leg>.jam_up`) |
| `scripts/AutoBrake.cs` | RTO / 1 / 2 / 3 / MAX: decelerations 4, 5, 7.2, 14 ft/s² held by a PI loop; RTO above 90 kt; disarm logic |
| `scripts/ExteriorLights.cs` | Light interlocks (the taxi light is on the nose strut and goes dark as the gear retracts) |
| `scripts/StallWarning.cs` | Stick shaker: flap-dependent α onset below the measured stall angles (FAR 25.207) |
| `scripts/TakeoffConfigWarning.cs` | Take-off configuration horn: flaps, stabilizer green band, speedbrake, parking brake (FCOM 15.20) |
| `scripts/EngineFire.cs` | Fire detection, warning, fire switches, two bottles (FCOM 8.20); deterministic outcome |
| `scripts/FuelIndication.cs` | IMBAL and LOW fuel alerts with the FCOM hysteresis |

## Validation

The tests are in `tests/WingSim.Tests/B737*Tests.cs`: flight, ground, gear, engine, engine-out, handling qualities,
aerodynamic characteristics, speedbrake, column feel, wing flex, start and warnings, package; the air data chain against CS 25.1323/1325 and RVSM in `Sensors/AirDataCalibrationTests`. `ExteriorLightTests`,
`LoadSheetTests` and the take-off performance fits complete them. The data the package was built from is in
`docs/research/02-dados-737-max8.md`; the matrix against JSBSim's 737 is in `docs/research/10-jsbsim-parity.md`.
