# WingSim.Sdk

The **public API for aircraft packages**: the variable bus every component, script, animation, light, HUD item and
input binding talks through, and the base class of package scripts. Keep it small and stable: package scripts
(`data/aircraft/<id>/scripts/*.cs`) compile against this assembly and `WingSim.Core` only.

## Main types

| Type | File | Role |
|---|---|---|
| `VariableBus` | `Variables/VariableBus.cs` | Named `double` variables with unit, owner and description. Register during load, `Freeze`, then read/write by handle (array index, no dictionary, no allocation). The equivalent of the JSBSim property tree / MSFS SimVars / X-Plane datarefs. |
| `VarHandle`, `VariableInfo` | `Variables/VariableBus.cs` | Resolved index; metadata. The frozen storage is visible to `WingSim.Systems` only (`InternalsVisibleTo`), whose graph indexes it directly. |
| `AircraftScript` | `Scripting/AircraftScript.cs` | Base class: `OnLoad` (declare/resolve, before freeze), `OnStart`, `OnReset` (placed for a new flight: internal states back to a fresh aircraft's), `OnPlaced` (the placement is complete and its start state published: filters, avionics links and law integrators that follow measurements start from it, not from what the placement's settling left), `OnSimulate(dt)` (240 Hz, deterministic, no allocation), `OnFrame(dt)` (render rate, visual only). |
| `IAircraftContext` | `Scripting/AircraftScript.cs` | What a script gets: `PackageId`, `Variables`, `DefineVar`, `GetVar`, `Log`, `DefineSound`. |
| `VarRef` | `Scripting/AircraftScript.cs` | Resolved variable for scripts: `.Value`, `.AsBool`, `.Reset()` (back to its declared initial value, for `OnReset`). |
| `ExteriorLightSwitches`, `LightingPhase` | `Variables/ExteriorLightSwitches.cs` | Standard exterior-light switch names (`lights.*`) shared by input, start-up presets and packages, with per-phase defaults. |

**Control blocks** (`Control/`, the equivalents of JSBSim's FCS components, for package scripts and future
data-defined systems; all allocation-free and tested against analytic responses in `ControlBlockTests`):

| Type | Role |
|---|---|
| `Actuator`, `ActuatorFailure` | Servo: exact first-order lag, separate extend/retract rate limits, deadband, hysteresis (backlash), bias, travel limits, saturation flag; failures zero / hardover / stuck / floating (trails to `FloatPosition`) / slow rate / oscillating, read from a `failures.*` variable with `BindFailure`. A pure rate limiter equals `MathUtil.MoveTowards` bit for bit. |
| `Kinematic` | Device moving between detents in published per-segment transit times (flaps, slats, gear). |
| `LagFilter`, `WashoutFilter`, `FirstOrderFilter` (lead-lag, Tustin), `SecondOrderFilter`, `Integrator` | Filters; the lags are discretised exactly, the integrator is limited with a hold input. |
| `Pid` | PID with derivative on the measurement, trapezoidal integrator, limits and anti-windup. |
| `Sensor`, `SensorFailure`, `SensorValidity` | Measurement chain: lag, delay, gain, bias, drift, deterministic Gaussian noise, quantisation, range; failures frozen / bias / drift / noise / railed / erratic / invalid (`BindFailure`) and an ARINC 429-like validity (normal, no computed data, failure warning) to tell "detected failed" from "valid but wrong". |
| `TriplexMonitor` | Consolidation of one parameter from three sources as a fly-by-wire computer does it (research 14 A3 §2.6): invalid words left out at once, median of three, a source beyond the threshold for the confirmation time rejected for the flight (two agreeing wrong sources out-vote the right one: XL888T), the last two disagreeing latch a disagreement; `Consolidated` = at least two agreeing sources. |
| `ArincLink` | One ARINC 429 label between an avionics source and its receivers: sampled at the label rate, delivered after the transport delay, held between words, with its sign/status (research 14 A4 §7); `Clear` at a placement. |
| `Switchable`, `SwitchableFailure` | Electrical or hydraulic source/consumer: switch, off / degraded failure (a severity variable: fraction lost), output = supply × availability. |
| `SurfaceDrive.DriveTowards` | Stateless rate limit of a bus variable (follows writes by others, e.g. the trim solver). |

**Avionics** (`Avionics/`): `AirDataComputer`, the computation of one air data computer for package scripts (research
14 A4 §2.5): transducer stages on the pitot and static pressures, the static source error correction (SSEC) by the
computer's own α and Mach, CAS, Mach, pressure and baro-corrected altitude, barometric vertical speed, SAT/TAT, TAS, α
from the vane with its calibration (invalid below 60 kt CAS), all on the ICAO standard atmosphere
(`Core/AirData/StandardAirData`).

**Audio** (`Audio/ISoundControl.cs`): `ISoundControl`/`SoundControl`, a script's handle on a sound the package declares
(research 14 E2 §3.4: aural warnings, callouts, chimes): `IAircraftContext.DefineSound(name)` registers
`sound.<name>.play` and `.stop` (counters: each increment starts or stops the sound once) and `.param1`–`.param4`
(free inputs the sound's volume and pitch terms can read). Everything goes through the bus, so the warning logic stays
in the package and the sound engine (`WingSim.Audio`) only reads variables.

Failures are bus variables `failures.<system>.<item>.<mode>` registered by whoever implements them (research 14 A1
§3); the blocks above read theirs with `BindFailure`.

Standard variable names (`controls.*`, `airdata.*`, `attitude.*`, `motion.*`, `engines.N.*`, `gear.*`, `surfaces.*`,
`weather.*`, `damage.*`, `failures.*`) are registered by their producers (see `docs/CODEMAP.md` "Variable bus"); there is no central
catalogue yet (proposed in `docs/research/09-architecture-review.md` step C3).

## Dependencies

`WingSim.Core` only. Referenced by Scripting, FlightDynamics, Simulation, Engine, Game, tests and every package script.

## Where to start reading

`Variables/VariableBus.cs`, then one script: `data/aircraft/b737-max8/scripts/FlightControls.cs`. Package format:
`docs/AIRCRAFT_PACKAGES.md`. Tests: `VariableBusTests`, `ControlBlockTests` (incl. `TriplexMonitor`, `ArincLink`, sensor reset), `Sensors/PitotStaticTests` and `Sensors/AirDataCalibrationTests` (`AirDataComputer`).
