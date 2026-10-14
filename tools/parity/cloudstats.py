"""Cloud luminance statistics of measurement-view screenshots (`--tonemap measurement --white-balance illuminant`, a
fixed `--exposure`): with the incident exposure a sunlit Lambertian surface of albedo ρ displays as ρ, so pixel values
are apparent reflectances πL/E (scaled by 2^BIAS when the exposure is BIAS stops above the incident meter, which keeps
bright clouds below the clip).

    python3 -I tools/parity/cloudstats.py IMAGE.png BIAS [ROW0 ROW1]

In the sky band (rows ROW0–ROW1, default the top 30 %) a pixel is clear sky when its blue/red ratio is within 15 % of
the bluest pixels of its row (the 95th percentile), and cloud when it is below 85 % of it. Prints the clear-sky median, the cloud pixels'
5th/50th/95th percentiles of πL/E (bases, bulk, sunlit parts) and their mean colour (b/r: a grey or white cloud is
≈ 1, the blue sky ≈ 2), to compare with published values (the Nubis audit, docs/research/12). Needs numpy and Pillow.
"""
import sys

import numpy as np
from PIL import Image


def linear(path, bias):
    img = np.asarray(Image.open(path).convert('RGB')).astype(float) / 255.0
    return np.where(img <= 0.04045, img / 12.92, ((img + 0.055) / 1.055) ** 2.4) * 2.0 ** bias


bias = float(sys.argv[2])
img = linear(sys.argv[1], bias)
h = img.shape[0]
r0, r1 = (int(sys.argv[3]), int(sys.argv[4])) if len(sys.argv) > 4 else (0, int(h * 0.3))
band = img[r0:r1]
br = band[..., 2] / np.maximum(band[..., 0], 1e-4)
ref = np.percentile(br, 95, axis=1, keepdims=True)
w = np.array([0.2126, 0.7152, 0.0722])
lum = band @ w
cloud = br < 0.85 * ref
clear = br > 0.85 * ref
sky = lum[clear]
print(f"band rows {r0}-{r1}: cloud share {cloud.mean() * 100:.1f} %")
print(f"clear sky πL/E median {np.median(sky):.3f}, b/r {np.median(br[clear]):.2f}")
if cloud.any():
    cl = lum[cloud]
    p5, p50, p95 = np.percentile(cl, [5, 50, 95])
    col = band[cloud].mean(0)
    print(f"cloud πL/E p5 {p5:.3f} p50 {p50:.3f} p95 {p95:.3f}; p95/p5 {p95 / max(p5, 1e-6):.2f}, p95/sky {p95 / np.median(sky):.2f}, "
          f"p5/sky {p5 / np.median(sky):.2f}; mean b/r {col[2] / max(col[0], 1e-6):.2f}")
