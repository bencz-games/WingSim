# WingSim.Core

Double-precision maths, geodesy and units shared by every other project. **No dependencies** (no MonoGame, no other
WingSim project). Anything here must be deterministic and allocation-free in its per-call paths.

## Main types

| Type | File | Role |
|---|---|---|
| `Vec3d`, `Quatd`, `Mat3d` | `Mathematics/` | 3-vector, quaternion (`qAToB.Rotate(vA) == vB`, `qAToC = qBToC * qAToB`), 3×3 matrix (inertia, point-mass inertia). |
| `MathUtil` | `Mathematics/MathUtil.cs` | `Lerp`, `Clamp01`, `SmoothStep`, angle wrapping, `MoveTowards` (rate limit), `FirstOrderLag`, degree/radian constants. |
| `LookupTable1D` | `Mathematics/LookupTable1D.cs` | Piecewise-linear table, O(1) on uniform breakpoints. |
| `LookupTable2D`, `LookupTableNd` | `Mathematics/LookupTable2D.cs` | JSBSim's `FGTable` (1D as one column, 2D, nested 3D+ by breakpoints) with its exact interpolation order, so imported tables give JSBSim's bits (research 14 A2). |
| `Fft` | `Mathematics/Fft.cs` | Radix-2 complex FFT, allocation-free, butterflies in `Vector<T>` lanes with the scalar path's bits (ocean spectrum, the audio path filters and analysis). |
| `DenseLinearAlgebra` | `Mathematics/DenseLinearAlgebra.cs` | Cholesky, triangular solves and Jacobi eigen-decomposition on caller buffers (flexible-wing modes). |
| `Wgs84`, `GeodeticPosition` | `Geodesy/Wgs84.cs` | WGS-84 ellipsoid, ECEF ↔ geodetic, NED ↔ ECEF rotations, J2 gravitation (J2 of NIMA TR8350.2) and its potential (`GravitationalPotential`, `CentrifugalPotential`: the Jacobi integral of the energy audit), Earth rotation. |
| `LocalTangentFrame` | `Geodesy/LocalTangentFrame.cs` | ENU tangent plane anchored at a point (local layouts, ground slope probes, render anchor). |
| `TransverseMercator` | `Geodesy/TransverseMercator.cs` | UTM projection (Sentinel-2 imagery tiles, `World/Terrain/Layers/Sources/Sentinel2Mosaic`). |
| `WorldMagneticModel`, `GeomagneticField` | `Geodesy/WorldMagneticModel.cs` | WMM2025 (embedded `WMM2025.COF`): magnetic variation for headings. |
| `MagneticVariationTable` | `Geodesy/MagneticVariationTable.cs` | A stored magnetic variation table of a given epoch (built once per process from the WMM2025 on a grid), as an IRS carries it: magnetic heading = true heading − stored variation, so an old table disagrees with today's field (research 14 A4 §4.2). |
| `StandardAirData` | `AirData/StandardAirData.cs` | The fixed computations of an air data computer on the ICAO standard atmosphere (geopotential pressure altitude, baro-corrected altitude for a setting, Mach and CAS from the impact pressure with the Rayleigh pitot formula above Mach 1, SAT from TAT, TAS); pure functions, allocation-free, for the FDM's sensors and the avionics scripts (research 14 A4 §2.5). |
| `IRadioEnvironment`, `NavStation`, `RadioPath`, `RadioPathCache` | `Navigation/IRadioEnvironment.cs` | The contract between the radio navigation receivers of the flight model and the world that holds the stations and the terrain (research 14 A4 §6.1, decision 4): tuning by band and frequency, the stations, the propagation path (slant range, line of sight, diffraction loss) with a per-receiver cache. Implemented by `World/Navigation/RadioEnvironment`. |
| `Units` | `Units/Units.cs` | SI ↔ aviation conversions (ft, kt, nm, ft/min, lb, hp, inHg, hPa, US gal, °C offset, rpm) and standard gravity. The only place unit factors live. |
| `DataPaths` | `IO/DataPaths.cs` | Locates `data/` (versioned) and the generated, git-ignored scenery/cache folders. |
| `LoadProfile` | `Diagnostics/LoadProfile.cs` | Where a load's time goes: phases timed where they run (ambient through the execution context, thread-safe), marks, and the console table (research 14 P1 §4). Load paths only, never per frame. |

The EGM2008 geoid is **not** here: it is `WingSim.World/Terrain/IGeoid.cs` (`Egm2008Geoid`).

## Dependencies

None. Referenced by every project, and by package scripts (the Roslyn compiler adds `WingSim.Core` and `WingSim.Sdk`
as references, `WingSim.Scripting/ScriptCompiler.cs`).

## Where to start reading

`Mathematics/Vec3d.cs` and `Mathematics/Quatd.cs` (conventions), then `Geodesy/Wgs84.cs` (frames and gravity used by
the integrator). Tests: `GeodesyTests`, `WorldMagneticModelTests`, `DataPathsTests`, `Sensors/AirDataCalibrationTests`, `Sensors/InertialUnitTests` (stored variation table).
