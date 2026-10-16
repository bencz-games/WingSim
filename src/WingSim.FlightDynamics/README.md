# WingSim.FlightDynamics — the flight dynamics model (FDM)

**This is where the flight physics is.** It turns a package's `flight_model.json` into force-producing components
and runs them every 240 Hz step. The folders follow JSBSim's model split: `Executive/` (`FGFDMExec`), `Atmosphere/`
(the `FGAtmosphere`/`FGWinds` coupling), `Auxiliary/` (`FGAuxiliary`), `Aerodynamics/` (`FGAerodynamics`),
`Propulsion/` (`FGPropulsion`), `GroundReactions/` (`FGGroundReactions`/`FGLGear`), `MassBalance/` (`FGMassBalance`,
`FGTank`), `Initialization/` (`FGTrim`), plus `Structures/` (a flexible wing JSBSim does not have), `Sensors/` (the physics of
measurement: JSBSim's `FGSensor` family grown into probes, vanes, inertial units, radio altimeter and receivers),
`Analysis/` and `Performance/`. The equations of motion themselves are in `WingSim.Physics` (`RigidBodyIntegrator`); the step order
is in `WingSim.Simulation/AircraftEntity.Step`. (Until 2026-10-13 this project was called `WingSim.Aircraft`.)

## One step, in this project

1. `Executive/FlightDynamicsModel.BeginStep`: `MassModel.SyncFromBus`; ground below the CG; NED frame;
   `AtmosphereCoupling.Sample` (atmosphere + `Environment/Weather/AircraftWindCoupling`: mean wind, Dryden turbulence,
   gust rates); `AirData` at the CG;
   each component's `PreStep` (engine spool/EEC/EGT/thrust, gear strut and tyre forces held over the step, surface
   lags, downwash lag, stall state).
2. `FlightDynamicsModel.ComputeLoads` × 4 RK stages: removes the wind from the CG velocity, subtracts the rotational
   gust from the body rates, and sums every component's `AddLoads` (body-axis force and moment about the CG).
