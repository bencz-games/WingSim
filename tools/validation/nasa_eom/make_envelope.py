#!/usr/bin/env python3
"""Reference envelopes of the NASA TM-2015-218675 atmospheric EOM check cases 1-3 (research 14, spec A0 §2.6).

Murri, Jackson, Shelton, "Check-Cases for Verification of 6-Degree-of-Freedom Flight Vehicle Simulations",
NASA/TM-2015-218675 (NESC-RP-12-00770), 2015. Data: https://nescacademy.nasa.gov/flightsim/2015 (US Government
work, 17 U.S.C. §105: public domain in the US).

For each case the script downloads the dataset ZIP (once, into data/cache/validation/nasa_eom/), reads the CSV of
every participating simulation, keeps the samples at multiples of 0.1 s (10 Hz), converts to SI and writes
tests/WingSim.Tests/Data/NasaEom2015/Atmos_0N_envelope.csv with, per variable, the median of the simulations and the
deviations of the lowest and highest simulation from it: min = median + lo, max = median + hi. Angles are differenced
on the circle (wrapped to ±180°), so a yaw that one tool reports as 179° and another as −181° does not blow the
envelope up. The tests run offline from those files.

Usage: python3 -I tools/validation/nasa_eom/make_envelope.py [--repo REPO]
"""

import argparse
import csv
import io
import math
import os
import statistics
import sys
import urllib.request
import zipfile
from datetime import date

BASE = "https://nescacademy.nasa.gov/src/flightsim/Datasets/"
CASES = {
    1: "Atmos_01_DroppedSphere.zip",
    2: "Atmos_02_TumblingBrickNoDamping.zip",
    3: "Atmos_03_TumblingBrickDamping.zip",
}

FT = 0.3048
SLUG_FT3 = 14.59390294 / FT ** 3  # slug/ft³ → kg/m³

# (NESC output name, WingSim column name, scale to SI, is an angle in degrees)
VARIABLES = [
    ("gePosition_ft_X", "ecef_x_m", FT, False),
    ("gePosition_ft_Y", "ecef_y_m", FT, False),
    ("gePosition_ft_Z", "ecef_z_m", FT, False),
    ("altitudeMsl_ft", "altitude_m", FT, False),
    ("latitude_deg", "latitude_deg", 1.0, False),
    ("longitude_deg", "longitude_deg", 1.0, False),
    ("feVelocity_ft_s_X", "v_north_mps", FT, False),
    ("feVelocity_ft_s_Y", "v_east_mps", FT, False),
    ("feVelocity_ft_s_Z", "v_down_mps", FT, False),
    ("eulerAngle_deg_Yaw", "yaw_deg", 1.0, True),
    ("eulerAngle_deg_Pitch", "pitch_deg", 1.0, True),
    ("eulerAngle_deg_Roll", "roll_deg", 1.0, True),
    ("bodyAngularRateWrtEi_deg_s_Roll", "p_inertial_dps", 1.0, False),
    ("bodyAngularRateWrtEi_deg_s_Pitch", "q_inertial_dps", 1.0, False),
    ("bodyAngularRateWrtEi_deg_s_Yaw", "r_inertial_dps", 1.0, False),
    ("localGravity_ft_s2", "gravity_mps2", FT, False),
    ("airDensity_slug_ft3", "density_kgm3", SLUG_FT3, False),
]

SAMPLES = 301  # 0 .. 30 s at 10 Hz


def wrap180(a):
    return (a + 180.0) % 360.0 - 180.0


def fetch(cache, name):
    path = os.path.join(cache, name)
    if not os.path.exists(path):
        os.makedirs(cache, exist_ok=True)
        print(f"downloading {BASE + name}", file=sys.stderr)
        with urllib.request.urlopen(BASE + name, timeout=300) as response, open(path + ".part", "wb") as out:
            out.write(response.read())
        os.replace(path + ".part", path)
    return path


def read_simulations(zip_path):
    """{sim name: {variable: [value or None per 10 Hz sample]}} from every CSV in the archive."""
    sims = {}
    with zipfile.ZipFile(zip_path) as archive:
        for info in sorted(archive.infolist(), key=lambda i: i.filename):
            name = info.filename
            if not name.endswith(".csv") or "__MACOSX" in name:
                continue
            rows = list(csv.reader(io.TextIOWrapper(archive.open(info), encoding="utf-8")))
            header = rows[0]
            column = {}
            for i, h in enumerate(header):
                column.setdefault(h.strip(), i)  # one export repeats a column: keep the first
            series = {v[0]: [None] * SAMPLES for v in VARIABLES}
            for row in rows[1:]:
                if not row:
                    continue
                t = float(row[column["time"]])
                k = round(t * 10)
                if abs(t - k * 0.1) > 1e-4 or not 0 <= k < SAMPLES:
                    continue  # one simulation writes at 100 Hz (float32 times)
                for nesc, _, _, _ in VARIABLES:
                    if nesc in column and column[nesc] < len(row) and row[column[nesc]].strip():
                        series[nesc][k] = float(row[column[nesc]])
            sims[os.path.basename(name)] = series
    return sims


def envelope(sims, case, out_path, zip_name):
    names = sorted(sims)
    lines = [
        f"# NASA TM-2015-218675 atmospheric check case {case} ({zip_name}): envelope of the published simulations",
        f"# simulations: {' '.join(names)}",
        f"# source: {BASE + zip_name} (US Government work, public domain); generated {date.today().isoformat()} by "
        "tools/validation/nasa_eom/make_envelope.py",
        "# per variable: median of the simulations, and lo/hi = deviation of the lowest/highest from the median "
        "(min = median + lo, max = median + hi); angles differenced on the circle; SI units, angles in degrees",
    ]
    header = ["time_s"]
    for _, col, _, _ in VARIABLES:
        header += [col, col + "_lo", col + "_hi"]
    lines.append(",".join(header))
    for k in range(SAMPLES):
        fields = [f"{k * 0.1:.1f}"]
        for nesc, _, scale, angle in VARIABLES:
            values = [sims[n][nesc][k] * scale for n in names if sims[n][nesc][k] is not None]
            if not values:
                fields += ["", "", ""]
                continue
            if angle:
                # Median on the circle: the value that minimises the largest wrapped deviation is overkill here;
                # take the median of the values unwrapped around the first one.
                ref = values[0]
                unwrapped = [ref + wrap180(v - ref) for v in values]
                med = statistics.median(unwrapped)
                devs = [wrap180(v - med) for v in unwrapped]
                med = wrap180(med)
            else:
                med = statistics.median(values)
                devs = [v - med for v in values]
            fields += [f"{med:.12g}", f"{min(devs):.4g}", f"{max(devs):.4g}"]
        lines.append(",".join(fields))
    with open(out_path, "w", newline="\n") as f:
        f.write("\n".join(lines) + "\n")
    print(f"{out_path}: {len(names)} simulations, {os.path.getsize(out_path) // 1024} kB", file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--repo", default=os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "..")))
    args = parser.parse_args()
    cache = os.path.join(args.repo, "data", "cache", "validation", "nasa_eom")
    out_dir = os.path.join(args.repo, "tests", "WingSim.Tests", "Data", "NasaEom2015")
    os.makedirs(out_dir, exist_ok=True)
    for case, zip_name in CASES.items():
        sims = read_simulations(fetch(cache, zip_name))
        envelope(sims, case, os.path.join(out_dir, f"Atmos_0{case}_envelope.csv"), zip_name)


if __name__ == "__main__":
    main()
