# 10 — JSBSim parity matrix (2026-10-13)

> **Paths are as of the review.** Since step C2 `src/WingSim.Aircraft` is `src/WingSim.FlightDynamics`: `FlightModel/AircraftFlightModel` → `Executive/FlightDynamicsModel`, `FlightModel/{FlightComponent,ComponentRegistry,FlightModelDocument}` → `Executive/`, `MassModel` → `MassBalance/`, `TrimSolver` → `Initialization/`, `Gear/` → `GroundReactions/`; `Packages/` and `Lighting/` moved to `src/WingSim.Packages` (C1). `docs/CODEMAP.md` has the current map.

Workstream ARCH. What JSBSim (`references/jsbsim`, the FDM behind FlightGear) models, what WingSim models today, how much
each gap matters for a study-level 737 MAX 8, and the measured test that closes it. It complements
`06-jsbsim-referencia.md` (architecture and licence policy, written before most of the current FDM existed) and feeds
the backlog `08-lacunas-e-backlog.md`. The licence policy of doc 06 §6 still applies: read and cite JSBSim, never copy
its code or tables; JSBSim data are a sanity comparison, not a package source.

Paths: `JSB:` = `references/jsbsim/` (main checkout), `WS:` = `src/` of WingSim.

**Legend.** Status: ✅ has (equal or better), 🟡 partial, 🔴 missing, ➖ not applicable to WingSim's goals.
Importance for a realistic 737: **H** (a pilot or a published test would notice), **M** (systems depth, other aircraft),
**L** (niche). Every gap carries an acceptance test; "published" means FCOM/AFM/APD/TCDS/FAR/MIL data or a JSBSim
check case.

---

## 0. Summary

WingSim is **ahead of JSBSim** in the parts it chose to build deeply: strip aerodynamics with dynamic stall and ground
effect (emergent stability derivatives), RK4 in rotating ECEF at 240 Hz, an oleo strut with metering pin, a tyre model
with relaxation lengths and RWYCC friction, brakes with heat and anti-skid, an EEC flat-rated turbofan with a full
start/windmill/relight state machine, a BEMT propeller with P-factor and slipstream, a modal flexible wing, Dryden
turbulence with exact discretisation, cloud/CAT/mechanical turbulence, microbursts and a sounding-capable atmosphere.

It is **behind JSBSim** in the "engineering surround" and in aircraft systems:

1. **No control-system library** (`FGFCS`): actuators, filters, PID, switches, sensors exist only as ad-hoc script code;
   no hysteresis, no failure modes, no autopilot/autothrottle.
2. **No aircraft systems beyond fuel**: hydraulics (which would rate-limit and power the surfaces), electrics, bleed
   air/packs, APU; JSBSim ships these as `<system>` files.
3. **Air data is thin** (`FGAuxiliary`): no EAS, α̇/β̇, γ, Nx/Ny, pilot-station accelerations, Euler rates, pitot-static
   errors.
4. **Initialisation is longitudinal only** (`FGTrim` has full, turn, pull-up and ground modes) and there is no
   linearisation (`FGLinearization`).
5. **No fuel transfer/dump/refuel, tank temperature/density or tank inertia** (`FGTank`, `FGPropulsion`).
6. **No external forces** (`FGExternalReactions`: tow, catapult, parachute, refuelling contact) and no
   lighter-than-air (`FGBuoyantForces`).
7. **No event scripting / failure injection** (`FGScript`) and no state recording/replay.
8. ~~**The input layer cannot command one engine**~~: per-engine levers, engine selection, quadrant axes and start
   controls since 2026-10-14 (§2.1, research 14 A1).

---

## 1. Method

Read: `JSB:src/FGFDMExec.*`, every model in `JSB:src/models/` (incl. `atmosphere/`, `flight_control/`,
`propulsion/`), `JSB:src/initialization/` (trim, simplex trim, linearization, initial conditions),
`JSB:src/input_output/` (property manager, scripts, sockets, output), `JSB:aircraft/737/737.xml` and its init files,
`JSB:engine/CFM56.xml`, `JSB:systems/*.xml`, `JSB:scripts/737_*.xml`, `JSB:check_cases/` and the Python regression
suite `JSB:tests/Test*.py`. WingSim side: every `FlightComponent` type registered in
`WS:WingSim.Aircraft/FlightModel/ComponentRegistry.cs:14-28`, the executive (`AircraftFlightModel`,
`AircraftEntity`, `RigidBodyIntegrator`), the environment coupling, the 737 package (`data/aircraft/b737-max8/`) and
the test suite.

JSBSim's model execution order (`JSB:src/FGFDMExec.h:225-241`) is Propagate, Input, Inertial, Atmosphere, Winds,
Systems, MassBalance, Auxiliary, Propulsion, Aerodynamics, GroundReactions, ExternalReactions, BuoyantForces, Aircraft,
Accelerations, Output. WingSim's step (doc 09 §2) is scripts (≈ Systems) → mass → ground/NED → atmosphere and winds →
component `PreStep` (propulsion, gear, surface lags) → 4 RK stages of loads + EOM → fuel burn, outputs, air data
(≈ Auxiliary, published *after* the step).

---

## 2. Specific checks requested by the owner

### 2.1 Per-engine throttle and asymmetric thrust

- **Physics: ✅.** Each `propulsion.turbofan` reads its own lever (`throttleVar`: `controls.throttle.1` / `.2`,
  `data/aircraft/b737-max8/flight_model.json:171,190`) and applies its thrust at its own position along its own line:
  `loads.AddForceAtPoint(_direction * _thrust, ctx.FromCg(_position))` (`WS:WingSim.Aircraft/Propulsion/TurbofanComponent.cs:679-680`).
  The 737 engines sit at y = ∓5.03 m, z = +2.3 m (body Z down, datum at the nose): one engine at thrust gives a yaw
  moment T·y and a nose-up pitch moment from the thrust line below the CG, with no special-case code. Propellers do the
  same plus torque reaction and P-factor (`PropellerComponent.cs:10-19`).
- **Input: ✅ (2026-10-14, research 14 A1).** `FlightInput` moves the levers per engine: engine selection (E, then 1–4;
  E, E all; `input.engine_select`), per-lever actions (`Throttle1Increase…`, `Reverse1..4`), per-lever axes
  (`Throttle1..4`, `Reverser1..4`), the package's detents with capture and per-axis calibration
  (`cockpit.thrustLevers`), the reverse interlock, and the start controls of `cockpit.engineControls` (bindings and the
  pause menu's Engines page). Tests: `InputBindingsTests` (`EngineSelectMovesOnlySelectedLevers`,
  `PerLeverAxesOverrideTheCommonAxis`, `DetentCaptureAndCalibration`, `ReverseNeedsIdle`,
  `HeadlessKeyboardRunAdvancesLeverTwoOnly`: E, 2, Page Up for 2 s → lever 2 at 0.70, lever 1 at 0, engine 2 N1 above 70 %
  with engine 1 at ground idle). The original state was: `FlightInput.cs:177-197` wrote the same value to every lever; `InputAction` had only `ThrottleIncrease/Decrease/Idle/Toga` and `FlightAxis` a single `Throttle`;
  reversers likewise. There was no binding or menu for start levers (`controls.engine.N.fuel_control`), start switches
  or engine failures, and the owner's experiment (advance one throttle) was **possible only from tests or `--keys` scripts
  that write the bus**, not from the keyboard, a joystick or the menu.
