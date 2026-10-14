"""Fine banding in a region of a screenshot: the energy of the luminance in the band of periods 3–8 px (radial FFT).
Thin parallel bands on cloud tops (the march's step shells) put their energy there; smooth cloud shading and edges
mostly do not. Compare the same region of the same scene between two images (a candidate and the reference capture).

    python3 -I tools/parity/banding.py IMAGE.png X0 Y0 X1 Y1 [PERIOD_MIN PERIOD_MAX]

Prints the band's RMS amplitude in 8-bit levels (the square root of its share of the power spectrum of the windowed,
mean-removed luminance) and its share of the total variance. Needs numpy and Pillow.
"""
import sys

import numpy as np
from PIL import Image

img = np.asarray(Image.open(sys.argv[1]).convert('L')).astype(float)
x0, y0, x1, y1 = map(int, sys.argv[2:6])
pmin = float(sys.argv[6]) if len(sys.argv) > 6 else 3.0
pmax = float(sys.argv[7]) if len(sys.argv) > 7 else 8.0
a = img[y0:y1, x0:x1]
a = a - a.mean()
h, w = a.shape
window = np.outer(np.hanning(h), np.hanning(w))
spectrum = np.abs(np.fft.fft2(a * window)) ** 2 / (window ** 2).sum()
fy = np.fft.fftfreq(h)[:, None]
fx = np.fft.fftfreq(w)[None, :]
f = np.sqrt(fx * fx + fy * fy)
band = (f >= 1.0 / pmax) & (f <= 1.0 / pmin)
total = spectrum.sum() / (h * w)
energy = spectrum[band].sum() / (h * w)
print(f"band {pmin:g}–{pmax:g} px: RMS {np.sqrt(energy):.3f} levels, {energy / max(total, 1e-12) * 100:.2f} % of the variance")
