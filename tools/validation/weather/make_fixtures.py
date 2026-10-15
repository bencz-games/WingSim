#!/usr/bin/env python3
"""Versioned test fixtures of the 4D weather field (research 14, spec B1 §6).

Three sets, all from public-domain NOAA data (US Government work, 17 U.S.C. §105), each written with a README:

  packing   tests/WingSim.Tests/Fixtures/Weather/Gfs/packing-*.grib2 (+ .f32 reference values)
            One real GFS 0.25° TMP 500 hPa message (AWS Open Data, NCEP's own packing, template 5.3) cropped to
            48 x 40 points and re-encoded by ecCodes as simple (5.0), complex (5.2), complex with spatial differencing
            (5.3), CCSDS (5.42) and simple with a bitmap. The .f32 files are ecCodes' decoded values (little-endian
            float32, NaN = missing): WingSim's own decoder must match them within the packing precision.
  corridor  tests/WingSim.Tests/Fixtures/Weather/Gfs/corridor-<cycle>-f<FFF>.grib2
            NOMADS grib-filter subsets (NCEP's server-side output, simple packing) of a 1 000 km corridor from
            25.5 S to 14 S along 48.5-45.5 W (Sao Paulo to Brasilia): the levels and variables WingSim downloads,
            two forecast hours, for the field and continuity tests.
  igra      tests/WingSim.Tests/Fixtures/Weather/Igra/: radiosonde ascents from IGRA v2 (NOAA NCEI) and, for each,
            the GFS 0.25° analysis (f000) and the 6-hour forecast of the previous cycle (f006) valid at the launch time,
            cropped to ±0.75° (Brazil) or ±1.5° (Pittsburgh) around the station (AWS Open Data .idx byte ranges, re-encoded by ecCodes as
            template 5.3).

ecCodes (Apache-2.0) is used here only as an independent tool to crop and to produce reference values; WingSim does not
link it. Needs: python3 with numpy and eccodes (pip install eccodes eccodeslib). Downloads are cached in
data/cache/validation/weather/ (git-ignored).

Usage: python3 -I tools/validation/weather/make_fixtures.py [--repo REPO] {packing,corridor,igra,all}
"""

import argparse
import io
import os
import sys
import time
import urllib.request
import zipfile

import eccodes
import numpy as np

AWS = "https://noaa-gfs-bdp-pds.s3.amazonaws.com"
NOMADS = "https://nomads.ncep.noaa.gov/cgi-bin/filter_gfs_0p25.pl"
IGRA = "https://www.ncei.noaa.gov/data/integrated-global-radiosonde-archive/access/data-y2d"
AGENT = "WingSim/0.1 (open-source flight simulator; github.com/bencz-games/WingSim) fixture builder"

# The isobaric levels and variables WingSim's GFS source requests (Simulation/Weather/GfsFieldSource).
LEVELS_HPA = [1000, 975, 950, 925, 900, 850, 800, 750, 700, 650, 600, 550, 500, 450, 400, 350, 300, 250, 200, 150, 100]
LEVEL_VARS = ["HGT", "TMP", "SPFH", "UGRD", "VGRD", "DZDT"]
SURFACE = {"PRES": "surface", "HGT": "surface", "PRMSL": "mean_sea_level", "TMP": "2_m_above_ground",
           "SPFH": "2_m_above_ground", "UGRD": "10_m_above_ground", "VGRD": "10_m_above_ground", "HPBL": "surface",
           "GUST": "surface"}

# IGRA validation: the three stations, the four synoptic times (Brazilian summer/winter, 00 and 12 UTC) and the levels
# around the 850-300 hPa band of the acceptance (one level beyond each end to bracket the soundings).
# Station: (lat, lon, crop half-size in degrees: the balloon drifts ~100 km downwind in a winter jet).
STATIONS = {"BRM00083779": (-23.5000, -46.6333, 0.75), "BRM00083746": (-22.8167, -43.2500, 0.75), "USM00072520": (40.5167, -80.2167, 1.5)}
IGRA_TIMES = ["2026011600", "2026011612", "2026071600", "2026071612"]
IGRA_LEVELS = [925, 900, 850, 800, 750, 700, 650, 600, 550, 500, 450, 400, 350, 300, 250]
IGRA_VARS = ["HGT", "TMP", "SPFH", "UGRD", "VGRD"]


