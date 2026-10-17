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
| `AtmosphereColumn` (`AtmosphereLevel`, `PressureAnchor`) | Arbitrary temperature/dew-point profile integrated hydrostatically, anchored at QNH; `State` for callers that correct T, p, e first. |
| `Geopotential` (`StandardGeometricConversion`) | Latitude-dependent geopotential height ↔ geometric height (Somigliana gravity, effective radius): model levels and radiosondes are in gpm. |
| `Humidity` | Vapour pressure, dew point, RH, virtual temperature. |
| `AirDataRelations` | Total air temperature, impact pressure, CAS ↔ Mach, EAS: the one place for air-data formulas. |
| `Moisture`, `Visibility`, `Contrails` | LCL cloud base, haze/fog visibility (Koschmieder, Allard RVR), Schmidt–Appleman contrails. |

**Weather and wind** (`Weather/`)

| Type | Role |
|---|---|
| `WeatherScenario` (+ specs) | What the user, a preset or a METAR asked for; serialisable (`data/weather`). |
| `WeatherScenarioMapper` | Scenario → one physical `WeatherSnapshot`. |
| `WeatherSnapshot` | Immutable state: atmosphere column, wind profile and features, turbulence settings, clouds, medium, runway condition; implements `IWindField`. |
| `WeatherSystem` | Owner of the snapshot in force; swaps new snapshots at step boundaries (`Synchronize`). Gust events (`AddEvent`: the instructor's and the scenarios' (1 − cos) gusts) join every snapshot's features, survive submitted snapshots and leave once over. |
| `WeatherTransition`, `WeatherPresets` | Smooth scenario changes in sim time; named presets. |
| `WindProfile`, `WindModel`, `WindLayer`, `SurfaceWind`, `BoundaryLayer` | Layered winds aloft, METAR surface wind, boundary-layer profile with Ekman turning. |
| `WindQuery`, `WindFeature`, `IWindField` | Point query (ECEF, MSL, AGL, time); deterministic wind features (gusts, microbursts) added to the mean wind. |
| `AircraftWindCoupling` | **Per-aircraft wind at the CG**: smooth wind + Dryden linear/rotational turbulence + F-factor, once per step. Called by `WingSim.FlightDynamics/Executive/FlightDynamicsModel.SampleWeather`. |
| `Turbulence/DrydenTurbulence`, `TurbulenceIntensity`, `CloudTurbulence` | MIL-F-8785C Dryden with exact discretisation; intensity by POE/EDR/mechanical; cloud/convective/CAT turbulence. |
| `Gusts/CosineGustEvent`, `SpatialCosineGust`, `TunedDiscreteGust` | (1 − cos) discrete gusts (time and space). |
| `Shear/OsegueraBowlesMicroburst`, `FFactorEstimator` | Microburst wind field; wind-shear F-factor. |
| `CloudLayers`, `CloudWeatherMap`, `AtmosphericMedium` | Cloud layers and the 2D weather map shared with the renderer (`VerticalOpticalDepth`, `Column`: a column for the transport below); fog and precipitation medium. |
| `CloudColumnTransport` | The light under and inside a stack of cloud layers: δ-Eddington two-stream slabs joined by the adding method (research 14 N1 §3.2), the cloudy part's diffuse transmission bluer the thicker it is (`TransmissionTint`, T(λ) ∝ λ^−c measured by Lee & Hernández-Andrés 2005); the renderer's ambient and environment, and the shader's column map, solve the same equations. |
| `Metar/MetarParser`, `MetarReport`, `MetarScenarioBuilder` | METAR decoding and METAR → scenario. |
| `RealWeather/*`, `IRealWeatherSource`, `IStationSource` | Station interpolation, winds-aloft climatology/Open-Meteo levels; the source contracts (implemented in `WingSim.Simulation/Weather/AviationWeatherSource`). |
| `Metar/TafParser`, `TafReport`, `TafTimeline` | TAF decoding (METAR group grammar) and the forecast state at any instant: FM in 10 min, BECMG linear, TEMPO/PROB as deterministic spells, TX/TN curve. |
| `Metar/MetarAnalysis` (`SurfaceIncrement`, `AnalysedStation`) | METAR/TAF surface analysis on the weather field: innovations at the stations, optimal interpolation (Gaussian, L = 75 km), age weighting. |

**4D weather field** (`Weather/Field/`, research 14 B1)

