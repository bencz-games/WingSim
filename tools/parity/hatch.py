"""The hatched "curtain" of a TAA history left behind by a sliding silhouette: row-to-row and column-to-column alternation
energy of the luminance in a box, mean |I(y) − (I(y−1) + I(y+1)) / 2| in 8-bit levels.

    python3 -I tools/parity/hatch.py IMAGE X0 Y0 X1 Y1 [MORE_IMAGES...]

The parity scene terrain-pass (tools/parity/capture.sh: a 737 flying past the hills of Rio at 900 ft, 17:30) has the sea
beside a hill's silhouette at 1240 385 1420 440; its SMAA twin terrain-pass-smaa (no history) measures the same box's
own texture. Research 12, "Cortina hachurada ao lado de morros": TAA 1.96 (SMAA 0.82, DesktopGL 1.45) before the
history trust, 0.90 after. compare.py prints the box for both scenes.
"""
import sys

import numpy as np
from PIL import Image

TERRAIN_PASS_BOX = (1240, 385, 1420, 440)


def alternation(path, box):
    a = np.asarray(Image.open(path).convert('RGB')).astype(np.float64)
    y = 0.2126 * a[..., 0] + 0.7152 * a[..., 1] + 0.0722 * a[..., 2]
    x0, y0, x1, y1 = box
    r = y[y0:y1, x0:x1]
    rows = np.abs(r[1:-1] - 0.5 * (r[:-2] + r[2:])).mean()
    cols = np.abs(r[:, 1:-1] - 0.5 * (r[:, :-2] + r[:, 2:])).mean()
    return rows, cols


def main():
    box = tuple(int(v) for v in sys.argv[2:6])
    for path in [sys.argv[1]] + sys.argv[6:]:
        rows, cols = alternation(path, box)
        print(f'{path}: rows {rows:.3f}  cols {cols:.3f}')


if __name__ == '__main__':
    main()