- **Acceptance:** (a) input: bindings `Throttle1Increase…`, per-lever axes `Throttle1..4`, "select engine" modifier
  (keys 1–4 like MSFS/X-Plane), start-lever toggles; `InputBindingsTests` extended; (b) physics: new test
  `AsymmetricThrustYawsAndRollsTowardTheIdleEngine`: 737 trimmed at 250 KIAS/10 000 ft, hands off, yaw damper off,
  engine 1 to idle and engine 2 to MCT in 1 s; after 5 s the yaw rate is towards the idle engine, sideslip builds with
  the nose towards the idle engine, and roll follows towards the idle engine (yaw–roll coupling and dihedral effect);
  magnitudes compared with the JSBSim 737 under the same script (`JSB:scripts/737_cruise.xml` as a template) within a
  factor documented in the test. **Done 2026-10-14:** `B737EngineOutTests.AsymmetricThrustYawsAndRollsTowardTheIdleEngine`
  (engine 2 to full thrust) against JSBSim 1.3.2's 737 with its yaw damper removed
  (`tools/validation/jsbsim/asymmetric_thrust.py`): after 5 s WingSim r −2.51 °/s, β +1.52°, φ −25.7° (66.8 t, N/Izz
  0.0858 rad/s²) against JSBSim −2.37 °/s, +1.70°, −28.1° (48.5 t, 0.1087 rad/s²); normalised by N/Izz, 1.34, 1.13 and
  1.16 of JSBSim (limits 2, 2 and 3).

### 2.2 Engine-out yaw and roll

- **✅ emergent, validated for controllability.** `tests/WingSim.Tests/B737EngineOutTests.cs` flies V2 engine failure
  (heading within 10°, steady rudder < 20°, positive climb) and a VMCA sweep (95–120 KIAS, §25.149, AC 25-7D §4.3).
  Roll is not scripted: it comes from the strip model (the advancing wing in a yaw rate gains lift; sideslip on a swept,
  dihedral wing). The "engine at idle stands in for windmilling" note in that test is stale: `fuel_control` now exists
  and a windmilling engine produces drag (`TurbofanComponent.cs:494-495`).
- **Gaps (🟡):** ~~no free-response test (§2.1 b)~~ done; ~~no test with the engine *cut*~~ done; 2nd-segment one-engine
  gradient ≈ 1 point low at flaps 25 against the airport-planning charts (backlog 08 §2), unchanged.
- **Acceptance:** `EngineCutAtV1WindmillDragMatchesTheAfmGradient`: cut via `fuel_control = 0` at V1, published
  2nd-segment gradient (FAR 25.121(b) ≥ 2.4 % with AFM margin) within 0.3 points. **Done 2026-10-14:** at the AFM's
  climb-limited mass (75.7 t, 8 000 ft ISA, flaps 5; `performance.json`) the balanced-field take-off with engine 1 cut at
  V1 151 KIAS gives 2.33 % (required 2.4 % ± 0.3). `EngineFailureAtV2IsControllable` and `VmcaFlaps5IsRealistic` now
  fly the critical engine cut and windmilling (AC 25-7D §4.3): heading within 1.3°, steady rudder 13°, VMCA 104 KIAS.

### 2.3 P-factor equivalents for propellers

- **✅ better than JSBSim.** JSBSim shifts the thrust point by a constant `P_Factor` × α (`JSB:src/models/propulsion/FGPropeller.h:238-239,352`).
  WingSim computes the asymmetric disc loading from a quasi-steady azimuthal BEMT analysis (in-plane normal force and
  thrust-centre offset, `WS:WingSim.Aircraft/Propulsion/PropellerPerformance.cs:29`, `PropellerComponent.cs:14-19`),
  with torque reaction and slipstream swirl on the strips (`PropellerSlipstream.cs`). Tests: `PropellerLoadsTests`.
- **Not applicable to the 737** (turbofans: the analogue is inlet momentum drag acting at the inlet in sideslip and
  at angle of attack: 🔴, importance L–M; the nacelle normal force is modelled by `aero.body` "nacelles").

### 2.4 Gyroscopic effects

- **✅.** `IForceModel.InternalAngularMomentumBody` sums every component's angular momentum and the integrator solves
  `I ω̇ = M − ω × (I ω + h)` (`WS:WingSim.Physics/RigidBody/RigidBodyIntegrator.cs:67-70`). Turbofan fan spool:
  `h = direction · I_spool · ω_N1` (`TurbofanComponent.cs:149-150`, `spoolInertia` 100 kg·m² in the 737 package);
  propellers likewise. JSBSim does this only for propellers/rotors (`FGPropeller.cpp:305-316`), not for turbines.
- **~~Gap~~ closed 2026-10-14 (A1):** the reaction torque of spool acceleration (`−dh/dt`) is applied for turbofans
  (`TurbofanComponent.SpoolReactionTorque`, through every RK stage); `SeizedEngineStopsAndDragsMoreThanWindmilling`
  integrates it over a seizure: 40 391 N·m·s against h₀ 40 391 N·m·s (±5 % required). Both fans turn the same way:
  an unsteered RTO now ends at 92.2° instead of 89.9° (the gear takes the roll torque; `B737GearTests` allows ±2.5°).

### 2.5 Spool-up dynamics

- **✅ better than JSBSim.** JSBSim's `FGTurbine` moves N1/N2 with constant-rate `Seek` limits
  (`JSB:src/models/propulsion/FGTurbine.cpp:403-413`) and a lag on N2 above idle. WingSim: N1 governed by the EEC with a
  speed-dependent acceleration limit (excess-torque shape), altitude/density effect, separate decel, sub-idle N2 as the
  primary state for starter/windmill/light-off (`TurbofanComponent.cs:425-440`, `:457-499`). Test:
  `B737EngineTests` (idle → 95 % in 6–7 s on the ground, ≤ 5 s in flight, 14 CFR 33.73).
- **Gaps (🟡, M):** no transient fuel-flow/EGT overshoot from the fuel schedule, no bleed or generator load on the core,
  no surge/stall margin. Acceptance: EGT overshoot on a slam acceleration against a published LEAP-1B/CFM56-7B start/
  accel trace (ICAO/EASA TCDS data where available), within 15 °C.

### 2.6 Flight-control actuator rate limits

