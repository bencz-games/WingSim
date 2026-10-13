# WingSim.Environment

The air and sky the aircraft flies in: atmosphere, weather state, wind, turbulence, gusts, shear, METAR, sun, moon,
stars, colour/photometry references and ocean waves. It is the JSBSim `FGAtmosphere` + `FGWinds` layer, plus what the
renderer needs to draw the same weather. **One weather state feeds both physics and rendering**
(`WeatherScenario` → `WeatherScenarioMapper` → `WeatherSnapshot`), so they cannot diverge.

## Main types

**Atmosphere** (`Atmosphere/`)

| Type | Role |
|---|---|
| `StandardAtmosphere`, `AtmosphereSample` | US-1976 to 86 km; one sample = T, p, ρ, a, humidity, density altitude, virtual temperature. |
| `AtmosphereModel` | Mutable front end: QNH, ISA deviation or a sounding; `IndicatedAltitude`. |
| `AtmosphereColumn` (`AtmosphereLevel`, `PressureAnchor`) | Arbitrary temperature/dew-point profile integrated hydrostatically, anchored at QNH. |
| `Humidity` | Vapour pressure, dew point, RH, virtual temperature. |
| `AirDataRelations` | Total air temperature, impact pressure, CAS ↔ Mach, EAS: the one place for air-data formulas. |
| `Moisture`, `Visibility`, `Contrails` | LCL cloud base, haze/fog visibility (Koschmieder, Allard RVR), Schmidt–Appleman contrails. |

**Weather and wind** (`Weather/`)

| Type | Role |
|---|---|
| `WeatherScenario` (+ specs) | What the user, a preset or a METAR asked for; serialisable (`data/weather`). |
| `WeatherScenarioMapper` | Scenario → one physical `WeatherSnapshot`. |
| `WeatherSnapshot` | Immutable state: atmosphere column, wind profile and features, turbulence settings, clouds, medium, runway condition; implements `IWindField`. |
| `WeatherSystem` | Owner of the snapshot in force; swaps new snapshots at step boundaries (`Synchronize`). |
| `WeatherTransition`, `WeatherPresets` | Smooth scenario changes in sim time; named presets. |
| `WindProfile`, `WindModel`, `WindLayer`, `SurfaceWind`, `BoundaryLayer` | Layered winds aloft, METAR surface wind, boundary-layer profile with Ekman turning. |
| `WindQuery`, `WindFeature`, `IWindField` | Point query (ECEF, MSL, AGL, time); deterministic wind features (gusts, microbursts) added to the mean wind. |
| `AircraftWindCoupling` | **Per-aircraft wind at the CG**: smooth wind + Dryden linear/rotational turbulence + F-factor, once per step. Called by `WingSim.FlightDynamics/Executive/FlightDynamicsModel.SampleWeather`. |
| `Turbulence/DrydenTurbulence`, `TurbulenceIntensity`, `CloudTurbulence` | MIL-F-8785C Dryden with exact discretisation; intensity by POE/EDR/mechanical; cloud/convective/CAT turbulence. |
| `Gusts/CosineGustEvent`, `SpatialCosineGust`, `TunedDiscreteGust` | (1 − cos) discrete gusts (time and space). |
| `Shear/OsegueraBowlesMicroburst`, `FFactorEstimator` | Microburst wind field; wind-shear F-factor. |
| `CloudLayers`, `CloudWeatherMap`, `AtmosphericMedium` | Cloud layers and the 2D weather map shared with the renderer; fog and precipitation medium. |
| `Metar/MetarParser`, `MetarReport`, `MetarScenarioBuilder` | METAR decoding and METAR → scenario. |
| `RealWeather/*`, `IRealWeatherSource` | Station interpolation, winds-aloft climatology/Open-Meteo levels; the source contract (implemented in `WingSim.Simulation/Weather/AviationWeatherSource`). |

**Other**

| Type | Role |
|---|---|
| `Surface/RunwayCondition`, `RunwayConditionReport`, `RunwayContaminant` | RCAM runway condition (RWYCC, contaminant, depth) from the weather. |
| `Celestial/SunPosition`, `MoonPosition`, `Sidereal`, `SolarDay`, `BrightStarCatalog` | Ephemerides and the star catalogue. |
| `Celestial/AtmosphericScattering`, `Photometry`, `Colorimetry`, `CieLab`, `ColorChecker` | Clear-sky scattering model (Rayleigh + Mie + ozone, after Hillaire 2020), exposure/photometric constants, colour science and the ColorChecker reference (not celestial: candidates to move, doc 09 §3.1). |
| `Ocean/OceanSpectrum`, `OceanWaveField`, `OceanWaveComponents` | Wave spectrum and field (FFT, Cox–Munk slopes). |
| `Stochastic/CounterRng` | Counter-based RNG keyed by (seed, stream, step, channel): bit-identical replays. |

## Dependencies

`WingSim.Core` only (not `Physics`). Referenced by FlightDynamics, Simulation, Engine, Game, tests.

## Where to start reading

`Weather/WeatherSnapshot.cs` (the state), `Weather/AircraftWindCoupling.cs` (what the aircraft feels), then
`Atmosphere/StandardAtmosphere.cs`. Tests: `AtmosphereTests`, `AtmosphereColumnTests`, `DrydenTurbulenceTests`,
`CloudTurbulenceTests`, `WindProfileTests`, `WindShearTests`, `WeatherScenarioTests`, `WeatherSnapshotTests`,
`WeatherCouplingTests`, `WeatherPhysicsTests`, `MetarParserTests`, `CelestialTests`.