def fetch(url, path, byte_range=None):
    if os.path.exists(path) and os.path.getsize(path) > 0:
        return open(path, "rb").read()
    os.makedirs(os.path.dirname(path), exist_ok=True)
    req = urllib.request.Request(url, headers={"User-Agent": AGENT})
    if byte_range:
        req.add_header("Range", "bytes=%d-%d" % byte_range)
    for attempt in range(5):
        try:
            with urllib.request.urlopen(req, timeout=180) as r:
                data = r.read()
            break
        except OSError:  # transient DNS or connection failures: retry a few times
            if attempt == 4:
                raise
            time.sleep(10 * (attempt + 1))
    with open(path, "wb") as f:
        f.write(data)
    return data


def idx_ranges(idx_text, wanted):
    """Byte ranges of the messages named in wanted (set of 'VAR:level' strings) from a NOAA .idx inventory."""
    lines = [l.split(":") for l in idx_text.strip().splitlines()]
    out = {}
    for i, p in enumerate(lines):
        key = p[3] + ":" + p[4]
        if key in wanted:
            start = int(p[1])
            end = int(lines[i + 1][1]) - 1 if i + 1 < len(lines) else None
            out[key] = (start, end)
    return out


def crop_message(handle, lat_s, lat_n, lon_w, lon_e, packing):
    """A new GRIB2 message holding handle's values inside the box (0.25 deg grid, north to south rows)."""
    ni, nj = eccodes.codes_get(handle, "Ni"), eccodes.codes_get(handle, "Nj")
    la1 = eccodes.codes_get(handle, "latitudeOfFirstGridPointInDegrees")
    lo1 = eccodes.codes_get(handle, "longitudeOfFirstGridPointInDegrees")
    d = eccodes.codes_get(handle, "iDirectionIncrementInDegrees")
    vals = eccodes.codes_get_values(handle).reshape(nj, ni)
    j0 = int(round((la1 - lat_n) / d))
    j1 = int(round((la1 - lat_s) / d))
    i0 = int(round(((lon_w - lo1) % 360) / d))
    i1 = i0 + int(round((lon_e - lon_w) / d))
    cols = [(i % ni) for i in range(i0, i1 + 1)]
    sub = vals[j0:j1 + 1, cols]
    new = eccodes.codes_clone(handle)
    eccodes.codes_set(new, "packingType", "grid_simple")  # repack below after the grid change
    eccodes.codes_set(new, "Ni", sub.shape[1])
    eccodes.codes_set(new, "Nj", sub.shape[0])
    eccodes.codes_set(new, "latitudeOfFirstGridPointInDegrees", la1 - j0 * d)
    eccodes.codes_set(new, "longitudeOfFirstGridPointInDegrees", (lo1 + i0 * d) % 360)
    eccodes.codes_set(new, "latitudeOfLastGridPointInDegrees", la1 - j1 * d)
    eccodes.codes_set(new, "longitudeOfLastGridPointInDegrees", (lo1 + i1 * d) % 360)
    eccodes.codes_set_values(new, sub.ravel())
    if packing != "grid_simple":
        eccodes.codes_set(new, "packingType", packing)
        eccodes.codes_set_values(new, sub.ravel())
    return new


def write_reference(handle, path):
    eccodes.codes_set(handle, "missingValue", 9.999e20)
    v = eccodes.codes_get_values(handle).astype(np.float64)
    v[v == 9.999e20] = np.nan
    v.astype("<f4").tofile(path)