- **🟡.** Surfaces are rate-limited in the package script (`data/aircraft/b737-max8/scripts/FlightControls.cs:14-17,275-280`:
  aileron 60°/s, elevator 50°/s, rudder 50°/s, spoilers 60°/s, flaps by segment time, stabiliser 0.2/0.4°/s) and every
  device additionally lags in `AeroSurfaceComponent` (`DeviceDefinition.TimeConstant`, `AeroSurfaceComponent.cs:344-349`).
  JSBSim's 737 has **no** actuators at all (only `aerosurface_scale` and `kinematic`, `JSB:aircraft/737/737.xml:188-448`),
  but JSBSim *can* model them (`FGActuator`: rate limit per direction, lag, hysteresis, deadband, bias, fail
  zero/hardover/stuck, `JSB:src/models/flight_control/FGActuator.h:61-111,145-150`).
- **Gaps:** rate limits do not depend on hydraulic pressure or hinge moment (blow-down exists only as the rudder
  pressure limiter schedule); no hysteresis/deadband/failure; rate limiting is duplicated per package.
- **Acceptance:** with an actuator block library (roadmap P1-1): step responses equal analytic rate/lag limits; with
  one hydraulic system failed, aileron/elevator rates drop to the published single-system rate (FCOM) and the roll
  performance test (`DynamicModesTests.RollModeTimeConstant`, `B737HandlingQualityTests.RollPerformance`) shows the degraded value.

---

## 3. Parity matrix

### 3.1 Executive, properties, I/O, scripting

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Executive with fixed model order | `FGFDMExec` | ✅ `AircraftEntity.Step` + `AircraftFlightModel` (doc 09 §2) | — | — |
| Per-model execution rate (rate groups) | `FGModel::SetRate` (`FGModel.h:101-104`), `FGFCSChannel` `execrate` (`FGFCSChannel.h:75-81`) | 🟡 2026-10-14 (A2): systems-graph channels run at their `execrate` with JSBSim's phase and dt, FlightGear rules in a 60 Hz group with `update-interval-secs`; scripts and FDM components still run at 240 Hz | L | ✅ `ExecRateGroupsRunAtTheirPeriod` (execrate 8 at 120 Hz: every 16 steps, dt = 1/15 s) |
| Property tree (named, typed values) | `FGPropertyManager` | ✅ `VariableBus` with integer handles, frozen after load (`WS:WingSim.Sdk/Variables/VariableBus.cs`) | — | — |
| Property units/ownership checks | partial (unit suffixes) | 🟡 unit conflict check on register; no owner check on write | L | Debug build throws on a write by a non-owner (unit test) |
| Child FDMs (mated vehicles, e.g. tanker + receiver, carrier) | `FGFDMExec` child FDMs, `FGMassBalance.cpp:163-197` | 🔴 | L | — |
| Event scripts (conditions, set, notify, ramps) | `FGScript` (`JSB:scripts/*.xml`) | ✅ 2026-10-14: `Simulation/Scenarios/ScenarioRunner`, `wingsim.scenario/1` (rising-edge conditions, delays, repeats, set/ramp/random failure/repair, CSV trace, expectations) on the fixed step; weather actions (gust, METAR), the in-game Scenarios menu and "save as scenario" (FECHA 3.2), JSBSim scripts converted by `fgimport script` (FECHA 3.3); no notify (the record trace instead) | M | ✅ `ScenarioRunnerTests.ScenarioAndCSharpTestGiveTheSameTrace`: `data/scenarios/b737-max8-v1-cut.scenario.json` (engine 1 CUTOFF at 120 KIAS) and the equivalent C# test, 901 samples × 11 columns and the final rigid-body state bit-identical; `JsbsimScriptConverterTests`: the same cut written as a JSBSim script for JSBSim's 737 (runs in JSBSim 1.3.2), converted, flies bit for bit like it |
| Failure injection | via properties + `FGActuator` fail modes | 🟡 2026-10-14: failures are component state on the bus (`failures.*`, catalogue `failures.json`), engine flame-out/seizure/fire/partial loss for every engine kind, the 737 fire protection script, actuator/sensor/switchable failure modes in `Sdk/Control`, `FailureScheduler` (now, time, condition, random window, MTBF) and the pause menu's instructor page; hydraulic and electrical failures wait for those systems (A2/A3) | H | engine: `B737EngineTests` (seizure, flame-out and relight, power loss, fire and bottles); blocks: `SensorFailureModes`, `ActuatorFloatingSlowAndOscillatingFailures`; scheduler: `ScheduledFailureFiresOnRisingEdgeOnce`, `RandomFailuresAreRepeatable` |
| Data output (CSV, socket, FlightGear net) | `FGOutputFile/TextFile/Socket/FG` | 🟡 `--trace` one-line trace (`WS:WingSim.Game/FlightTrace.cs`) | L | CSV recorder of selected bus variables at a set rate, used by tests |
| Record/replay | — (FlightGear does it) | 🔴 | M | deterministic replay reproduces a 5-min flight bit-identically |
| Input sockets | `FGInputSocket`, `FGUDPInputSocket` | ➖ | — | — |

### 3.2 Equations of motion: `FGPropagate`, `FGInertial`, `FGAccelerations`

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| 6-DOF on rotating, oblate Earth | `FGPropagate` (ECI/ECEF, quaternion) | ✅ RK4 in rotating ECEF (`RigidBodyIntegrator.cs`) | — | — |
| Selectable integrators (Euler, trapezoidal, AB2–5, Buss, local linearisation) | `FGPropagate.h:156-157` | 🟡 RK4 only (sufficient; see doc 06 §7 "do not adopt") | L | — |
| Gravity: spherical or WGS-84 J2 | `FGInertial.h:157-160` | ✅ J2 of NIMA TR8350.2 (`WS:WingSim.Core/Geodesy/Wgs84.cs`) | — | NASA EOM check cases below ✅ |
| Coriolis, centrifugal | ✅ | ✅ | — | — |
| Gyroscopic coupling of spinning parts | propellers/rotors | ✅ all components (§2.4) | — | — |
| Ground contact friction by Lagrange multipliers (true static friction) | `FGAccelerations` (`FGAccelerations.h:43,362`) | ✅ different method: tyre relaxation + bristle stiction (`TyreModel.cs:98-104`, `ContactPointsComponent.cs:95-113`) | — | parked on a 2 % slope with parking brake: drift < 1 mm in 10 min |
| Hold-down (aircraft fixed to the ground) | `FGAccelerations.h:314-318` | 🔴 | M | engine run-up with hold-down: zero motion, thrust readout = static thrust table |
| CG shift moves the reference point (no visual jump) | `FGMassBalance.cpp:218` (`NudgeBodyLocation`) | 🔴 state is the CG; payload edits on the ground move the model | L | payload edit on the ground: nose-gear contact point moves < 1 mm |
| Moving ground (ships, carriers) | terrain velocity in `FGAccelerations` | 🔴 `GroundSample` has no velocity | L | — |
| NASA TM-2015-218675 EOM check cases | `JSB:check_cases/NASA_EOM_2015` | ✅ cases 1–3 (`NasaEomCheckCaseTests`, 2026-10-14): every variable of 301 samples × 17 inside the envelope of the published simulations ± floor (0 outside; worst 0.065 of a floor, case 3 yaw); case 2 rotational energy and angular momentum drift 3e-14; plus `EnergyAuditTests` (balance to 8e-12) | H (correctness guard) | case 6 (sphere with drag, atmosphere coupling) next, P1 |

