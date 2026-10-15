"""Lamp stability of a still scene from a frame dump, for any build (the DesktopGL reference binaries included, which have
no --check-lamps): every lamp's energy, frame after frame, from display frames rendered in the linear measurement view.

    python3 -I tools/parity/lampstab.py FRAMES_DIR [LIMIT_PERCENT] [--skip N]

Capture the frames with the measurement view and a fixed exposure dark enough that no lamp core clips, on a scene that
does not move (the aircraft settled, flashing lights held):
    WingSim ... --sim-seconds 60 --still-lights --tonemap measurement --exposure 4 --frames 60 --dump-frames DIR
(--still-lights does not exist in the reference binaries: there, leave the flashing lights out of the view or switch the
strobes and beacon off with --set.)

Lamps are the local maxima of the per-pixel maximum over the first 8 frames after --skip (one TAA jitter cycle, so a
blinking lamp shows in some of them), at least 40 times the median and 4 times their 9 x 9 window's border. Each lamp's
energy is the sum of its 9 x 9 window in linear light (sRGB decoded); the report gives the largest frame-to-frame change
relative to the lamp's mean energy, per lamp, and fails (exit 1) when any lamp exceeds the limit (default 2 %). The
display frames also hold the scene around each lamp, which a still scene keeps still; Engine --check-lamps measures the
lamps' own layer in the HDR image instead (WingSim.Engine.Graphics.LampStabilityCheck).
"""
import glob
import sys

import numpy as np
from PIL import Image

RADIUS = 4
DETECTION = 8


def linear(path):
    a = np.asarray(Image.open(path).convert('RGB')).astype(np.float64) / 255.0
    a = np.where(a <= 0.04045, a / 12.92, ((a + 0.055) / 1.055) ** 2.4)
    return 0.2126 * a[..., 0] + 0.7152 * a[..., 1] + 0.0722 * a[..., 2]


def main():
    args = [a for a in sys.argv[1:]]
    skip = 0
    if '--skip' in args:
        i = args.index('--skip')
        skip = int(args[i + 1])
        del args[i:i + 2]
    files = sorted(glob.glob(args[0] + '/*.png'))[skip:]
    limit = float(args[1]) / 100 if len(args) > 1 else 0.02
    frames = [linear(f) for f in files]
    peak = np.max(frames[:DETECTION], axis=0)
    h, w = peak.shape
    floor = max(np.median(peak) * 40, 1e-3)
    lamps = []
    r = RADIUS
    for y in range(r, h - r):
        row = peak[y]
        for x in np.nonzero(row >= floor)[0]:
            if x < r or x >= w - r:
                continue
            v = peak[y, x]
            win = peak[y - 2:y + 3, x - 2:x + 3]
            if win.max() > v or (win == v).sum() > 1:
                continue
            border = np.concatenate([peak[y - r, x - r:x + r + 1], peak[y + r, x - r:x + r + 1],
                                     peak[y - r:y + r + 1, x - r], peak[y - r:y + r + 1, x + r]]).mean()
            if v >= 4 * border:
                lamps.append((v, x, y))
    lamps.sort(reverse=True)
    kept = []
    for v, x, y in lamps:
        if all(abs(x - kx) > 2 * r or abs(y - ky) > 2 * r for _, kx, ky in kept):
            kept.append((v, x, y))
    series = np.array([[f[y - r:y + r + 1, x - r:x + r + 1].sum() for _, x, y in kept] for f in frames[DETECTION:]])
    change = np.abs(np.diff(series, axis=0)).max(axis=0) / np.maximum(series.mean(axis=0), 1e-12)
    order = np.argsort(change)[::-1]
    print(f'{len(kept)} lamps over {len(series)} frames: worst change {change[order[0]] * 100:.2f} %, '
          f'p95 {np.percentile(change, 95) * 100:.2f} %, median {np.median(change) * 100:.2f} %, '
          f'{(change > limit).sum()} above {limit * 100:g} %')
    for k in order[:8]:
        _, x, y = kept[k]
        print(f'  lamp x {x} y {y}: mean {series[:, k].mean():.4f}, worst {change[k] * 100:.1f} %')
    sys.exit(1 if (change > limit).any() else 0)


if __name__ == '__main__':
    main()
