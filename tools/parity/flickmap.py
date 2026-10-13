"""Where two builds flicker: per-pixel counts of frame-to-frame changes larger than 8 levels in two frame dumps
(--dump-frames of a --check-flicker run), totals per screen band, and the blocks and rows where the candidate exceeds
the reference the most.

    python3 -I tools/parity/flickmap.py REFERENCE_FRAMES CANDIDATE_FRAMES [map.png]
"""
import glob
import sys

import numpy as np
from PIL import Image


def counts(directory):
    prev = None
    total = None
    for path in sorted(glob.glob(directory + '/*.png')):
        a = np.asarray(Image.open(path).convert('RGB')).astype(np.int16)
        if prev is not None:
            changed = (np.abs(a - prev).max(2) > 8).astype(np.int32)
            total = changed if total is None else total + changed
        prev = a
    return total


ref = counts(sys.argv[1])
cand = counts(sys.argv[2])
h = ref.shape[0]
print('total: reference', ref.sum(), 'candidate', cand.sum())
for k in range(6):
    y0, y1 = k * h // 6, (k + 1) * h // 6
    print(f'band {k} (rows {y0}-{y1}): reference {ref[y0:y1].sum()} candidate {cand[y0:y1].sum()}')
bs = 32
H, W = ref.shape
rb = ref[:H // bs * bs, :W // bs * bs].reshape(H // bs, bs, W // bs, bs).sum((1, 3))
cb = cand[:H // bs * bs, :W // bs * bs].reshape(H // bs, bs, W // bs, bs).sum((1, 3))
d = cb - rb
for idx in np.argsort(d.ravel())[::-1][:6]:
    y, x = divmod(int(idx), d.shape[1])
    print(f'block y {y * bs} x {x * bs}: reference {rb[y, x]} candidate {cb[y, x]}')
rows = cand.sum(1) - ref.sum(1)
for r in np.argsort(rows)[::-1][:6]:
    print(f'row {r}: reference {ref[r].sum()} candidate {cand[r].sum()}')
if len(sys.argv) > 3:
    img = np.concatenate([np.clip(ref * 40, 0, 255), np.clip(cand * 40, 0, 255)], 1).astype(np.uint8)
    Image.fromarray(img).save(sys.argv[3])
