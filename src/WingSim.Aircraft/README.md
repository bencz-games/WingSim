# WingSim.Aircraft — the flight dynamics model (FDM)

**This is where the flight physics is.** Despite the name, this project is the FDM: it turns a package's
`flight_model.json` into force-producing components and runs them every 240 Hz step. In JSBSim terms it holds
`FGAerodynamics`, `FGPropulsion` (+ `FGTank`), `FGGroundReactions`/`FGLGear`, `FGMassBalance`, `FGAuxiliary`, the
atmosphere/wind coupling, `FGTrim` and a flexible structure JSBSim does not have. The equations of motion themselves
are in `WingSim.Physics` (`RigidBodyIntegrator`); the step order is in `WingSim.Simulation/AircraftEntity.Step`.
A rename to `WingSim.FlightDynamics` is proposed in `docs/research/09-architecture-review.md` (step C2).

## One step, in this project

1. `FlightModel/AircraftFlightModel.BeginStep`: `MassModel.SyncFromBus`; ground below the CG; NED frame;
   `AtmosphereCoupling.Sample` (atmosphere + `Environment/Weather/AircraftWindCoupling`: mean wind, Dryden turbulence,
   gust rates); `AirData` at the CG;
   each component's `PreStep` (engine spool/EEC/EGT/thrust, gear strut and tyre forces held over the step, surface
   lags, downwash lag, stall state).
2. `AircraftFlightModel.ComputeLoads` × 4 RK stages: removes the wind from the CG velocity, subtracts the rotational
   gust from the body rates, and sums every component's `AddLoads` (body-axis force and moment about the CG).
3. `AircraftFlightModel.EndStep`: fuel burn through the feed system, component `PostStep` (bus outputs),
   `AirDataPublisher.Publish` (TAS, CAS, EAS, Mach, α, β, α̇, β̇, altitudes, attitude, rates, nx/ny/nz, pilot-station
   accelerations) and `AtmosphereCoupling.Publish` (TAT, wind at the aircraft, F-factor, runway condition).

## Main types

**Executive** (`FlightModel/`)

| Type | Role |
|---|---|
| `AircraftFlightModel` | The executive (JSBSim `FGFDMExec` for one aircraft); implements `Physics.IForceModel`; applies the wind in `ComputeLoads`. |
| `AtmosphereCoupling` | Atmosphere and wind at the CG once per step (`FGAtmosphere` + `FGWinds` coupling); publishes `weather.*`. |
| `AirDataPublisher` | Publishes `airdata.*`, `attitude.*`, `motion.*`, `position.*` after the step (`FGAuxiliary` outputs). |
| `FlightComponent` | Base of every component: `Bind` → `PreStep` → `AddLoads` ×4 → `PostStep`; `AngularMomentumBody`, `FuelFlow`, `Repair`. |
| `StepContext`, `LoadContext` | Per-step constants (air, wind NED, CG, mass, inverse inertia, ground, TAS, `AirData`) and the per-stage view (air velocity, aero body rates, `FromCg`, `AirVelocityAt`). |
| `AirData` | Flight conditions at the CG (JSBSim `FGAuxiliary`): TAS, Mach, q̄, CAS, EAS, α, β, TAT. |
| `ComponentRegistry` | `"type"` → factory. Nine built-in types: `aero.surface`, `aero.body`, `propulsion.turbofan`, `propulsion.propeller`, `propulsion.turboshaft`, `propulsion.piston`, `gear.strut`, `contact.points`, `structure.beam`. |
| `FlightModelDocument` (+ `ReferenceGeometry`, `MassDefinition`, `PointMassDefinition`, `TankDefinition`) | The `flight_model.json` schema (source-generated `FlightModelJsonContext`). |
| `MassModel`, `TankFeedDefinition` | Mass, CG, inertia from empty mass + payload stations + tanks; fuel feed (pumps, crossfeed, suction, starvation). |
| `TrimSolver` (+ `TrimCondition`, `TrimSpeed`, `TrimOptions`, `TrimResult`, `ITrimmablePropulsion`) | Longitudinal trim on the full model (Newton: α, pitch effector, throttle). |

**Aerodynamics** (`Aerodynamics/`)

