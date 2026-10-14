# NASA TM-2015-218675 EOM check cases 1–3 (reduced reference)

Envelopes of the published simulations of the atmospheric check cases 1 (dragless dropped sphere), 2 (tumbling
brick, no damping) and 3 (tumbling brick with aerodynamic damping), read by `NasaEomCheckCaseTests` and
`EnergyAuditTests` (research 14, spec A0 §2).

- **Source:** D. G. Murri, E. B. Jackson, R. O. Shelton, *Check-Cases for Verification of
  6-Degree-of-Freedom Flight Vehicle Simulations*, NASA/TM-2015-218675, Vol. I and II (NESC-RP-12-00770), 2015.
  Data: https://nescacademy.nasa.gov/flightsim/2015 — `Datasets/Atmos_01_DroppedSphere.zip`,
  `Atmos_02_TumblingBrickNoDamping.zip`, `Atmos_03_TumblingBrickDamping.zip`; model constants from
  `Models/Atmospheric_models.zip` (`brick_aero.dml`, `brick_inertia.dml`) and `Scenarios/Initial_Conditions.xlsx`.
- **Licence:** work of the US Government (17 U.S.C. §105), public domain in the US; the site states no other terms.
  Redistributed here, reduced, with attribution (root `CREDITS.md`).
- **Downloaded:** 2026-10-14.
- **Simulations included:** case 1: sim 01–06 (six tools); cases 2 and 3: sim 01, 02, 04, 05, 06 (five tools; sim 03
  did not publish them). The tools are anonymous in the data set.
- **Made by:** `python3 -I tools/validation/nasa_eom/make_envelope.py` (downloads the ZIPs once into
  `data/cache/validation/nasa_eom/`, git-ignored).

## Format

CSV, `#` lines are comments. One row per 0.1 s from 0 to 30 s (multiples of 0.1 s of every tool; the one tool that
writes 100 Hz is sampled at the same instants). Per variable three columns: `name` = median of the simulations,
`name_lo` / `name_hi` = deviation of the lowest / highest simulation from the median (min = median + lo,
max = median + hi). Angles are differenced on the circle (wrapped to ±180°). Empty fields: no simulation published
the variable at that instant.

| Column | NESC output | Unit |
|---|---|---|
| `ecef_x_m`, `ecef_y_m`, `ecef_z_m` | `gePosition_ft_X/Y/Z` | m (ECEF) |
| `altitude_m` | `altitudeMsl_ft` (height above the ellipsoid: the cases have no geoid) | m |
| `latitude_deg`, `longitude_deg` | `latitude_deg`, `longitude_deg` | ° (geodetic) |
| `v_north_mps`, `v_east_mps`, `v_down_mps` | `feVelocity_ft_s_X/Y/Z` | m/s, Earth-relative, NED |
| `yaw_deg`, `pitch_deg`, `roll_deg` | `eulerAngle_deg_Yaw/Pitch/Roll` | °, body relative to NED |
| `p_inertial_dps`, `q_inertial_dps`, `r_inertial_dps` | `bodyAngularRateWrtEi_deg_s_Roll/Pitch/Yaw` | °/s, inertial, body axes |
| `gravity_mps2` | `localGravity_ft_s2` (gravitation magnitude, no centrifugal term) | m/s² |
| `density_kgm3` | `airDensity_slug_ft3` | kg/m³ |