### 3.3 `FGAuxiliary` (derived flight conditions)

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| TAS, Mach, q̄, α, β | ✅ | ✅ `PublishAirData` (`AircraftFlightModel.cs:272-315`) | — | — |
| CAS | ✅ `GetVcalibratedKTS` | ✅ `airdata.ias_kt` (CAS, no instrument error) from `AirDataRelations.CalibratedAirspeed`, shared with the trim | — | `AirDataTests` |
| EAS | `GetVequivalentKTS` (`FGAuxiliary.h:166-168`) | ✅ `airdata.eas_kt` (added 2026-10-13) | M | `AirDataTests`: EAS = TAS·√σ |
| TAT, total pressure | `GetTAT_C`, `GetTotalPressure` | ✅ TAT (`airdata.tat_c`, recovery 1; the probe with its recovery and lag: `sensor.tat_probe`), free-stream total pressure `airdata.total_pressure_pa` | L | `Sensors/AirDataCalibrationTests.TatRecoveryFactor` |
| α̇, β̇ | `Getadot/Getbdot` (`:209-210`) | ✅ `airdata.alpha_dot_dps`, `beta_dot_dps` (backward difference over the step) | M | `AirDataTests`: α̇ > 0 in a pull |
| Flight-path angle γ, ground track | `GetGamma`, `GetGroundTrack` | ✅ `motion.flight_path_deg`, `motion.track_deg` | M | `AirDataTests`: γ = atan(VS/GS) |
| Load factors Nx, Ny, Nz at CG; Nlf | `GetNcg`, `GetNlf` | ✅ `motion.nx`, `motion.ny`, `motion.load_factor` | M | to add: Ny ≈ 0 in a coordinated turn; Nx = (T−D)/W in level acceleration |
| Accelerations at the pilot's station | `GetPilotAccel`, `GetNpilot` (`:191-196`) | ✅ `motion.pilot.nx/ny/load_factor` at the package's `cameras.cockpitEye` (f + ω̇×r + ω×(ω×r)) | H (motion cueing, buffet, GPWS later) | `AirDataTests`; to add: 2 g pull checked against q̇·x analytically |
| Aerodynamic body rates incl. turbulence | `GetAeroPQR` | ✅ `LoadContext.AngularRateBody` (ω − ω_gust) | — | — |
| Euler angle rates | `GetEulerRates` | 🔴 | L | — |
| h/b (ground-effect height ratios) | `GetHOverBCG/BMAC` | ✅ internal to `AeroSurfaceComponent` (not published) | L | — |
| Reynolds number | `GetReynoldsNumber` | 🔴 (polars are Re-independent) | L | — |
| Pitot-static system with position error, blocked pitot | via systems | ✅ 2026-10-16 (research 14 A4): `sensor.pitot_static` (position error by C_L, α, M², β, configuration; drain; Poiseuille lines; blockages) and the packages' ADRs (`Sdk/Avionics/AirDataComputer`) | M | `Sensors/PitotStaticTests` (drained and sealed pitot, blocked static), `AirDataCalibrationTests` (residual error within CS 25.1323/1325, RVSM ASE) |

### 3.4 `FGAtmosphere`, `FGStandardAtmosphere`

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| US-1976 to 86 km | `FGStandardAtmosphere` | ✅ `StandardAtmosphere`, `AtmosphereTests` | — | — |
| ISA deviation, gradient, sea-level pressure (QNH) | `SetTemperatureBias`, gradient (`FGStandardAtmosphere.h:142-183`) | ✅ plus arbitrary soundings (`AtmosphereColumn`) | — | — |
| Humidity (dew point, RH, vapour pressure), virtual temperature | `SetDewPoint`, `SetVaporPressure` (`:252-260`) | ✅ `Humidity`, used by thrust (corrected N1) and density | — | — |
| Density altitude, pressure altitude | ✅ | ✅ | — | — |
| MSIS upper atmosphere, Mars | `FGMSIS`, `FGMars` | ➖ | — | — |
| Atmosphere varying in space and time (a 4D weather field: GFS/ECMWF, METAR/TAF analysis) | 🔴 one column for the whole simulation (FlightGear feeds it from its own weather system) | ✅ 2026-10-14 (B1): `WeatherField` + per-aircraft `FieldColumnCache` (0.5 µs per step, no allocation), own GRIB2/CCSDS decoder, METAR optimal interpolation, TAF timeline | — | `IgraValidationTests` (GFS f000 against radiosondes, 850–300 hPa: T and vector-wind RMS), `GradientCacheIsContinuousAcross1000Km` |
| Geopotential with latitude-dependent gravity | fixed radius (`FGStandardAtmosphere.h:319`, `GeopotentialAltitude`) | ✅ for the field (`Atmosphere/Geopotential`, Somigliana + effective radius); the scenario columns keep the US-1976 radius, as JSBSim | — | model isobars placed within RMS 1.4 m of the model's own heights (`ColumnReproducesTheModelIsobars`) |
| Height above MSL = above the geoid | above the ellipsoid (`FGPropagate::GetAltitudeASL`) | ✅ (A0: EGM2008 through `IGroundProvider.GeoidUndulation`) | — | `AltitudeMslUsesTheGeoid` |
| Runtime overrides of temperature/pressure profile by property (`SetTemperature(t, h)`, graded delta) | ✅ | ✅ by other means (`AtmosphereModel` front end, scenario soundings, `AtmosphereColumn` levels) | — | — |

### 3.5 `FGWinds`

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Steady wind NED, layered | ✅ | ✅ `WindProfile` layers + boundary layer (log/power law, Ekman turning) | — | — |
| Horizontal wind gradients, wind and temperature changing along the route | 🔴 (one wind vector/profile) | ✅ 2026-10-14 (B1): the field's wind at each aircraft's position with its horizontal and time gradients; the vertical wind of the model (GFS DZDT, ECMWF ω) | — | `IgraValidationTests`, continuity test |
| Turbulence models | `ttStandard, ttCulp, ttMilspec, ttTustin` (`FGWinds.h:65-67,183`) | ✅ Dryden (MIL-F-8785C/MIL-HDBK-1797) with **exact** discretisation (`DrydenTurbulence.cs:7-33`), linear + rotational | — | — |
| Probability-of-exceedance intensities vs altitude | ✅ (Milspec tables) | ✅ `TurbulenceIntensity` | — | — |
| One-minus-cosine gust (time profile, frames) | `OneMinusCosineGust` (`FGWinds.h:276-305`) | ✅ `CosineGustEvent`, plus spatial `SpatialCosineGust` (`DiscreteGusts.cs`) | — | — |
| Up/downburst | `UpDownBurst` (`FGWinds.h:310-320`) | ✅ Oseguera–Bowles microburst + F-factor estimator | — | — |
| Cloud, convective, clear-air, mechanical turbulence | 🔴 | ✅ `CloudTurbulence`, EDR by genus | — | — |
| Turbulence varying along the airframe (tail meets the gust later) | 🔴 | 🔴 (single sample at the CG; `IWindField` prepared) | M | `SpatialCosineGust` produces the Δx/V delay between wing and tail strips; pitch response matches a 2-point gust analysis |
| Orographic waves, rotors, thermals | 🔴 (thermals only via up/downburst) | 🔴 (backlog 08 §2) | M | lee-wave vertical speed from a terrain + stability profile vs a published case |
| Gust/microburst control in the menu | ➖ | 🟡 not exposed (backlog 08 §3) | M | menu item; same snapshot as tests |