def packing(repo, cache):
    out = os.path.join(repo, "tests/WingSim.Tests/Fixtures/Weather/Gfs")
    os.makedirs(out, exist_ok=True)
    cycle = "2026101400"
    base = f"{AWS}/gfs.{cycle[:8]}/{cycle[8:]}/atmos/gfs.t{cycle[8:]}z.pgrb2.0p25.f000"
    idx = fetch(base + ".idx", os.path.join(cache, "aws", cycle, "f000.idx")).decode()
    r = idx_ranges(idx, {"TMP:500 mb"})["TMP:500 mb"]
    raw = fetch(base, os.path.join(cache, "aws", cycle, "f000_TMP_500mb.grib2"), r)
    handle = eccodes.codes_new_from_message(raw)
    for name, pk in [("simple", "grid_simple"), ("complex", "grid_complex"),
                     ("complex-spatial", "grid_complex_spatial_differencing"), ("ccsds", "grid_ccsds")]:
        c = crop_message(handle, -30.0, -20.25, -52.0, -40.25, pk)
        msg = eccodes.codes_get_message(c)
        open(os.path.join(out, f"packing-{name}.grib2"), "wb").write(msg)
        write_reference(eccodes.codes_new_from_message(msg), os.path.join(out, f"packing-{name}.f32"))
        print(name, eccodes.codes_get(c, "packingType"), len(msg), "bytes")
    # Bitmap: every 7th point missing.
    c = crop_message(handle, -30.0, -20.25, -52.0, -40.25, "grid_simple")
    v = eccodes.codes_get_values(c)
    eccodes.codes_set(c, "bitmapPresent", 1)
    eccodes.codes_set(c, "missingValue", 9999.0)
    v[::7] = 9999.0
    eccodes.codes_set_values(c, v)
    msg = eccodes.codes_get_message(c)
    open(os.path.join(out, "packing-bitmap.grib2"), "wb").write(msg)
    write_reference(eccodes.codes_new_from_message(msg), os.path.join(out, "packing-bitmap.f32"))
    print("bitmap", len(msg), "bytes")


def nomads_url(cycle, fhour, south, north, west, east):
    q = [f"dir=%2Fgfs.{cycle[:8]}%2F{cycle[8:]}%2Fatmos", f"file=gfs.t{cycle[8:]}z.pgrb2.0p25.f{fhour:03d}"]
    for v in sorted(set(LEVEL_VARS) | set(SURFACE)):
        q.append(f"var_{v}=on")
    for p in LEVELS_HPA:
        q.append(f"lev_{p}_mb=on")
    for lev in sorted(set(SURFACE.values())):
        q.append(f"lev_{lev}=on")
    q += ["subregion=", f"leftlon={west}", f"rightlon={east}", f"toplat={north}", f"bottomlat={south}"]
    return NOMADS + "?" + "&".join(q)


