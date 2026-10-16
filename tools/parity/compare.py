"""Compare two capture sets (tools/parity/capture.sh): images, check metrics and GPU time per section. The no-regression
check of a rendering change: REFERENCE is the previous main's set, never a target (the target is the real reference
photographs, tools/parity/refphoto.py).

    python3 -I tools/parity/compare.py REFERENCE CANDIDATE [--noise NOISE_DIR_A NOISE_DIR_B]

For every scene present in both sets:
  - image difference in 8-bit levels (max over RGB): mean, p99, p99.9 and the share of pixels > 8 levels, and an
    amplified difference image CANDIDATE/diff/<scene>.png to inspect;
  - the check lines of the logs (flicker ppm, ghosts, haze %, night colour K, exposure EV, ColorChecker dE00) side by
    side;
  - GPU ms per section (the 'GPU ms (mean):' line), candidate minus reference.
The run-to-run noise floor of the reference is the bench-clear vs bench-clear-2 (and fog) pair of the same set:
an image difference below it is "equal" (research 12 §9.3).
Needs numpy and Pillow.
"""
import os
import re
import sys

import numpy as np
from PIL import Image

CHECK_PATTERNS = [
    ("flicker ppm", r"Flicker check \w+: ([\d.]+) ppm"),
    ("ghosts mean", r"Ghost check .*?mean ([\d.]+)"),
    ("ghosts max", r"Ghost check .*?max ([\d.]+) per frame"),
    ("haze %", r"Haze check \w+: .*difference ([\d.]+) %"),
    ("night K", r"Night colour check \w+: .* at ([\d.]+) K"),
    ("lamp worst %", r"Lamp stability .*?worst frame-to-frame energy change ([\d.]+) %"),
    ("EV100", r"Exposure: metered EV100 (-?[\d.]+)"),
    ("frame GPU ms", r"GPU ms \(mean\): Frame ([\d.]+)"),
]


def image_stats(a_path, b_path, diff_path=None):
    a = np.asarray(Image.open(a_path).convert("RGB")).astype(np.int16)
    b = np.asarray(Image.open(b_path).convert("RGB")).astype(np.int16)
    if a.shape != b.shape:
        return None
    d = np.abs(a - b).max(axis=2)
    if diff_path:
        os.makedirs(os.path.dirname(diff_path), exist_ok=True)
        Image.fromarray(np.clip(d * 8, 0, 255).astype(np.uint8)).save(diff_path)
    return d.mean(), np.percentile(d, 99), np.percentile(d, 99.9), (d > 8).mean() * 100


def read(path):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return f.read()
    except OSError:
        return ""


def checks(log, report=""):
    out = {}
    for name, pattern in CHECK_PATTERNS:
        m = re.search(pattern, log)
        if m:
            out[name] = float(m.group(1))
    # ColorChecker report (<scene>.md): mean dE00 of the measurement view and of the default transform.
    sections = re.split(r"\n## ", report)
    for title, label in (("Measurement view", "dE00 measurement"), ("Default:", "dE00 default")):
        for sec in sections:
            m = re.search(r"Mean ΔE00 ([\d.]+)", sec)
            if sec.startswith(title) and m:
                out[label] = float(m.group(1))
    return out


def hatch(cand):
    """The terrain-pass scenes' curtain box (tools/parity/hatch.py), when they are in the candidate set."""
    sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
    import hatch as h  # noqa: E402 (the sibling tool)
    for scene in ('terrain-pass', 'terrain-pass-smaa'):
        path = os.path.join(cand, scene + '.png')
        if os.path.exists(path):
            rows, cols = h.alternation(path, h.TERRAIN_PASS_BOX)
            print(f'  {scene:22s} hatch rows {rows:.3f} cols {cols:.3f} (TAA / SMAA: 2.4 with the curtain, 1.1–1.2 without)')


def gpu_sections(log):
    m = re.search(r"GPU ms \(mean\): (.*)", log)
    if not m:
        return {}
    return {k: float(v) for k, v in re.findall(r"(\w+) ([\d.]+)", m.group(1))}


def main():
    ref, cand = sys.argv[1], sys.argv[2]
    scenes = sorted(f[:-4] for f in os.listdir(ref) if f.endswith(".png") and os.path.exists(os.path.join(cand, f)))
    print("Noise floor (reference against itself):")
    for a, b in (("bench-clear", "bench-clear-2"), ("bench-fog", "bench-fog-2")):
        pa, pb = os.path.join(ref, a + ".png"), os.path.join(ref, b + ".png")
        if os.path.exists(pa) and os.path.exists(pb):
            s = image_stats(pa, pb)
            print(f"  {a:24s} mean {s[0]:6.3f}  p99 {s[1]:5.1f}  p99.9 {s[2]:5.1f}  >8 {s[3]:7.4f} %")
    print()
    print(f"{'scene':24s} {'mean':>7s} {'p99':>6s} {'p99.9':>6s} {'>8 %':>8s}   checks (reference -> candidate)")
    for scene in scenes:
        s = image_stats(os.path.join(ref, scene + ".png"), os.path.join(cand, scene + ".png"),
                        os.path.join(cand, "diff", scene + ".png"))
        cr = checks(read(os.path.join(ref, scene + ".log")), read(os.path.join(ref, scene + ".md")))
        cc = checks(read(os.path.join(cand, scene + ".log")), read(os.path.join(cand, scene + ".md")))
        text = "  ".join(f"{k} {cr[k]:g} -> {cc.get(k, float('nan')):g}" for k in cr)
        if s is None:
            print(f"{scene:24s} size differs   {text}")
        else:
            print(f"{scene:24s} {s[0]:7.3f} {s[1]:6.1f} {s[2]:6.1f} {s[3]:8.4f}   {text}")
    print()
    print("Curtain beside silhouettes (terrain-pass):")
    hatch(cand)
    print()
    print("GPU ms per section, candidate - reference (benchmark scenes):")
    for scene in scenes:
        gr, gc = gpu_sections(read(os.path.join(ref, scene + ".log"))), gpu_sections(read(os.path.join(cand, scene + ".log")))
        if not gr or not gc:
            continue
        parts = [f"{k} {gc[k] - gr[k]:+.2f}" for k in gr if k in gc and (abs(gc[k] - gr[k]) >= 0.05 or k == "Frame")]
        print(f"  {scene:22s} " + "  ".join(parts))


if __name__ == "__main__":
    main()