### 3.6 `FGAerodynamics`

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Force/moment build-up from coefficient functions and tables | `<axis>` + `<function>` (`JSB:aircraft/737/737.xml:450-842`) | ✅ different method: strip theory (`AeroSurfaceComponent`, `AirfoilModel`), bodies (`AeroBodyComponent`); derivatives emerge and are validated (`StabilityDerivativeTests`, `PitchResponseTests` vs the JSBSim 737) | — | — |
| Axis systems (wind, body, stability, axial-normal) | `eAxisType` (`FGAerodynamics.h:253`) | ➖ strips produce body-axis loads directly | — | — |
| A coefficient/table component for increments (gear drag, ice, calibration ΔC) | functions everywhere | 🔴 no `aero.coefficients` component; no 2D/3D tables (`Core/Mathematics/LookupTable1D` only) | M | `aero.coefficients` with `Table1D/2D/3D` from JSON; gear-down ΔCD reproduces a published increment |
| Stall hysteresis | `alphahystmax/min` (`FGAerodynamics.h:273`) | ✅ Goman–Khrabrov separation state with reattachment hysteresis (`AirfoilModel.cs:69,118`) | — | — |
| Aerodynamic reference point shift | `AeroRPShift` | ➖ strips act at their own positions | — | — |
| Ground effect | via functions (`kCLge`, `kCDge`) | ✅ Wieselsberger + image vortex at the tail | — | — |
| Downwash lag (Cmα̇) | via `Cmadot` | ✅ transport lag | — | — |
| Compressibility, buffet onset | via tables | 🟡 Mach on polars and C_Lmax(M); buffet onset margin (1.3 g) not validated (backlog 08 §2) | H | 1.3 g buffet margin at FL350–FL410 vs the 737 MAX buffet boundary chart within 1 000 ft |
| Hinge moments / control forces from aerodynamics | via functions | 🔴 (column feel is a script schedule) | M | rudder blow-down angle vs speed from hinge moment and limiter pressure |
| Icing, rain effects on aero | via functions | 🔴 | M | ice accretion increment within published ranges (FAA icing data) |
| Aeroelastic coupling (twist → α) | ➖ | 🔴 load → bending ✅, twist feedback missing (backlog 08 §2) | M | aileron effectiveness reversal speed trend; wing twist under load vs published |

### 3.7 `FGPropulsion`, `FGTank`, fuel system

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Tanks with capacity, unusable fuel, priority | `FGTank` (`FGTank.h:292-316`) | ✅ `MassModel` tanks (`flight_model.json` `mass.tanks`) | — | — |
| Feed per engine, pumps, crossfeed, suction feed | partial (feed lists) | ✅ better: pumps, crossfeed valve, suction feed, `engines.N.fuel_feed` | — | `FuelSystemTests` |
| Fuel starvation → flame-out | `ConsumeFuel` | ✅ | — | — |
| CG and inertia move with fuel | ✅ | ✅ point-mass tanks; a lateral imbalance rolls the aircraft through the lift's moment about the displaced CG | — | `FuelImbalanceTests` (453 kg: wheel 0.0192 vs analytic 0.0190, linear to 906 kg) |
| Manufacturer's fill order, imbalance limits and alerts | ➖ (scripts) | ✅ per package: `mass.fillOrder`, `mass.imbalance` (`LoadSheet`), `fuel.imbalance.<pair>.*`; 737 IMBAL/LOW, A320 imbalance and MODE SEL FAULT in package scripts | — | `LoadSheetTests`, `FuelImbalanceTests`, `A320FuelSystemTests` |
| Tank shape inertia (radius), standpipe, drain location | `FGTank` | 🔴 | L | — |
| Fuel temperature, density vs temperature, freezing | `FGTank` temperature (`:277-336`) | 🔴 | M | fuel temperature after 6 h at FL370 vs published cooling rates; density used for kg/l |
| Transfer, refuel, dump | `Transfer`, `DoRefuel`, `DumpFuel` (`FGPropulsion.h:165-167`) | 🟡 tank-to-tank transfer by package scripts writing `fuel.<tank>.kg` (A320 outer-to-inner at 750 kg, `scripts/FuelSystem.cs`); the instructor refuels per tank (pause menu); no dump, no boom transfer | M (737: no dump; refuel for tankers) | KC-135 boom transfer rate vs published; centre-tank scavenge |
| Fuel freeze (infinite fuel) | `FuelFreeze` | 🔴 | L | — |
| Engine-driven loads (generators, hydraulic pumps, bleed) | partial (`BleedDemand`) | 🔴 | M | bleed on/off changes EGT and N1 limit by published increments |

