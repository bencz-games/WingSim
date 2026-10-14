# WingSim.Physics

The **equations-of-motion kernel**: a rigid body on a rotating WGS-84 Earth, integrated with classical RK4, plus the
contract through which anything touches the ground. It knows nothing about aircraft, air or packages. This is the
JSBSim `FGPropagate` + `FGInertial` (+ the contract side of `FGAccelerations`) part of an FDM.

**The flight physics (aerodynamics, engines, gear, mass, trim, air data, wind coupling) is not here**: it is in
`WingSim.FlightDynamics` (the FDM). See `docs/CODEMAP.md` "Flight physics" and `docs/research/09-architecture-review.md` §4.2
for why the force models cannot live in this project (they need the variable bus and the atmosphere, which sit above it).

## Main types

| Type | File | Role |
|---|---|---|
| `RigidBodyState` | `RigidBody/RigidBodyState.cs` | CG position and velocity in ECEF, body→ECEF attitude, inertial body rates; geodetic/NED helpers, point velocity. |
| `MassProperties` | `RigidBody/MassProperties.cs` | Mass and inertia about the CG (body axes), with the inverse precomputed. |
| `Wrench` | `RigidBody/MassProperties.cs` | Force + moment about the CG in body axes; `AddForceAtPoint` (r × F). |
| `IForceModel` | `RigidBody/RigidBodyIntegrator.cs` | What the integrator asks each RK stage: loads (gravity excluded) and internal angular momentum (gyroscopic coupling). Stages must be side-effect free except the first. |
| `RigidBodyIntegrator` | `RigidBody/RigidBodyIntegrator.cs` | RK4 in rotating ECEF: J2 gravity, Coriolis, centrifugal, Euler's equation `I ω̇ = M − ω × (I ω + h)`. Verified against the NASA TM-2015-218675 atmospheric check cases 1–3 (`NasaEomCheckCaseTests`). |
| `IIntegrationObserver` | `RigidBody/RigidBodyIntegrator.cs` | Optional observer of each RK stage (state, loads, weight b_k·Δt): the energy audit sums the work of the loads exactly as the integrator applies them (`EnergyAuditTests`). Null in the game. |
| `IGroundProvider`, `GroundSample`, `SurfaceType` | `Contact/IGroundProvider.cs` | "What is below this point": height above ground, elevation, normal, surface type and the reported runway condition (RWYCC, contaminant depth); `GeoidUndulation(lat, lon)`, how far mean sea level lies above the ellipsoid there (the flight model lays the air out above MSL). Implemented by `WingSim.World`. |

## Dependencies

`WingSim.Core` only. Referenced by World (implements `IGroundProvider`), Aircraft, Simulation, Engine, tests.

## Where to start reading

`RigidBody/RigidBodyIntegrator.cs` (≈ 100 lines: the whole EOM), then `RigidBodyState.cs`. Tests: `RigidBodyTests`,
`NasaEomCheckCaseTests` (NASA TM-2015-218675 cases 1–3 against the envelope of the published simulations),
`EnergyAuditTests`. Planned growth (doc 10 §3.2): hold-down, CG-shift compensation, moving ground, NASA case 6+.
