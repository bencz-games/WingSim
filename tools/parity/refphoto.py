"""Measures named regions of an image the same way for a real reference photograph and for a capture of the game, and
checks a capture against the photographs of its condition (data/cache/reference-photos, CLAUDE.md: the visual bar is
reality, never a previous build).

    python3 -I tools/parity/refphoto.py measure IMAGE NAME=X0,Y0,X1,Y1 [NAME=...] [--json OUT]
    python3 -I tools/parity/refphoto.py check CAPTURE_JSON PHOTO_JSON [PHOTO_JSON...] [--ratio A/B ...]

Boxes are in pixels, or in fractions of the width and height when every number is ≤ 1. Each region reports, in linear
light (the sRGB transfer undone): mean, median and the 5th/95th percentiles of the luminance Y (Rec. 709), the
contrast p95/p5, the CIE 1931 chromaticity x, y and the correlated colour temperature (McCamy 1992) of the mean colour,
the blue/red ratio, and the high-frequency energy (RMS of the luminance minus its 3-pixel box blur, relative to the
mean: "structure", e.g. fractus on a cloud base against a flat band). `check` compares the capture's ratios of region
means (and its chromaticities) with the range the photographs span (min..max, widened by --tolerance, default 15 %):
a JPEG's tone curve is not linear, so only ratios inside one image and chromaticities are compared, never absolute
levels, unless the photo carries EXIF exposure (the JSON then holds `ev100` and the absolute mean luminance
L = K·N²/(t·S) with K = 12.5 cd·s/m², for information). Exit status 1 when a ratio falls outside.
Needs numpy and Pillow.
"""
import json
import sys

import numpy as np
from PIL import Image


def linear_rgb(path):
    a = np.asarray(Image.open(path).convert('RGB')).astype(np.float64) / 255.0
    return np.where(a <= 0.04045, a / 12.92, ((a + 0.055) / 1.055) ** 2.4)


def box_of(spec, w, h):
    x0, y0, x1, y1 = (float(v) for v in spec.split(','))
    if max(x0, y0, x1, y1) <= 1.0:
        x0, x1, y0, y1 = x0 * w, x1 * w, y0 * h, y1 * h
    return int(round(x0)), int(round(y0)), int(round(x1)), int(round(y1))


def chromaticity(rgb):
    # Linear sRGB (D65) to XYZ.
    m = np.array([[0.4124, 0.3576, 0.1805], [0.2126, 0.7152, 0.0722], [0.0193, 0.1192, 0.9505]])
    x_, y_, z_ = m @ rgb
    s = x_ + y_ + z_
    if s <= 0:
        return float('nan'), float('nan'), float('nan')
    x, y = x_ / s, y_ / s
    n = (x - 0.3320) / (0.1858 - y)
    cct = 449 * n ** 3 + 3525 * n ** 2 + 6823.3 * n + 5520.33
    return x, y, cct


def region_stats(img, box):
    x0, y0, x1, y1 = box
    r = img[y0:y1, x0:x1]
    lum = 0.2126 * r[..., 0] + 0.7152 * r[..., 1] + 0.0722 * r[..., 2]
    mean_rgb = r.reshape(-1, 3).mean(0)
    x, y, cct = chromaticity(mean_rgb)
    p5, p50, p95 = np.percentile(lum, [5, 50, 95])
    k = 3
    if lum.shape[0] > 2 * k and lum.shape[1] > 2 * k:
        pad = np.pad(lum, 1, mode='edge')
        blur = sum(pad[dy:dy + lum.shape[0], dx:dx + lum.shape[1]] for dy in range(3) for dx in range(3)) / 9.0
        hf = float(np.sqrt(np.mean((lum - blur) ** 2)) / max(lum.mean(), 1e-9))
    else:
        hf = float('nan')
    return {
        'box': [x0, y0, x1, y1], 'mean': float(lum.mean()), 'median': float(p50), 'p5': float(p5), 'p95': float(p95),
        'contrast': float(p95 / max(p5, 1e-9)), 'x': float(x), 'y': float(y), 'cct': float(cct),
        'b_over_r': float(mean_rgb[2] / max(mean_rgb[0], 1e-9)), 'structure': hf,
    }


def measure(args):
    out = None
    if '--json' in args:
        i = args.index('--json')
        out = args[i + 1]
        del args[i:i + 2]
    path = args[0]
    img = linear_rgb(path)
    h, w = img.shape[:2]
    regions = {}
    for spec in args[1:]:
        name, box = spec.split('=', 1)
        regions[name] = region_stats(img, box_of(box, w, h))
    result = {'image': path, 'size': [w, h], 'regions': regions}
    for name, s in regions.items():
        print(f"{name:16s} Y mean {s['mean']:.4f} median {s['median']:.4f} p5 {s['p5']:.4f} p95 {s['p95']:.4f} "
              f"contrast {s['contrast']:.2f}  xy {s['x']:.4f},{s['y']:.4f}  CCT {s['cct']:.0f} K  b/r {s['b_over_r']:.3f}  "
              f"structure {s['structure']:.3f}")
    names = list(regions)
    for i, a in enumerate(names):
        for b in names[i + 1:]:
            print(f"  {a}/{b} = {regions[a]['mean'] / max(regions[b]['mean'], 1e-12):.3f}")
    if out:
        with open(out, 'w') as f:
            json.dump(result, f, indent=1)
    return 0


def check(args):
    tolerance = 0.15
    if '--tolerance' in args:
        i = args.index('--tolerance')
        tolerance = float(args[i + 1])
        del args[i:i + 2]
    ratios = []
    while '--ratio' in args:
        i = args.index('--ratio')
        ratios.append(args[i + 1].split('/'))
        del args[i:i + 2]
    with open(args[0]) as f:
        cap = json.load(f)['regions']
    photos = []
    for p in args[1:]:
        with open(p) as f:
            photos.append(json.load(f)['regions'])
    if not ratios:
        names = [n for n in cap if all(n in ph for ph in photos)]
        ratios = [(a, b) for i, a in enumerate(names) for b in names[i + 1:]]
    failed = 0
    for a, b in ratios:
        values = [ph[a]['mean'] / max(ph[b]['mean'], 1e-12) for ph in photos if a in ph and b in ph]
        if not values:
            print(f"{a}/{b}: no photograph has both regions")
            continue
        lo, hi = min(values) * (1 - tolerance), max(values) * (1 + tolerance)
        v = cap[a]['mean'] / max(cap[b]['mean'], 1e-12)
        ok = lo <= v <= hi
        failed += 0 if ok else 1
        print(f"{a}/{b}: capture {v:.3f}, photographs {min(values):.3f}..{max(values):.3f} (±{tolerance:.0%}) "
              f"-> {'within' if ok else 'OUTSIDE'}")
    for name in cap:
        cct = [ph[name]['cct'] for ph in photos if name in ph and np.isfinite(ph[name]['cct'])]
        if cct and np.isfinite(cap[name]['cct']):
            print(f"{name}: CCT capture {cap[name]['cct']:.0f} K, photographs {min(cct):.0f}..{max(cct):.0f} K")
    return 1 if failed else 0


def main():
    if len(sys.argv) < 3 or sys.argv[1] not in ('measure', 'check'):
        print(__doc__)
        return 2
    args = sys.argv[2:]
    return measure(args) if sys.argv[1] == 'measure' else check(args)


if __name__ == '__main__':
    sys.exit(main())