### 3.8 Engines and thrusters

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Turbofan N1/N2 dynamics | `FGTurbine` (`FGTurbine.cpp:215-217`) | ✅ (§2.5) | — | — |
| Thrust vs Mach/altitude tables (idle, mil, aug) | `IdleThrust`/`MilThrust` tables (`JSB:engine/CFM56.xml`) | ✅ corrected-parameter law, EEC flat rating, TO/CLB/CON/GA, assumed temperature, derate; Airbus lever detents (CL, FLX/MCT, TOGA) | — | `TurbofanRatingTests`, take-off matrix, `A320EngineTests` |
| Fuel flow | TSFC × thrust | ✅ TSFC model with a part-power slope (`tsfcThrustSlope`, fitted to the ICAO EEDB LTO points); cruise FF validated in `ClimbCruiseDescentTests` and `A320ClimbCruiseDescentTests` (A320 specific-range guarantees) | — | `A320EngineTests.IcaoLtoFuelFlow` (4 LTO points ±2 %) |
| EGT | cosmetic formula | ✅ first-order with light-off peak and limits | — | — |
| Starter, ignition, cut-off, start phases | `tpStart`, `Starter`, `Cutoff` (`FGTurbine.h:182,277-278`) | ✅ start switch GND/OFF/CONT/FLT, igniters, start lever | — | `B737StartAndWarningTests` |
| Windmilling and relight | `tpOff` windmill (`FGTurbine.cpp:182-183`) | ✅ windmill N1/N2 vs Mach, drag, relight envelope | — | — |
| Thrust reverser | reverser angle (`FGThruster.h:62-100`) | ✅ translating sleeve, transit time, reverse N1, efficiency | — | `ReverseThrustCreditMatchesBoeingAdvisoryData` |
| Bleed extraction | `BleedDemand` (`FGTurbine.cpp:230,357`) | 🔴 | M | as above |
| EPR, oil pressure/temperature | `EPR`, `OilPressure_psi`, `OilTemp_degK` | 🔴 | L (LEAP shows N1; oil for EICAS) | oil pressure/temperature vs N2 within FCOM normal bands |
| Compressor stall, seize, fire, overtemp flags | `Stalled`, `Seized`, `Fire`, `Overtemp` (`FGTurbine.h:271-274`) | 🔴 (EGT exceedance flag only) | H (failures) | seized engine: N1 → 0, drag of a locked fan; fire: warning + extinguisher logic |
| Water injection, afterburner | `Injection`, `Augmentation` | 🔴 (`propulsion.turbojet` listed in docs, not implemented) | L | — |
| Turboprop | `FGTurboProp` | ✅ `TurboshaftComponent` (T56, Brayton calibrated, NTS, autofeather) | — | `TurboshaftTests` |
| Piston engine | `FGPiston` | ✅ `PistonComponent` (R-4360: MAP, 2-speed blower, turbo, mixture, carb heat, magnetos) | — | `PistonEngineTests` |
| Propeller (fixed, constant speed, feather, reverse) | `FGPropeller` | ✅ BEMT map, governor, beta, reverse, feather, slipstream, P-factor | — | `PropellerTests` |
| Rotor (helicopter), transmission | `FGRotor`, `FGTransmission` | 🔴 | L | — |
| Rocket, nozzle, electric, brushless DC | `FGRocket`, `FGNozzle`, `FGElectric`, `FGBrushLessDCMotor` | ➖ | — | — |
| Inlet momentum drag / nacelle side force in sideslip | 🔴 | 🟡 nacelle body normal force (`aero.body`); inlet ram drag direction 🔴 | L | — |

### 3.9 `FGGroundReactions`, `FGLGear`, `FGSurface`

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Spring–damper strut (linear/square damping, rebound) | `FGLGear` (`FGLGear.h:162-170,224`) | ✅ better: polytropic gas spring, orifice + metering pin, rebound damping (`LandingGearComponent`) | — | `B737GearTests`, nose-gear drop tests |
| Steering: steerable, fixed, castering | `SteerType {stSteer, stFixed, stCaster}` (`FGLGear.h:218`) | 🟡 tiller + pedal steering with rate limit ✅; castering 🔴 | L (737) / M (GA, tailwheels) | castering tailwheel aligns with the track within the relaxation length |
| Brake groups | `BrakeGroup` (`:216`) | ✅ per strut brake variables, parking brake | — | — |
| Brakes: torque, heat, fuse plugs, anti-skid, autobrake | 🔴 (friction coefficient only) | ✅ `BrakeModel` (heat sink, fuse plug → tyre damage), `AntiSkid`, autobrake script | — | `B737GearTests`, `LandingDistanceTests` |
| Tyre friction and slip | Pacejka factors (`FGLGear.h:340`), relaxation velocities | ✅ better: combined-slip model, relaxation lengths, hydroplaning, RWYCC μ (`TyreModel`, `SurfaceFriction`) | — | `ContaminatedRunway*` tests |
| Retractable gear, gear drag | ✅ | ✅ retraction torque, drag area | — | — |
| WOW, landing report, crash detection | `ReportType`, `ctSTRUCTURE` contacts | ✅ `ContactPointsComponent` (strikes, hard landing 25.473/25.723, crash) | — | — |
| Surface properties: friction factors, bumpiness, solid/liquid | `FGSurface` (`FGSurface.h:74-98`) | ✅ `SurfaceType`, runway roughness (World), RCAM contaminants; water as `SurfaceType.Water` | — | — |
| Hydrodynamics (floats, hulls) | `JSB:systems/hydrodynamics*.xml` | 🔴 | L | — |

### 3.10 `FGMassBalance`

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Empty mass, CG, inertia tensor | ✅ | ✅ `MassModel` | — | — |
| Point masses (payload stations) | ✅ | ✅ `payload` stations, edited from the load sheet | — | — |
| Point-mass shapes (tube, cylinder, sphere, ball) for own inertia | `FGMassBalance.h:64-99`, `.cpp:285-304` | 🔴 point masses only | L | — |
| CG in %MAC published | via properties | ✅ `mass.cg_pct_mac` (737 and A320 declare `mass.mac`; `performance.json` uses the same MAC) | — | `LoadSheetTests.DefaultLoadIsLegalAndConsistent` (bus = load sheet = take-off page) |
| Weight limits and approved CG envelope | ➖ | ✅ `mass.limits`, `mass.cgEnvelope` (737 and A320; the envelopes are [est] until the AFM/WBM figures), checked on the load sheet | — | `LoadSheetTests` |
| Gas mass (buoyancy) | `GasMass` | ➖ | — | — |

### 3.11 `FGFCS` and control components

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Channels of blocks defined in data | `FGFCS`, `FGFCSChannel` | ✅ 2026-10-14 (A2): `WingSim.Systems` runs a package's `systems/*.json` (imported from JSBSim `<system>`/`<flight_control>` files and FlightGear property rules by `tools/fgimport`) on the bus, every FGFCS component, JSBSim's discretisation and IC passes; the A320's 2 549 components import whole. The 737 FCS stays a script | H | ✅ `A320ImportValidationTests`: hydraulic, electrical and CFM FADEC traces of JSBSim 1.3.2 running the A320's XML replayed bit for bit; the whole JSBSim part (2 394 outputs) bit for bit over 300 s |
| Actuator (rate limit ±, lag, hysteresis, deadband, bias, failures) | `FGActuator` | 🟡 `Sdk/Control/Actuator` has them all, with failures zero/hardover/stuck/floating/slow/oscillating read from the bus (A1); the package scripts still rate-limit by hand | H | analytic step/ramp responses; failure modes (`ControlBlockTests`) |
| Kinematic (detents with transit times) | `FGKinemat` | 🟡 script (`FlapRateAt`, segment times) | M | flap 0→40 transit = 37 s (FCOM) through the block |
| Filters: lag, lead-lag, washout, 2nd order, integrator | `FGFilter` (`FGFilter.h:235`) | 🟡 ad hoc (`MathUtil.FirstOrderLag`, yaw-damper washout in script) | M | Bode magnitude/phase at 3 frequencies vs analytic, any dt |
| PID with anti-windup trigger | `FGPID` (`FGPID.h:67-149`) | 🟡 the systems graph has `FGPID` (rect/trap/ab2/ab3, trigger, pvdot, standard form) and FlightGear's `pid-controller`/`pi-simple-controller` (A2); `Sdk/Control/Pid` (derivative on the measurement) for scripts; no autopilot uses them yet | H (autopilot) | step response overshoot/settling vs analytic second-order plant |
| Switch, summer, gain, scheduled gain, aerosurface scale, deadband, distributor, angles, waypoint | `FGSwitch`, `FGSummer`, `FGGain`, `FGDeadBand`, `FGDistributor`, `FGAngles`, `FGWaypoint` | ✅ 2026-10-14 in the systems graph (A2; waypoints in Vincenty instead of GeographicLib, < 1 mm); scripts still inline C# | M | ✅ `SystemGraphTests` |
| Sensors: lag, noise, drift, quantisation, bias, delay; accelerometer, gyro, magnetometer | `FGSensor` (`FGSensor.h:63-88`), `FGAccelerometer`, `FGGyro`, `FGMagnetometer` | ✅ `Sdk/Control/Sensor` (lag, delay, noise, drift, quantisation, failure modes and ARINC 429 validity); the FDM's sensor components (research 14 A4): the IRU's accelerometers and gyros at their position (f + ω̇×r + ω×(ω×r), `SensorFrame.SpecificForceAt`), `sensor.magnetometer` (hard and soft iron), AoA vanes, TAT, radio altimeter | M | `ControlBlockTests` (noise statistics), `Sensors/InertialTests`, `CompassTests` |
| Yaw damper | `737.xml` "Yaw Damper" scheduled gain | ✅ script (washout, authority by flap) | — | `B737HandlingQualityTests.DutchRoll` |
| Rudder pressure limiter | 🔴 | ✅ script (blow-down ∝ 1/q) | — | — |
| Column feel, EFS | 🔴 | ✅ script | — | `B737ColumnFeelTests` |
| Autopilot (attitude, heading, altitude, VS, LNAV/VNAV), autothrottle | `JSB:systems/Autopilot.xml`, `GNCUtilities.xml` | 🔴 | H | MCP modes hold altitude ±20 ft, heading ±1°, speed ±2 kt in light turbulence; capture without overshoot > published |
| 737-specific laws: STS (speed trim), Mach trim, MCAS, auto-slat | ➖ | 🔴 (backlog 08 §2) | H | STS trim rate vs speed per FCOM; MCAS activation α and authority per the post-2020 design (FAA summary) |