3. `FlightDynamicsModel.EndStep`: fuel burn and leaks through the feed system (none while `FuelFrozen`, the instructor's fuel freeze), the `Sensors/SensorFrame` of the end-of-step truth
   (only with sensor components), component `PostStep` (bus outputs; the sensors measure the frame),
   `AirDataPublisher.Publish` (TAS, CAS, EAS, Mach, α, β, α̇, β̇, altitudes, attitude, rates, nx/ny/nz, pilot-station
   accelerations) and `AtmosphereCoupling.Publish` (TAT, wind at the aircraft, F-factor, runway condition).

## Main types

**Executive** (`Executive/`)

| Type | Role |
|---|---|
| `FlightDynamicsModel` | The executive (JSBSim `FGFDMExec` for one aircraft); implements `Physics.IForceModel`; applies the wind in `ComputeLoads`; `Reset` starts a new flight bit for bit (every component's `Reset`, the components' bus outputs back to their registered values, the wind coupling, the mass model's rebuild point; JSBSim `FGFDMExec::ResetToInitialConditions`). |
| `FlightComponent` | Base of every component: `Bind` → `PreStep` → `AddLoads` ×4 → `PostStep`; `AngularMomentumBody`, `FuelFlow`, `Repair`, `Reset` (every piece of dynamic state back to what `Bind` left: spools, lags, filters, strut and tyre state, beam modes, sensor biases and noise generators). |
| `StepContext`, `LoadContext` | Per-step constants (and, for the sensors, the `SensorFrame` and the `IRadioEnvironment`) (air, wind NED, CG, mass, inverse inertia, ground, TAS, `AirData`; `AltitudeMsl` = ellipsoidal height − `GeoidUndulation` from the ground, the height the air is sampled at) and the per-stage view (air velocity, aero body rates, `FromCg`, `AirVelocityAt`). |
| `ComponentRegistry` | `"type"` → factory. Seventeen built-in types: `aero.surface`, `aero.body`, `propulsion.turbofan`, `propulsion.propeller`, `propulsion.turboshaft`, `propulsion.piston`, `gear.strut`, `contact.points`, `structure.beam` and the sensors `sensor.pitot_static`, `sensor.aoa_vane`, `sensor.tat_probe`, `sensor.inertial_unit`, `sensor.radio_altimeter`, `sensor.standby_compass`, `sensor.magnetometer`, `sensor.nav_receiver`. |
| `FlightModelDocument` (+ `ReferenceGeometry`, `MassDefinition`, `MeanAerodynamicChordDefinition`, `PointMassDefinition`, `TankDefinition`, `WeightLimitsDefinition`, `CgEnvelopeDefinition`, `FuelImbalanceDefinition`) | The `flight_model.json` schema (source-generated `FlightModelJsonContext`); `mass.mac` (the load sheet's LEMAC and MAC) makes `MassModel` publish `mass.cg_pct_mac`; `mass.limits`, `cgEnvelope`, `fillOrder` and `imbalance` are the package's load sheet. |

**Atmosphere, air data, mass, initial conditions**

| Type | Folder | Role |
|---|---|---|
| `AtmosphereCoupling` | `Atmosphere/` | Atmosphere and wind at the CG once per step (`FGAtmosphere` + `FGWinds` coupling); publishes `weather.*`, including the precipitation at the aircraft for the sound and the icing (`weather.rain_rate_mmh`, `hail_rate_mmh`, `snow_rate_mmh`, `precip_fall_speed_mps`: under the precipitating cloud and inside it up to the precipitating layer's top). |
| `AirData` | `Auxiliary/` | Flight conditions at the CG (`FGAuxiliary`): TAS, Mach, q̄, CAS, EAS, α, β, TAT. |
| `AirDataPublisher` | `Auxiliary/` | Publishes `airdata.*` (incl. the static and pitot total pressures), `attitude.*`, `motion.*`, `position.*` after the step; `airdata.alpha_valid` (AoA valid above `AlphaValidMinimumCasKt`, 60 kt: the Airbus ADR threshold). |
| `MassModel`, `TankFeedDefinition` | `MassBalance/` | Mass, CG, inertia from empty mass + payload stations + tanks (point masses: a heavy wing moves the lateral CG and rolls the aircraft); fuel feed (pumps, crossfeed, suction, starvation); tank constants, ZFW and the imbalance of each declared pair against its limit on the bus; failures: tank leaks (`failures.fuel.<tank>.leak_kgps`) and, with `mass.pumpFailures`, the boost pumps (`failures.fuel.pump.<name>`). |
| `LoadSheet` (+ `LoadCondition`, `ImbalanceStatus`) | `MassBalance/` | The load and trim sheet of a `MassDefinition`: the manufacturer's fill order, balancing, the burn order for the landing mass, mass and CG (% MAC) of a load, the CG envelope, weight limits, imbalance limits, `DistributePayload` (a payload split fore and aft for a target CG: the load of a scenario that gives only mass and CG). Used by `MassModel` and the menus; allocation-free. |
| `TrimSolver` (+ `TrimCondition`, `TrimSpeed`, `TrimOptions`, `TrimResult`, `ITrimmablePropulsion`) | `Initialization/` | Longitudinal trim on the full model (Newton: α, pitch effector, throttle); a control with no grip where it starts (a zero Jacobian column: thrust held at a rating limit above a lever detent) is moved across its range before the system is declared singular. |

**Aerodynamics** (`Aerodynamics/`)

| Type | Role |
|---|---|
| `AeroSurfaceComponent` (+ `AeroSurfaceDefinition`, `SectionDefinition`, `DeviceDefinition`, `DownwashDefinition`, …) | Lifting surface split into strips: local velocity (rotation, wind, downwash, body sidewash, slipstream), 360° polars, flaps/slats/spoilers (a device's own profile drag by its published position, `DeviceDefinition.ProfileDrag`; a flap's CLmax share per position, `DeviceDefinition.ClMaxRatioSchedule`), ground effect, Mach, Goman–Khrabrov stall with hysteresis, lifting-line antisymmetric correction; `aero.<surface>.buffet` = separated share × q·S/W (`BuffetIntensity`, zero at rest). |
| `AirfoilModel` (+ `AirfoilDefinition`, `SectionCoefficients`, `DeviceState`) | Section Cl/Cd/Cm with devices, compressibility, stall and separation. A Fowler flap's moment includes its chord growth, Δcm = −cl·(c'/c − 1)/4 (the extended section's lift at its own quarter chord). |
| `AeroBodyComponent` | Fuselage and nacelles: axial drag, crossflow drag, Munk moment, normal force. |

**Propulsion** (`Propulsion/`)

| Type | Role |
|---|---|
| `TurbofanComponent`, `TurbofanDefinition`, `TurbofanRatingDefinition`, `TurbofanLeverDetentsDefinition` | N1/N2 spool, start/windmill/relight state machine, corrected thrust law F/δ = f(N1c/`ThrustCorrectedN1`, M) with a Mach-dependent exponent (net thrust at cruise), EEC flat rating (TO/CLB/CON/GA, each by a linear rise or a table of corrected N1 by pressure altitude, assumed temperature, derate), Airbus thrust lever detents (CL, FLX/MCT, TOGA: the detent selects the rating, FLX latched from the take-off), EGT, fuel flow with part-power TSFC, reverser, fuel shutoff valve (fire switch). Thrust applied at the engine's position along its line; the spool's reaction torque −dh/dt on the mount. Failures flame-out, seizure, fire, partial power loss, EEC hung on its last N1 demand, reverser unlocked (sleeves open whatever the lever). |
| `PropellerComponent`, `PropellerDefinition`, `PropellerPerformance`, `PropellerShaft`, `ActuatorDiscWake` (`ISlipstreamSource`) | BEMT propeller: governor, beta/reverse, feather, P-factor and normal force, torque reaction, gyroscopic coupling, slipstream on the strips. |
| `TurboshaftComponent`, `TurboshaftDefinition` | Single-shaft turboprop (T56). |
| `PistonComponent`, `PistonDefinition` | Supercharged piston engine (R-4360). |
| `IStartableEngine` | Engines that can be set running or cold-and-dark by the placement code. |
| `EngineFailures` | The `failures.engine.N.{flameout, seize, fire, thrust_loss}` variables every engine kind registers (research 14 A1 §3.3). |

**Ground reactions** (`GroundReactions/`)

| Type | Role |
|---|---|
| `LandingGearComponent` (+ `LandingGearDefinition`, `WheelDefinition`) | Oleo strut (polytropic gas, orifice, metering pin), wheels, steering (tiller/pedals), retraction, WOW, damage; per strut the tyre's slip speed against the ground (`gear.<strut>.slip_speed_mps`: spin-up, skid, scrub, the squeal of the sound model) and the surface type under it (`gear.<strut>.surface`); `gear.<strut>.touchdown_sink_mps`, the closing speed of the last touchdown (a placement's settling contact records 0, so a spawn on the runway is no landing); failures: burst tyres (deflating over 0.3 s, then on the rim) and lost brakes (`failures.<leg>.tyre_burst`, `.brake_loss`). |
| `TyreModel`, `TyreDefinition` | Combined-slip tyre with relaxation lengths, hydroplaning. |
| `BrakeModel`, `AntiSkid` | Brake torque with heat sink and fuse plugs; anti-skid tracking the μ–slip peak. |
| `SurfaceFriction`, `SurfaceGrip` | Friction by surface type and RWYCC (FAA AC 25-32, 14 CFR 25.109). |
| `ContactPointsComponent` | Airframe scrape/crash points with bristle stiction; owns the `TouchdownMonitor`. |
| `TouchdownMonitor` (internal) | Landing report: touchdown sink rate, peak nz, distance from the runway threshold, roll-out, 25.473/25.723 hard-landing flags. |

**Structures** (`Structures/`): `StructureBeamComponent` (flexible wing driven by strip loads; bones for rendering),
`BeamFiniteElementModel`, `BeamSide`, `ModalOscillator`, `StructureBeamDefinition` (the eigen-solver is
`Core/Mathematics/DenseLinearAlgebra`).

**Sensors** (`Sensors/`, research 14 A4): the physics of measurement, from the end-of-step truth, into the raw signals a
real sensor delivers; they add no load. The avionics that turn them into air data and attitude (and vote, monitor and
flag them) are package scripts over `Sdk/Avionics` and `Sdk/Control`.

| Type | Role |
|---|---|
| `SensorComponent`, `SensorFrame` | Base of the measuring components (measure in `PostStep`, register their failures); the shared truth of the step: geodetic position, attitude, air velocity at any airframe point, specific force with the lever arm (`FGAccelerometer`), static pressure carried hydrostatically to a port, Mach, impact pressure, α, β. |
| `PitotStaticComponent`, `PneumaticLine` (+ `PitotStaticDefinition` …) | Pitot probes (angular recovery, Gracey NACA TR-1303), drain holes, static sources with the position error Δp/q_c = a₀ + a_CL·C_L + a_α·α + a_M·M² + a_β2·β² ± a_β·β + configuration terms, Poiseuille line lags (τ grows with altitude), blockages (`failures.pitot.<id>.inlet_blocked|drain_blocked`, `failures.static.<id>.port_blocked`): a drained pitot reads static, a sealed one turns the airspeed indicator into an altimeter. Outputs `pitot.<id>.pressure_pa`, `static.<id>.pressure_pa`. |
| `AoaVaneComponent` | Vane on the local flow (upwash, pitch-rate term, sideslip crossflow by side), second-order dynamics with ω_n ∝ √q̄, friction at low speed, resolver with the `Sensor` failures (`failures.aoa.N`: frozen, bias, railed). `aoa.N.angle_deg`. |
| `TatProbeComponent` | Recovery factor and element lag. `tat.N.temperature_k`. |
| `InertialUnitComponent` (+ `Inertial/InertialMath`, `InertialSensorErrors`, `StrapdownNavigator`) | Strapdown IRU: exact inertial increments with the lever arm, navigation-grade errors drawn from the seed (biases, scale factors, misalignments, random walks), strapdown navigation in the inertial frame with a baro-inertial vertical loop (Schuler, drift and alignment errors emerge), gyrocompass alignment with motion restart and latitude limit, attitude during the alignment, ATT mode with erection and heading entry; three validity words (`iru.N.valid`, `.hdg_valid`, `.nav_valid`); `failures.ir.N`. |
| `RadioAltimeterComponent` | FMCW altimeter: heightfield ray cast of a polar beam grid over `IGroundProvider`, leading edge with the antenna pattern and the surface's backscatter (diffuse land, specular calm water: the return is lost in steep banks over the sea), installation offset, rate group. `ra.N.height_ft`, `.valid`; `failures.ra.N`. |
| `StandbyCompassComponent`, `MagnetometerComponent` | Pendulous compass card (turning and acceleration errors emerge from the dip) with deviation coefficients; three-axis magnetometer with hard and soft iron. |
| `NavReceiverComponent` | VOR (radial, CDI, cone of silence, station error), localizer and glide slope DDM by ICAO Annex 10, DME slant range with lock time, ADF bearing in the airframe plane, over `Core/Navigation/IRadioEnvironment`. |

**Analysis** (`Analysis/`): `AeroProbe` (numerical wind tunnel: freezes a condition and evaluates the aerodynamic
components with lagged states settled; coefficients `AeroCoefficients` and stability/control derivatives — the
inputs of a linearisation).

**Performance** (`Performance/`): `TakeoffPerformanceModel` (FAR 25 take-off calculator consistent with the engine model; the
V1/VR/V2 of the thrust actually set (the rotation spread read at the thrust-to-weight ratio), FLEX in whole degrees, the
take-off trim per flap or, with `trimByCg`, by the CG alone (the Airbus rotation setting);
its data document `PerformanceDocument` is in `WingSim.Packages`). The package format itself (manifest, lights,
animations) is the `WingSim.Packages` project.

## Dependencies

`WingSim.Core`, `WingSim.Physics`, `WingSim.Environment`, `WingSim.Sdk`, `WingSim.Packages`. Not `World` (the ground comes through
`Physics.IGroundProvider`), not MonoGame.

## Where to start reading

`Executive/FlightComponent.cs` (the contract), `Executive/FlightDynamicsModel.cs` (the executive), then the
component you care about. Package side: `data/aircraft/b737-max8/flight_model.json`. Validation:
`tests/WingSim.Tests/B737*Tests.cs`, `FlightValidation/`, `Performance/`; the harness is `SimHarness`; sensors:
`tests/WingSim.Tests/Sensors/` (`SensorRig` drives a sensor-only model along a prescribed trajectory).
Gaps against JSBSim: `docs/research/10-jsbsim-parity.md`.
