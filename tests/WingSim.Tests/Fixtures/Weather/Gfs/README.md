# GFS fixtures (research 14 B1)

Built by `tools/validation/weather/make_fixtures.py` (`packing`, `corridor`). Source: NOAA/NCEP Global Forecast System
0.25°, a US Government work in the public domain (17 U.S.C. §105); NOAA asks for attribution ("NOAA/NCEP GFS") and
that no endorsement be implied.

| File | What | Origin |
|---|---|---|
| `corridor-2026101400-f000.grib2`, `-f001.grib2` | 25.5 S–14 S × 48.5 W–45.5 W (São Paulo to Brasília, 47 × 13 points), cycle 2026-10-14 00 UTC, analysis and +1 h: HGT, TMP, SPFH, UGRD, VGRD, DZDT on 21 levels (1000–100 hPa), PRES/HGT/HPBL/GUST at the surface, PRMSL, TMP/SPFH at 2 m, UGRD/VGRD at 10 m (and NCEP's skin temperature, which the filter adds) | NOMADS grib filter, exactly as the server sent it (simple packing, template 5.0) |
| `corridor-…​.ref.csv` | every message's identification and three values as ecCodes 2.50 decodes them | ecCodes (Apache-2.0, used as an independent tool only) |
| `packing-{simple,complex,complex-spatial,ccsds,bitmap}.grib2` | one real GFS TMP 500 hPa message (AWS Open Data, NCEP's own template 5.3), cropped to 48 × 40 points and re-encoded by ecCodes with templates 5.0, 5.2, 5.3, 5.42 and 5.0 with a bitmap (every 7th point missing) | AWS `noaa-gfs-bdp-pds`, cycle 2026-10-14 00 UTC |
| `packing-*.f32` | ecCodes' decoded values of the same files (little-endian float32, NaN = missing) | ecCodes |

Also checked by hand (not versioned, too large): WingSim's decoder against ecCodes on a full global GFS message (NCEP
template 5.3, 1440 × 721) and a full ECMWF Open Data message (CCSDS, template 5.42): identical values, 15 ms and 50 ms.