| Type | Role |
|---|---|
| `Grib2/Grib2Reader`, `Grib2Field`, `Grib2Unpacker`, `AecDecoder` | WingSim's own GRIB2 decoder: sections 0–8, grid 3.0, products 4.0/4.1/4.8/4.11, packing 5.0/5.2/5.3 and CCSDS 5.42 (ECMWF), bitmaps; rejects the rest by template number. |
| `WeatherField`, `WeatherFieldBuilder` (`WeatherFieldRegion`), `WeatherFieldFile` | Immutable SoA field (lat/lon × isobaric levels × 2–3 times): build from GRIB2 (GFS, ECMWF; cropped to a region), merge hours, `.wsf` cache format; allocation-free bilinear/linear column queries. |
| `FieldColumn`, `FieldColumnBuilder` | The column at a point: model levels above its ground, 2 m/10 m values, boundary layer (HPBL), METAR increments → `AtmosphereColumn` + `WindProfile` + vertical wind. |
| `FieldColumnCache` (`FieldAir`) | Per aircraft: column + horizontal/time gradients rebuilt at ≤ 1 Hz (2 km / 30 s), first-order per step (0.5 µs, no allocation), blended at rebuild (2 s) and on a new field or analysis (120 s). |
| `WeatherFieldState`, `FieldColumnBlend` | The field in the snapshot (field + analysis + epoch, staleness, age); the render column's transition. |
| `IWeatherFieldSource` (`WeatherFieldRequest`, `WeatherFieldResult`) | The source contract (I/O lives in `WingSim.Simulation/Weather`: `GfsFieldSource`, `EcmwfFieldSource`). |

**Other**

| Type | Role |
|---|---|
| `Surface/RunwayCondition`, `RunwayConditionReport`, `RunwayContaminant` | RCAM runway condition (RWYCC, contaminant, depth) from the weather. |
| `Celestial/SunPosition`, `MoonPosition`, `Sidereal`, `SolarDay`, `BrightStarCatalog` | Ephemerides (true and, for the almanac, Sæmundsson-refracted positions) and the star catalogue. |
| `Celestial/AtmosphericRefraction`, `RefractionTable` | Astronomical refraction traced through an air column (Ciddor moist-air refractivity with dispersion, Auer–Standish ray tracing in height with the grazing singularity removed): any observer height, apparent elevations down to the horizon below the horizontal, ducts; the table per observer (inversion true → apparent, disc flattening). |
| `Celestial/AtmosphericScattering`, `SpectralSampling`, `Photometry`, `Colorimetry`, `CieLab`, `ColorChecker` | Clear-sky scattering model (Rayleigh + Mie + ozone, after Hillaire 2020; the whole ray for the sky, `AerialPerspectiveSplit` out to given distances for the aerial perspective), computed spectrally: 15 wavelengths in five bands of three, each band an RGB model of its own, converted to linear sRGB through the CIE 1931 functions with the sun above the atmosphere white (`SpectralSampling`, after Bruneton 2017: three wavelengths taken for the primaries made the low sun and the sunrise sky magenta), exposure/photometric constants, colour science and the ColorChecker reference (not celestial: candidates to move, doc 09 §3.1). |
| `Ocean/OceanSpectrum`, `OceanWaveField`, `OceanWaveComponents` | Wave spectrum and field (FFT, Cox–Munk slopes). |
| `Stochastic/CounterRng` | Counter-based RNG keyed by (seed, stream, step, channel): bit-identical replays. |

## Dependencies

`WingSim.Core` only (not `Physics`). Referenced by FlightDynamics, Simulation, Engine, Game, tests.

## Where to start reading

`Weather/WeatherSnapshot.cs` (the state), `Weather/AircraftWindCoupling.cs` (what the aircraft feels), then
`Atmosphere/StandardAtmosphere.cs`. Tests: `AtmosphereTests`, `AtmosphereColumnTests`, `DrydenTurbulenceTests`,
`CloudTurbulenceTests`, `WindProfileTests`, `WindShearTests`, `WeatherScenarioTests`, `WeatherSnapshotTests`,
`WeatherCouplingTests`, `WeatherPhysicsTests`, `MetarParserTests`, `CelestialTests`; the field in `Weather/` (`Grib2Tests`,
`WeatherFieldTests`, `IgraValidationTests`, `MetarAnalysisTests`, `TafTests`, `FieldSourceTests`, `FieldFlightTests`).
