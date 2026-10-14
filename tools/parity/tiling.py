"""Repetition in a cloud field: the strongest autocorrelation peak of a straight-down view away from the origin. A
field built from a repeating noise volume has an exact copy of itself one period away, which shows as a peak at that
lag (≈ 0.4 for the old shape lattice); a non-repeating field only has the noise floor (≈ 0.03–0.05).

    python3 -I tools/parity/tiling.py IMAGE.png [X0 Y0 X1 Y1] [MIN_LAG]

Take the image looking straight down, where the frame is a scaled map of the layer, e.g. (Vulkan build):

    WingSim --position -23.0,-46.0,60000,90 --weather scattered --camera orbit --orbit 0,89.5,3000 --fov 100 \
        --no-hud --date 2026-10-11 --time 12:00 --frames 120 --screenshot top.png

The luminance is high-passed (minus a Gaussian blur, σ 8 px) so the cloud/gap pattern counts and the brightness
gradients do not, and the autocorrelation is normalised by the overlap at each lag. Prints the highest value outside
MIN_LAG px of the origin (default 40, beyond one cloud) and its lag, and the 99.9th percentile as the noise floor.
Needs numpy and Pillow.
"""
import sys

import numpy as np
from PIL import Image


def blur(a, s):
    k = np.exp(-0.5 * (np.arange(-3 * s, 3 * s + 1) / s) ** 2)
    k /= k.sum()
    p = np.pad(a, 3 * s, mode='reflect')
    p = np.apply_along_axis(lambda r: np.convolve(r, k, 'same'), 1, p)
    p = np.apply_along_axis(lambda r: np.convolve(r, k, 'same'), 0, p)
    return p[3 * s:-3 * s, 3 * s:-3 * s]


img = np.asarray(Image.open(sys.argv[1]).convert('L')).astype(float)
x0, y0, x1, y1 = map(int, sys.argv[2:6]) if len(sys.argv) >= 6 else (0, 0, img.shape[1], img.shape[0])
min_lag = int(sys.argv[6]) if len(sys.argv) > 6 else 40
a = img[y0:y1, x0:x1]
a = a - blur(a, 8)
a = (a - a.mean()) / (a.std() + 1e-9)
h, w = a.shape
f = np.fft.fft2(a, s=(2 * h, 2 * w))
ac = np.fft.fftshift(np.fft.ifft2(f * np.conj(f)).real)
ones = np.fft.fft2(np.ones_like(a), s=(2 * h, 2 * w))
overlap = np.fft.fftshift(np.fft.ifft2(ones * np.conj(ones)).real)
ac = ac / np.maximum(overlap, 1.0)
ac /= ac[h, w]
yy, xx = np.mgrid[0:2 * h, 0:2 * w]
dy, dx = yy - h, xx - w
# Lags beyond MIN_LAG with at least a quarter of the region overlapping.
mask = (dx * dx + dy * dy > min_lag * min_lag) & (np.abs(dx) < w * 0.5) & (np.abs(dy) < h * 0.5)
k = int(np.argmax(np.where(mask, ac, -9.0)))
ky, kx = np.unravel_index(k, ac.shape)
print(f"peak autocorrelation {ac[ky, kx]:.3f} at lag ({kx - w}, {ky - h}) px; noise floor (99.9 %) {np.percentile(ac[mask], 99.9):.3f}")
