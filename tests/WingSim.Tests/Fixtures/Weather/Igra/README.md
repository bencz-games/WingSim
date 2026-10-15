# Radiosonde validation fixtures (research 14 B1 §6)

Built by `tools/validation/weather/make_fixtures.py igra`. Both sources are US Government works in the public domain.

| File | What | Origin |
|---|---|---|
| `<station>-2026.txt` | the IGRA v2 records (header + levels, fixed-width format of the IGRA v2 data description) of the ascents at 2026-01-16 00/12 UTC and 2026-07-16 00/12 UTC | NOAA NCEI Integrated Global Radiosonde Archive v2, `data-y2d/<station>-data-beg2026.txt.zip` |
| `gfs-<yyyyMMddHH>-f000-<station>.grib2` | the GFS 0.25° analysis valid at that time | AWS Open Data `noaa-gfs-bdp-pds` (byte ranges of the `.idx`) |
| `gfs-<yyyyMMddHH>-f006-<station>.grib2` | the previous cycle's 6-hour forecast valid at that time | idem |

The GFS files hold HGT, TMP, UGRD and VGRD on the 15 levels 925–250 hPa, cropped by ecCodes to 5 × 5 points
(± 0.5°) around the station and re-encoded with template 5.3 (complex packing with spatial differencing).

Stations: `BRM00083779` São Paulo/Campo de Marte (SBMT, 23.50 S 46.63 W, 722 m), `BRM00083746` Rio de Janeiro/Galeão
(SBGL, 22.82 S 43.25 W, 6 m; no ascents in mid-January 2026), `USM00072520` Pittsburgh (PIT, 40.52 N 80.22 W, 361 m).
The University of Wyoming archive was used only to look at the same soundings by hand (its terms are not explicit).