| Type | Role |
|---|---|
| `AeroSurfaceComponent` (+ `AeroSurfaceDefinition`, `SectionDefinition`, `DeviceDefinition`, `DownwashDefinition`, …) | Lifting surface split into strips: local velocity (rotation, wind, downwash, body sidewash, slipstream), 360° polars, flaps/slats/spoilers, ground effect, Mach, Goman–Khrabrov stall with hysteresis, lifting-line antisymmetric correction. |
| `AirfoilModel` (+ `AirfoilDefinition`, `SectionCoefficients`, `DeviceState`) | Section Cl/Cd/Cm with devices, compressibility, stall and separation. |
| `AeroBodyComponent` | Fuselage and nacelles: axial drag, crossflow drag, Munk moment, normal force. |

**Propulsion** (`Propulsion/`)

| Type | Role |
|---|---|
| `TurbofanComponent`, `TurbofanDefinition`, `TurbofanRatingDefinition` | N1/N2 spool, start/windmill/relight state machine, EEC flat rating (TO/CLB/CON/GA, assumed temperature, derate), EGT, fuel flow, reverser. Thrust applied at the engine's position along its line. |
| `PropellerComponent`, `PropellerDefinition`, `PropellerPerformance`, `PropellerShaft`, `ActuatorDiscWake` (`ISlipstreamSource`) | BEMT propeller: governor, beta/reverse, feather, P-factor and normal force, torque reaction, gyroscopic coupling, slipstream on the strips. |
| `TurboshaftComponent`, `TurboshaftDefinition` | Single-shaft turboprop (T56). |
| `PistonComponent`, `PistonDefinition` | Supercharged piston engine (R-4360). |
| `IStartableEngine` | Engines that can be set running or cold-and-dark by the placement code. |

**Ground reactions** (`Gear/`)

| Type | Role |
|---|---|
| `LandingGearComponent` (+ `LandingGearDefinition`, `WheelDefinition`) | Oleo strut (polytropic gas, orifice, metering pin), wheels, steering (tiller/pedals), retraction, WOW, damage. |
| `TyreModel`, `TyreDefinition` | Combined-slip tyre with relaxation lengths, hydroplaning. |
| `BrakeModel`, `AntiSkid` | Brake torque with heat sink and fuse plugs; anti-skid tracking the μ–slip peak. |
| `SurfaceFriction`, `SurfaceGrip` | Friction by surface type and RWYCC (FAA AC 25-32, 14 CFR 25.109). |
| `ContactPointsComponent` | Airframe scrape/crash points with bristle stiction; owns the `TouchdownMonitor`. |
| `TouchdownMonitor` (internal) | Landing report: touchdown sink rate, peak nz, distance from the runway threshold, roll-out, 25.473/25.723 hard-landing flags. |

**Structures** (`Structures/`): `StructureBeamComponent` (flexible wing driven by strip loads; bones for rendering),
`BeamFiniteElementModel`, `BeamSide`, `ModalOscillator`, `StructureBeamDefinition` (the eigen-solver is
`Core/Mathematics/DenseLinearAlgebra`).

**Analysis** (`Analysis/`): `AeroProbe` (numerical wind tunnel: freezes a condition and evaluates the aerodynamic
components with lagged states settled; coefficients `AeroCoefficients` and stability/control derivatives — the
inputs of a linearisation).

**Not flight dynamics, but here today** (candidates for a `WingSim.Packages` project, doc 09 step C1):
`Packages/AircraftPackage` (+ `PackageManifest`, `AnimationDocument`, cameras, cockpit, HUD, start conditions),
`Lighting/` (`ExteriorLight`, `AngularDistribution`, `FlashPattern`, `AviationColor`, `LightsDocument`).
`Performance/` (`TakeoffPerformanceModel`, `PerformanceDocument`): FAR 25 take-off calculator consistent with the
engine model.

## Dependencies

`WingSim.Core`, `WingSim.Physics`, `WingSim.Environment`, `WingSim.Sdk`. Not `World` (the ground comes through
`Physics.IGroundProvider`), not MonoGame.

## Where to start reading

`FlightModel/FlightComponent.cs` (the contract), `FlightModel/AircraftFlightModel.cs` (the executive), then the
component you care about. Package side: `data/aircraft/b737-max8/flight_model.json`. Validation:
`tests/WingSim.Tests/B737*Tests.cs`, `FlightValidation/`, `Performance/`; the harness is `SimHarness`.
Gaps against JSBSim: `docs/research/10-jsbsim-parity.md`.
