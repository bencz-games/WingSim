"""A region of one scene on both builds (tools/parity/pair.sh output), enlarged: DesktopGL above Vulkan above their signed
difference (grey = equal, brighter = Vulkan brighter, ×4), with the mean colour of each.

    python3 -I tools/parity/crop.py PAIR_DIR NAME X0 Y0 X1 Y1 [SCALE]

Writes PAIR_DIR/NAME-crop.png. Needs numpy and Pillow.
"""
import sys

import numpy as np
from PIL import Image

base, name = sys.argv[1].rstrip('/') + '/', sys.argv[2]
x0, y0, x1, y1 = map(int, sys.argv[3:7])
scale = int(sys.argv[7]) if len(sys.argv) > 7 else 2
a = Image.open(base + 'gl/' + name + '.png').convert('RGB').crop((x0, y0, x1, y1))
b = Image.open(base + 'vk/' + name + '.png').convert('RGB').crop((x0, y0, x1, y1))
A = np.asarray(a).astype(float)
B = np.asarray(b).astype(float)
d = np.clip(128 + (B - A).mean(2) * 4, 0, 255).astype(np.uint8)
w, h = a.size
sheet = Image.new('RGB', (w, h * 3))
sheet.paste(a, (0, 0))
sheet.paste(b, (0, h))
sheet.paste(Image.fromarray(np.stack([d] * 3, 2)), (0, 2 * h))
sheet.resize((w * scale, h * 3 * scale), Image.NEAREST).save(base + name + '-crop.png')
print(f"GL mean {A.reshape(-1, 3).mean(0).round(1)} VK mean {B.reshape(-1, 3).mean(0).round(1)}")
