# Airbus A320-214 (CFM56-5B4/3, SWISS HB-JLS)

The model, the animations and the flight deck are converted from the FlightGear A320 family (GPL-2.0-only, see
`CREDITS.md`) by `tools/blender/a320/build.sh` (research 14 E1); the systems logic is the FlightGear aircraft's JSBSim
systems and property rules, imported by `tools/fgimport` (research 14 A2). The flight model (research 14 FDM-A320) is
WingSim's own: strip aerodynamics on the model's planform, CFM56-5B4/3 turbofans, AC-calibrated gear and the S1 flexible
wing, validated against Airbus and certification data by `tests/WingSim.Tests/A320` (the matrix is backlog 08 §12).

**Flight controls are a temporary direct law** (`scripts/FlightControlLaw.cs`) until the fly-by-wire laws of research 14
A3 replace it; there is no autothrust or FMGC yet (A5). The laws will read only the sensors: the flight model measures
with its own probes, vanes, inertial units and radio altimeters (research 14 A4), and the ADIRS scripts
(`scripts/ata34-navigation/`) turn that into three ADRs, three IRs and their consolidated values. The aircraft is
selectable in the flight-setup menu and flies from the runway, an approach or cruise.

## Files

| File | What |
|---|---|
| `flight_model.json` | Mass and tanks, the wing/THS/fin strips with slats, flaps, ailerons, spoilers, bodies, two CFM56-5B4/3, gear, contact points, the wing beam, and the sensors (research 14 A4): CAPT, F/O and STBY pitots and cross-connected static sources with their position error [est], three AoA vanes, two TAT probes, three ADIRU inertial units (mode commanded by the ADIRS panel script, alignment by FlightGear's latitude law [verificar]), the ISIS attitude sensors, two radio altimeters, the standby compass, two VHF NAV receivers and an ADF. Every value carries its source tag |
| `failures.json` | Instructor-station catalogue: engines (fire, flame-out, seizure, partial power loss, FADEC hung, reverser unlocked), gear uplocks, burst tyres and lost brakes, tank leaks, electrical sources and buses, fuel pumps, hydraulic pumps, leaks, reservoirs and PTU, air data probes (pitot inlet and drain, static ports, AoA vanes, TAT), ADR 1–3, IR 1–3, the ISIS and its attitude sensors, radio altimeters, VHF NAV and ADF |
| `performance.json` | The take-off "AFM" of the flight-setup calculator: per CONF 1+F/2/3, field length and second-segment models fitted to the simulator's own CS 25 take-offs (re-flown 2026-10-16; the AC charts within ±5 %), V-speeds, the take-off THS set by the CG alone for every CONF (`trimByCg`, the Airbus rotation setting; `A320PerformanceTests`, `A320TakeoffRotationTests`) |
| `scripts/FlightControlLaw.cs` | TEMPORARY direct law: sidestick → `fctl.cmd.*` (elevator, ailerons with droop, roll spoilers, rudder through the FAC travel limiter, yaw damper), `fctl.law` |
| `scripts/FlightControlActuators.cs` | `fctl.cmd.*` → surface positions (rate limits), speedbrake, ground spoilers (FCOM DSC-27-10 logic: landing after a flight, partial on one gear, RTO above 72 kt wheel speed, retraction on disarm or a lever beyond 20° TLA), flaps/slats (CONF 1 vs 1+F), stays when A3 replaces the law |
| `scripts/LandingGear.cs`, `AutoBrake.cs`, `StallWarning.cs` | Gear lever sequencing (with the uplock failures `failures.gear.<leg>.jam_up`), autobrake LO/MED/MAX (1.7/3 m/s², MAX on RTO), stall warning per CONF (α thresholds) |
| `scripts/import/FlightGearCore.cs` | FlightGear's simulator clock for the imported graph, started past its power-up inhibits (generator line contactors 10 s, RAT 30 s): without it AC BUS 1/2 were dead in every flight |
| `scripts/ata24-electrical/ElectricalPower.cs` | ELEC and EMER ELEC PWR panels in their normal state (FCOM DSC-24-70), the IDG disconnect latch, the electrical failures (`failures.electrical.*`) → the imported network |
| `scripts/ata29-hydraulic/HydraulicPower.cs` | HYD panel (FCOM DSC-29-20), reservoir fill, the hydraulic failures (`failures.hydraulic.*`) → the imported circuits |
| `scripts/ata34-navigation/AirDataInertialReferences.cs` | The ADIRS panel and supply (FCOM DSC-34-NAV-10/20): IR mode selectors (OFF/NAV/ATT), ADR and IR pushbuttons, the ADIRUs' AC supply with the DC hot bus backup (ADIRU 2 and 3 for 5 min) and a 0.2 s ride-through [est]; the IR mode commanded to each inertial unit (`adirs.N.ir_mode_cmd`), ADR operating and IR aligned flags, the ADIRS CP lights (ADR/IR OFF, FAULT steady or flashing on an alignment fault, ON BAT), the ADR fault (`failures.adr.N`) → the imported ADR logic |
| `scripts/ata34-navigation/Adiru.cs` | The ADIRS avionics (research 14 A4 §2.5, §4; the contract of A3 §2.6): ADR 1–3 over their own pitot, static source, vane and TAT probe (`Sdk/Avionics/AirDataComputer` with an SSEC [est]), IR 1–3 from the inertial units, each word at its ARINC 429 label rate with its sign/status (`adr.N.*`, `ir.N.*`); the consolidation of the users (`Sdk/Control/TriplexMonitor`: `adr.voted.*`, `ir.voted.*`, rejection, ADR/IR DISAGREE; thresholds [est]); magnetic heading by a stored variation table (epoch 2025), wind; the ISIS; the crew's altimeter settings at a new flight (STD above FL180, else the reported QNH); restarted from the published start state after every placement (`OnPlaced`) |
| `scripts/FuelSystem.cs` | The fuel system (FCOM DSC-28, the C# rewrite of FlightGear's fuel.nas and a320-fuel.xml logic): wing and centre pumps, MODE SEL AUTO/MAN (slats, inner full, 5 min after the centre low level, 2 min after an engine start), outer-to-inner transfer at 750 kg (latched), crossfeed valve, fuel used per engine, imbalance and MODE SEL FAULT warnings, the systems graph's fuel inputs and FlightGear's engine and APU pipe tanks (`fdm.propulsion.tank.6–8`, filled by the graph's feed valves, emptied by the engines' fuel flow: the graph's ignition sees a running engine through them). Electrical power assumed available |
| `model/model.json` | The parted model: `airframe.glb` (wings skinned on the flexible-wing rig), `engine_<type>.glb` (CFM56, V2500, LEAP-1A, PW1100G; `package.json` `modelVariants` picks one), `flightdeck.glb` (drawn within 25 m) |
| `animations.json`, `model/engine_<type>.animations.json` | Surfaces, gear, doors, lights, options and the cockpit's moving parts on bus variables |
| `cockpit.json` | 598 controls with pick volumes, 314 annunciators by light ID, 14 display surfaces (placeholders until E3), eye points |
| `model/CONVERT.md` | Conversion report: everything left at rest or not converted, and why |
| `sounds/a320.json` | The sound (research 14 E2): physical sources synthesised from published data and calibrated to sound pressure levels — the CFM56-5B4's fan tone (36 blades, 100 % N1 = 5 000 rpm), buzzsaw above sonic tip speed, fan broadband forward and aft, jet mixing noise by Lighthill's law with the flight effect, combustion noise, and the core compressor and core stream by N2 (the idle whine and rumble the fan and mixed-jet laws miss), each with its directivity; airframe noise of gear, flaps, slats, wing and spoilers by q̄ and configuration, the turbulent boundary layer, buffet; ground roll, runway joints, touchdown, tyre squeal, brakes; rain, hail and wind from the weather; the stall warning (cricket and voice) and the master caution chime from the imported FWC; cockpit control clicks; the avionics ventilation fans on the flight deck with AC power (57 dB(A) [est]); reference distances by source size (inlets and nozzles 3 m, jet 10 m, gear 3 m, flaps 8 m); the double-wall fuselage (7.5 + 2.5 kg/m², 0.1 m cavity) and the cockpit and cabin volumes. Its patches recalibrate the kept FlightGear sounds. Measured: EPNL lateral 94.0 / flyover 88.0 / approach 95.3 EPNdB against the TCDS's 93.6 / 86.4 / 95.3; ground idle at 45.7 m within 1.7 dB of the taxiing CFM56 directivity of ACRP 11-02 Task 8 (mean +0.4 dB); 75.9 dB(A) at the captain's ear at FL350 M0.78 |
| `sounds/fg/` | The FlightGear sound import (`tools/fgimport sounds`): `A320-common-sound.json`, `cfm56-sound.json`, 32 FLAC recordings, `SOUNDS-IMPORT.md` (what was imported, disabled for Nasal-only inputs, or superseded by `sounds/a320.json`) and `CREDITS.md`. The APU, cabin calls and the FWC's synthetic voice wait for the Nasal rewrites that produce their inputs (research 14 A6) |
| `systems/`, `import/` | The imported systems graph and the FlightGear property map (`systems/IMPORT.md`; the map renames FlightGear's `/engines/engine[n]/state` and `/controls/gear/lever` to `fg.*` so the graph never writes the turbofans' or the gear script's variables, carries the FMGC vertical mode as an enumeration and feeds the graph's CG and masses from the mass model); its hydraulics, gear and SFCC do not drive the physics yet (A3). The RAT is exported (`hydraulic.rat.*`) for the exterior model. Its three pitot and static systems read the flight model's sensors (`pitot.capt|fo|stby.pressure_pa`, `static.*`), not the free stream |

## Provenance

Tags as in `flight_model.json`: **[AC]** Airbus *A320 Aircraft Characteristics – Airport and Maintenance Planning*
Rev. 44 (Jun 2024); **[TCDS]** EASA TCDS A.064 (airframe), E.003 (CFM56-5B); **[EEDB]** ICAO Engine Emissions Databank;
**[FCOM]** the A320 FCOM's published limits and schedules; **[model]** measured on the converted 3D model; **[cal]**
calibrated in the simulator against the published value named; **[est]** estimate (reasoning in the JSON comment).

| Value | Package | Source |
|---|---|---|
| MTOW / MLW / MZFW | 78 000 / 64 500 / 61 000 kg | [AC §2-1-1, weight variant WV015] |
| OEW, empty CG | 42 400 kg, 26.5 % MAC | [est] airline dry operating weight; CG [AC §2-3-0] light-weight reference |
| Empty CG height | 0.84 ± 0.15 m below the fuselage datum line, gear down | [est: Torenbeek class II] the OEW in its groups, each at its height on the model (z down): wing 8 400 kg at 0.65 m, fuselage 7 500 at 0.15, horizontal tail 775 at −1.0, fin 475 at −4.6, power plant 7 800 (two CFM56-5B, nacelles, reversers, pylons) at 2.0, gear 3 050 extended at 3.0, systems 7 950 (the remainder: APU, hydraulics, packs, avionics, flight controls, fuel system) at 0.9, furnishings 4 800 at −0.1, operator items 1 650 at 0.2. FlightGear's JSBSim A320 puts its CG 0.93 m below the same datum. It sets the arm of the take-off thrust's pitching moment (engine axis 2.09 m, checked by the AC nacelle clearance). Research 14 FECHA 1.8 (was 0.6 [est]) |
| Default load | 150 passengers, 3.5 t cargo, 9 t fuel: 69.1 t, CG 30.6 % MAC | [est] a mid-range airline take-off (MZFW 61 t) |
| Inertia | Ixx 0.95, Iyy 2.45, Izz 3.30 Mkg·m² (empty) | [est] scaled from the 737 package |
| Reference wing, MAC, LEMAC | 122.6 m², 4.1935 m, x = −15.224 m | [AC]; LEMAC from the main gear at 58.40 % MAC [AC §2-9-0] |
| Usable fuel | 6 264 kg per wing (outer cell 691 kg + inner 5 573 kg), 6 476 kg centre | [AC §2-1-1] 15 959 + 8 250 L at 0.785 kg/L; outer cell 880 L [FCOM DSC-28-10] |
| Maximum ramp mass | 78 400 kg | [AC §2-1-1, WV015] |
| Fill order, imbalance limits | outer → inner → centre; inner 500–1 450 kg take-off, 1 500–2 250 kg flight by the heavier tank; outer 690 kg | [FCOM DSC-28-10, LIM-28] (public training copies) |
| CG envelope | forward 15 → 25 % MAC, aft 40 → 36.5 % MAC over 37–78.4 t | [est] shape of public training material; the WBM figure is not public |
| Wing planform, slat/flap/aileron/spoiler spans | strips | [model], checked against [AC §2-2-0] |
| Wing CLmax, lift slope, stall knee, incidences | 1.46, 6.4/rad, 0.9, +1.5/+1.5/0/−1.5° | [cal] VS1g clean (FCOM-derived table) and cruise attitude |
| Slat and flap increments | slat clMax 0.93; flap equivalent deflections 8.3/11/14/16° (10/15/20/35°) with CLmax ratios 0.40/0.50/0.47/0.386 (`clMaxRatioSchedule`) | [cal] together (FECHA 1.8): VS1g of CONF 1, 1+F, 2, 3, FULL within ±0.7 %, CONF FULL approach attitude 2.5° (2–4°), ground-roll CL 0.67 at α 0 in CONF 1+F (FlightGear's JSBSim A320 0.655, `tools/validation/jsbsim/takeoff_roll.py`); trimmed-CLmax α 16.5/17.5/16.5/17.3° (FlightGear's α max 15/14.5/14.5°). DATCOM's single-slotted flap gives ≈ 9.3/13.3/16.9/23° |
| Flap profile drag | 0.9·(c_f/c)^1.38·sin²δ at the real angle (Young); 15° and 20° × 1.3 (0.0135, 0.0235) | [est] Young/Torenbeek §G-5; [cal] the AC take-off charts §3-3-1/§3-3-2 (FECHA 1.1, 1.8) |
| Fowler pitching moment | Δcm = −cl·(c'/c − 1)/4 | [est] the extended chord's lift at its own quarter chord (FDM `AirfoilModel`; FECHA 1.8, was an underived 0.06) |
| Buffet (CLmax vs Mach) | table | [cal] 1.3 g buffet margin at FL350 M0.78 near 64 t |
| Parasite drag, cruise TSFC | — | [cal] specific-range guarantees FL350/FL370 M0.78 (Airbus purchase agreements) |
| Rudder | chord 35 %, effectiveness 2.1 | [model] span/chord; [cal] VMCA 105–111 KCAS |
| Take-off / MCT thrust | 120.1 / 108.4 kN, flat to 30 / 25 °C | [TCDS E.003] |
| CLB rating, altitude lapse | N1c 93.5 %, +0.6 %/1000 ft, limit 107 % | [est] climb/TO ratio; [cal] AC take-off charts at altitude, climb to FL370 |
| Fuel flow | TSFC 0.335, slope 0.10 | [EEDB 01P08CM105] four LTO points |
| N1/N2 limits, EGT limits, dry mass | 104 %/105 %, 940/905/725 °C, 2 455 kg | [TCDS E.003] |
| Spool, start, idle | ground idle N1 19.5 % | [est] CFM56-class; auto-start sequence [FCOM DSC-70-80] |
| Gear strokes, tyres, wheel spacing | 469.9 / 430 mm, 46×17 R20 / 30×8.8 R15 | [AC §2-9-0, §2-14-0] |
| Gear springs | air springs, tyres 1.7 / 1.2 MN/m | [cal] AC §2-3-0 ground clearances at three loads, AC §7-3-0 gear loads |
| Brakes | 60 kN·m per wheel, anti-skid 10 % slip | [cal] AC §3-4-1 demonstrated landing distance |
| Damping, metering, limit loads | — | [est] as the 737 (Currey) |
| Wing beam EI, GJ, mass per length | 9 elements | [cal] S1 §2: f1 2.0–2.8 Hz at MTOW, 1 g cruise tip 0.5–0.9 m |
| Control travels, THS range, rudder travel limiter | elevator 30/17°, ailerons ±25°, THS 13.5° UP/4° DN | [FCOM DSC-27]; limiter shape between end points [est] |
| Elevator power | plain-flap effectiveness 0.80 (Cmδe ≈ −1.7 /rad) | [est] DATCOM 6.1.1.1 empirical correction of the thin-airfoil τ (c_f/c 0.32, t/c 0.10); passes CS 25.107(e) with one engine out at full stick (FECHA 1.8) |
| Ground mode of the temporary law | elevator 20° UP / 15° DN at full stick above 75 kt ground speed, linear in the stick | [verificar] FlightGear `a320-fcs.xml` (linear, ±0.02 dead band) and training material (70–75 kt); no FCOM text found; no published sidestick order curve (FECHA 1.8) |
| Tail downwash in ground effect | the wing vortex system's full mirror image (`groundImageFactor` 1) | [est] ESDU 72023's construction; ground-effect neutral point 63.1 % MAC, behind the main gear (58.4 %) (FECHA 1.8) |
| Take-off THS setting | by CG only: 3.05° UP at 20 %, 0.89° UP at 28 %, 1.0° DN at 35 % MAC | [pub + est] NTSB CHI01FA104 (37.6 % → 1.7° DN) with the airplane's climb-trim slope −0.27°/% MAC (performance.json header) |
| Stall-warning onset | α 12.5/12.1/12.1/12.7° (CONF 1+F/2/3/FULL), 15.0° CONF 1, 10.2° clean | [cal] flown stalls warn 5.6–8.0 % above the stall (CS 25.207 ≥ 5 %) (FECHA 1.8) |
| Air data probes, vanes, IRUs, radio altimeters | positions on the converted fuselage; position error a₀ −0.010, α −0.080/rad, M² 0.006, flaps −0.0002/deg | [est] topology FCOM DSC-34 and FlightGear `Systems/pitot-static.xml`; raw errors of 1–3 % of q_c (AFFTC-TIH-81-5); the ADR residual inside CS 25.1323/1325 (`AirDataCalibrationTests`: ≤ 0.2 kt, ≤ 11 ft) |
| IR alignment time | (0.002·lat² + 5) min: 9.1 min at 45°, 17.3 min at 78.25° | FlightGear `Nasal/Systems/ADIRS/ADR.nas` `calcAlignTime` [verificar against the FCOM table] |
| Radio altimeter offset | 2.30 m: −1.0 / −1.2 ft on the ground at the default load | [cal] `A320AdirsTests` |
| Take-off performance | `performance.json` | fitted to `TakeoffHarness` with the A320 profile; checked against [AC §3-3-1/3-3-2] |

## Dimensions (published vs model)

Published: [AC §2-1-1, §2-2-0, §2-3-0] (wing-tip fences). Measured on the rendered rest pose by
`tests/WingSim.Tests/AircraftScaleTests.cs` and on the parked aircraft by `A320GroundTests`.

| Item | Published | Model |
|---|---|---|
| Span | 34.10 m | 34.099 m |
| Length | 37.57 m | 37.606 m |
| Main gear track | 7.59 m | 7.588 m |
| Wheelbase | 12.64 m | 12.525 m |
| Door sill D1 / D4, nacelle clearance (3 loads) | AC §2-3-0 | within 5 cm; static pitch within 0.2° |
| Fin tip height (3 loads) | 11.81–12.08 m | 0.13–0.18 m high (model art, backlog 08 §11) |