### 3.12 Aircraft systems (JSBSim `systems/` and `<system>` blocks)

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Hydraulic systems A/B/standby (pressure, pumps, consumers) | by user systems | 🟡 the A320's JSBSim hydraulic, electrical, pneumatic, air-conditioning, fuel, APU, ignition and FADEC logic is imported (A2, `data/aircraft/a320-214/systems`); its coupling to the physics and the Nasal parts are the A3's; nothing for the 737 | H | loss of A: published affected surfaces/rates; manual reversion forces |
| Electrical (buses, generators, battery, APU) | by user systems | 🔴 | H (cockpit, lights, starts) | battery-only endurance; bus shedding per FCOM |
| Pneumatics/bleed, packs, pressurisation | by user systems | 🔴 | M | cabin altitude schedule vs aircraft altitude per FCOM |
| APU (start air, generator) | — | 🔴 (`starterAirVar` hook exists) | M | APU start time and bleed for engine start |
| Anti-ice (engine/wing) | — | 🟡 engine anti-ice selects approach idle only | M | anti-ice bleed changes N1/EGT by published increments |
| Gear sequencing, doors, autobrake, speedbrake auto, warnings | `gear.xml`, `speedbrakes.xml` | ✅ scripts (`LandingGear.cs`, `AutoBrake.cs`, `FlightControls.cs`, `StallWarning.cs`, `TakeoffConfigWarning.cs`) | — | `B737GearTests`, `B737SpeedbrakeTests` |
| Nose-wheel steering system | `NWS.xml` | ✅ gear component (tiller/pedals) | — | `GroundOperationsTests` |
| Navigation sensors (GPS, IMU, baro) | `SensorGps.xml`, `SensorImu.xml`, `SensorBaro.xml` | 🟡 IMU ✅ (strapdown IRU with navigation-grade errors and baro-inertial vertical loop), baro ✅ (static ports, ADR); GPS 🔴 (research 14 A4 §6.3) | M | `InertialTests` (Schuler, drift percentile), `AirDataCalibrationTests` |
| Catapult, holdback, arrestor hook, tail-wheel lock | `catapult.xml`, `holdback.xml`, `hook.xml`, `tail_wheel_lock.xml` | 🔴 | L (E-2D carrier ops) | catapult end speed vs published for the E-2D |
| Refuelling | `refuel.xml` | 🔴 (KC-135 boom is animation only) | L | — |

### 3.13 `FGExternalReactions`, `FGBuoyantForces`

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| External forces/moments with location, direction and frame (body, local, wind, inertial) | `FGExternalReactions`, `FGExternalForce` | 🔴 no generic component | M (pushback tug, tow, catapult, boom contact) | `external.force` component: a pushback tug at the nose gear moves the 737 at published tow speeds with steering |
| Gas cells, ballonets, heat transfer | `FGBuoyantForces`, `FGGasCell` | 🔴 (`buoyancy.envelope` listed in docs only) | L | — |
| Airship added mass | `airship_added_mass.xml` | 🔴 | L | — |

### 3.14 Initialisation, trim, linearisation

| Capability | JSBSim | WingSim | Imp. | Acceptance test |
|---|---|---|---|---|
| Initial conditions (speed as TAS/CAS/EAS/Mach, altitude MSL/AGL, γ, heading, on ground) | `FGInitialCondition` | 🟡 `PlaceInAir` (TAS/CAS/Mach, FPA, gross mass), `PlaceOnGround` (slope, settle); no EAS, no AGL start, no wind-relative heading | M | — |
| Longitudinal trim | `tLongitudinal` (`FGTrim.h:67-87`) | ✅ Newton on full model, stabiliser or elevator (`TrimSolver`) | — | `TrimSolverTests` |
| Full trim (β/φ, aileron, rudder): engine-out, crosswind | `tFull` | 🔴 | H | OEI trim at V2+10 with 5° bank: rudder/aileron within 1° of the flown `B737EngineOutTests` steady state |
| Steady turn and pull-up trim | `tTurn`, `tPullup` | 🔴 | M | 30° bank level turn trim matches `ManeuverTests` steady values |
| Ground trim | `tGround` | ✅ via physical settling (`PlaceOnGround`) | — | — |
| Simplex trim | `FGSimplexTrim` | ➖ Newton suffices | — | — |
| Linearisation (A, B, C, D) and modes | `FGLinearization` (`JSB:scripts/737_cruise_steady_turn_linearize.xml`) | 🔴 (derivatives via test-only `AeroProbe`; modes measured by time-domain tests) | M | short-period/phugoid/Dutch-roll eigenvalues from A agree with `DynamicModesTests` time-domain values within 5 % |

### 3.15 Validation assets