def corridor(repo, cache, cycle):
    out = os.path.join(repo, "tests/WingSim.Tests/Fixtures/Weather/Gfs")
    os.makedirs(out, exist_ok=True)
    for fh in (0, 1):
        url = nomads_url(cycle, fh, -25.5, -14.0, -48.5, -45.5)
        data = fetch(url, os.path.join(cache, "nomads", cycle, f"corridor-f{fh:03d}.grib2"))
        path = os.path.join(out, f"corridor-{cycle}-f{fh:03d}.grib2")
        open(path, "wb").write(data)
        print(path, len(data), "bytes")
        # ecCodes' reading of every message: identification and three values (first, middle, last grid point).
        rows = ["index,discipline,category,number,surface,level,ni,nj,lat1,lon1,step_h,v_first,v_mid,v_last"]
        with open(path, "rb") as f:
            i = 0
            while True:
                h = eccodes.codes_grib_new_from_file(f)
                if h is None:
                    break
                v = eccodes.codes_get_values(h)
                g = lambda k: eccodes.codes_get(h, k)
                rows.append(",".join(str(x) for x in [
                    i, g("discipline"), g("parameterCategory"), g("parameterNumber"), eccodes.codes_get_long(h, "typeOfFirstFixedSurface"),
                    g("scaledValueOfFirstFixedSurface") * 10.0 ** -g("scaleFactorOfFirstFixedSurface"), g("Ni"), g("Nj"),
                    g("latitudeOfFirstGridPointInDegrees"), g("longitudeOfFirstGridPointInDegrees"), g("forecastTime"),
                    repr(float(v[0])), repr(float(v[len(v) // 2])), repr(float(v[-1]))]))
                eccodes.codes_release(h)
                i += 1
        open(path.replace(".grib2", ".ref.csv"), "w").write("\n".join(rows) + "\n")


def igra(repo, cache):
    out = os.path.join(repo, "tests/WingSim.Tests/Fixtures/Weather/Igra")
    os.makedirs(out, exist_ok=True)
    wanted = {f"{v}:{p} mb" for v in IGRA_VARS for p in IGRA_LEVELS}
    for valid in IGRA_TIMES:
        y, m, d, h = int(valid[:4]), int(valid[4:6]), int(valid[6:8]), int(valid[8:])
        import datetime as dt
        t = dt.datetime(y, m, d, h)
        for lead in (0, 6):
            c = t - dt.timedelta(hours=lead)
            cycle = c.strftime("%Y%m%d%H")
            base = f"{AWS}/gfs.{cycle[:8]}/{cycle[8:]}/atmos/gfs.t{cycle[8:]}z.pgrb2.0p25.f{lead:03d}"
            idx = fetch(base + ".idx", os.path.join(cache, "aws", cycle, f"f{lead:03d}.idx")).decode()
            ranges = idx_ranges(idx, wanted)
            missing = wanted - set(ranges)
            if missing:
                raise SystemExit(f"{base}: missing {sorted(missing)}")
            crops = {s: [] for s in STATIONS}
            for key, rng in sorted(ranges.items()):
                fname = key.replace(":", "_").replace(" ", "")
                raw = fetch(base, os.path.join(cache, "aws", cycle, f"f{lead:03d}_{fname}.grib2"), rng)
                handle = eccodes.codes_new_from_message(raw)
                for s, (lat, lon, half) in STATIONS.items():
                    la = round(lat * 4) / 4
                    lo = round(lon * 4) / 4
                    c2 = crop_message(handle, la - half, la + half, lo - half, lo + half, "grid_complex_spatial_differencing")
                    crops[s].append(eccodes.codes_get_message(c2))
                    eccodes.codes_release(c2)
                eccodes.codes_release(handle)
            for s, msgs in crops.items():
                path = os.path.join(out, f"gfs-{valid}-f{lead:03d}-{s}.grib2")
                open(path, "wb").write(b"".join(msgs))
                print(path, sum(len(x) for x in msgs), "bytes")
    # The soundings at those times, raw IGRA v2 records (header + levels).
    for s in STATIONS:
        z = fetch(f"{IGRA}/{s}-data-beg2026.txt.zip", os.path.join(cache, "igra", f"{s}-data-beg2026.txt.zip"))
        text = zipfile.ZipFile(io.BytesIO(z)).read(f"{s}-data.txt").decode()
        lines = text.splitlines()
        keep = []
        i = 0
        while i < len(lines):
            hdr = lines[i]
            n = int(hdr[32:36])
            key = hdr[13:17] + hdr[18:20] + hdr[21:23] + hdr[24:26]
            if key in IGRA_TIMES:
                keep += lines[i:i + n + 1]
            i += n + 1
        path = os.path.join(out, f"{s}-2026.txt")
        open(path, "w").write("\n".join(keep) + "\n")
        print(path, len(keep), "lines")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", default=os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "..")))
    ap.add_argument("--cycle", default="2026101400", help="NOMADS cycle of the corridor set (NOMADS keeps ~10 days)")
    ap.add_argument("what", choices=["packing", "corridor", "igra", "all"])
    a = ap.parse_args()
    cache = os.path.join(a.repo, "data", "cache", "validation", "weather")
    if a.what in ("packing", "all"):
        packing(a.repo, cache)
    if a.what in ("corridor", "all"):
        corridor(a.repo, cache, a.cycle)
    if a.what in ("igra", "all"):
        igra(a.repo, cache)


if __name__ == "__main__":
    sys.exit(main())