| Asset | JSBSim | WingSim | Imp. | Acceptance |
|---|---|---|---|---|
| NASA EOM check cases | `JSB:check_cases/NASA_EOM_2015` | ✅ cases 1–3 against the NESC data (§3.2) | H | §3.2 |
| Ground tests, piston take-off | `JSB:check_cases/ground_tests`, `piston_takeoff` | 🟡 own ground tests (`B737GroundTests`, `GroundOperationsTests`) | M | port the piston take-off as a cross-check for `PistonComponent` |
| Unit regression of blocks, turbine, gusts, gear steering, hold-down, unusable fuel, tank inertia | `JSB:tests/Test*.py` (e.g. `TestActuator`, `TestTurbine`, `TestCosineGust`, `TestLGearSteer`, `TestHoldDown`, `TestUnusableFuel`, `TestFuelTanksInertia`) | 🟡 equivalents exist for what WingSim models | M | mirror each JSBSim test for each WingSim capability added |
| Cross-check against the JSBSim 737 | `JSB:aircraft/737/737.xml`, `scripts/737_*.xml` | ✅ one protocol (`PitchResponseTests.ColumnReleaseMatchesTheJsbSim737`) | M | add rudder kick (`rudder_kick_init.xml`) and steady turn as comparison protocols |

---

## 4. Where WingSim already exceeds JSBSim (keep)

Strip aerodynamics with Goman–Khrabrov stall, lifting-line antisymmetric correction, downwash lag and image-vortex
ground effect; modal flexible wing loaded by the strips; RK4 at 240 Hz; oleo with metering pin; tyre relaxation and
combined slip with RWYCC/hydroplaning; brakes with heat and fuse plugs; EEC flat rating with assumed temperature and
derate; full start/windmill/relight state machine; BEMT propeller with azimuthal P-factor and slipstream; Dryden with
exact discretisation; cloud/CAT/mechanical turbulence; microburst with F-factor; sounding atmosphere with humidity;
take-off performance calculator consistent with the simulation; validation against Boeing APD/AFM data.

---

## 5. Prioritised roadmap

Priorities: **P0** blocks realism a pilot notices now or protects correctness; **P1** next physics/systems phase;
**P2** depth; **P3** other aircraft/niche. Each item names its acceptance test (§2–§3).

### P0

1. **Per-engine controls in the game** (§2.1): per-lever bindings/axes, engine select, start levers, reversers per
   engine. Test: `InputBindingsTests` + headless input test advancing lever 2 only.
2. **Asymmetric-thrust free response test** (§2.1 b) and **engine cut → windmill** OEI test (§2.2).
3. ~~**NASA EOM check cases 1–3** in `WingSim.Physics` tests (§3.2).~~ Done 2026-10-14 (research 14 A0).
4. **`AirData` (FGAuxiliary) completion**: EAS, α̇, β̇, γ, Nx/Ny/Nz, pilot-station acceleration, one CAS function
   (§3.3; doc 09 step B1).
5. **Control-block library** (`Sdk/Control`: actuator with hysteresis/deadband/failures, kinematic, filters, PID,
   switch, gain, sensor) with analytic tests (§3.11; doc 09 F1).

### P1

6. **Hydraulic system A/B/standby** driving actuator availability and rates (§3.12, §2.6).
7. **Autopilot + autothrottle** (MCP basic modes) on the PID/filter blocks (§3.11).
8. **Full trim** (engine-out, crosswind) and **turn trim**; **linearisation** with eigenvalue test (§3.14).
9. **737 automatic trims**: STS, Mach trim, MCAS (post-2020 logic), with FCOM-based tests (§3.11).
10. **Failure injection** (menu + scenario): engine cut/fire/seize, hydraulic loss, actuator jam (§3.1, §3.8).
11. **Electrical system** with generators/APU/battery (§3.12).
12. **Bleed extraction and anti-ice loads** on the turbofan (§3.7, §3.8).

### P2

13. **Event scenario scripts** (JSON) for headless runs and training scenarios (§3.1).
14. **`aero.coefficients` component and Table2D/3D** for calibrated increments (gear, ice) (§3.6).
15. **Buffet-onset margin** validation at altitude (§3.6).
16. **Fuel temperature/density, transfer, refuel** (§3.7); **CG %MAC** published (§3.10).
17. **Per-strip turbulence and spatial gusts** (§3.5); **pitot-static errors** (§3.3: done 2026-10-16, research 14 A4).
18. **Hold-down** and **CG nudge** (§3.2); rate groups (§3.1).
19. **External forces** (pushback, tow) (§3.13).

### P3

20. Castering wheels, catapult/holdback/hook (E-2D), hydrodynamics, rotor, afterburning turbojet, buoyancy,
    record/replay, CSV/socket output.

### Top 15 gaps (one line each)

| # | Gap | Priority | Test that closes it |
|---|---|---|---|
| 1 | ~~Throttles move together; no per-engine input, start levers or failures in the game~~ done 2026-10-14 (A1) | done | `InputBindingsTests` + `HeadlessKeyboardRunAdvancesLeverTwoOnly` |
| 2 | ~~No control-block library~~: `Sdk/Control` added 2026-10-13 (`ControlBlockTests`); data-defined systems added 2026-10-14 (A2: `WingSim.Systems`, the A320's JSBSim systems bit for bit); still open: the 737 scripts use the blocks (F2) | P0 → mostly done | A320 traces (`A320ImportValidationTests`) |
| 3 | No hydraulic system; actuator rates independent of hydraulic state | P1 | loss of system A: FCOM rates and roll performance |
| 4 | No autopilot/autothrottle | P1 | MCP holds within ±20 ft / ±1° / ±2 kt |
| 5 | Failure injection: engine cut/fire/seize/partial loss, actuator and sensor modes, scheduler and instructor page done 2026-10-14 (A1); hydraulic and electrical losses wait for those systems | P1 → partly done | scenario failures with FCOM-based outcomes |
| 6 | ~~Air data incomplete (EAS, α̇/β̇, γ, Nx/Ny, pilot-station acceleration)~~ added 2026-10-13 | done | `AirDataTests` |
| 7 | ~~No NASA EOM check cases for the kernel~~ cases 1–3 added 2026-10-14 | done | `NasaEomCheckCaseTests` |
| 8 | Trim is longitudinal only; no linearisation | P1 | OEI full trim vs flown steady state; eigenvalues vs time-domain |
| 9 | No STS / Mach trim / MCAS | P1 | FCOM trim-rate schedules; MCAS activation |
| 10 | No electrical system / APU | P1 | battery endurance, bus shedding |
| 11 | No bleed/anti-ice/generator loads on the engines | P1 | published N1/EGT increments |
| 12 | ~~No event-script scenarios~~ done 2026-10-14 (A1) | done | `ScenarioAndCSharpTestGiveTheSameTrace` |
| 13 | No coefficient-table component; 2D/3D tables exist since 2026-10-14 (`Core/Mathematics/LookupTable2D`, `LookupTableNd`, JSBSim's interpolation) | P2 | gear-down ΔCD increment |
| 14 | Buffet-onset (1.3 g) margin not validated | P2 | 737 buffet boundary within 1 000 ft |
| 15 | Fuel temperature/density, transfer/refuel; CG %MAC not published | P2 | fuel cooling at FL370; load-sheet %MAC |
