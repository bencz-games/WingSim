"""A review sheet: the same region of a scene before and after a change, enlarged, beside real reference photographs of
the same condition (the delivery format of every rendering increment).

    python3 -I tools/parity/sheet.py OUT.png BEFORE.png AFTER.png X0,Y0,X1,Y1 [--scale 2] [PHOTO.jpg ...]

The box is in pixels, or fractions of the image when every number is ≤ 1. The before and after crops are enlarged
SCALE times with nearest-neighbour sampling (pixels stay visible); each photograph is fitted to the crops' height.
Labels name each panel. Needs Pillow.
"""
import sys

from PIL import Image, ImageDraw


def box_of(spec, w, h):
    x0, y0, x1, y1 = (float(v) for v in spec.split(','))
    if max(x0, y0, x1, y1) <= 1.0:
        x0, x1, y0, y1 = x0 * w, x1 * w, y0 * h, y1 * h
    return int(round(x0)), int(round(y0)), int(round(x1)), int(round(y1))


def main():
    args = sys.argv[1:]
    scale = 2
    if '--scale' in args:
        i = args.index('--scale')
        scale = int(args[i + 1])
        del args[i:i + 2]
    if len(args) < 4:
        print(__doc__)
        return 2
    out, before, after, spec = args[:4]
    photos = args[4:]
    a = Image.open(before).convert('RGB')
    b = Image.open(after).convert('RGB')
    box = box_of(spec, *a.size)
    ca = a.crop(box).resize(((box[2] - box[0]) * scale, (box[3] - box[1]) * scale), Image.NEAREST)
    cb = b.crop(box).resize(ca.size, Image.NEAREST)
    h = ca.size[1]
    panels = [('before', ca), ('after', cb)]
    for p in photos:
        im = Image.open(p).convert('RGB')
        w = max(1, round(im.size[0] * h / im.size[1]))
        panels.append((p.rsplit('/', 1)[-1], im.resize((w, h), Image.LANCZOS)))
    label = 18
    sheet = Image.new('RGB', (sum(im.size[0] for _, im in panels) + 8 * (len(panels) - 1), h + label), (24, 24, 24))
    draw = ImageDraw.Draw(sheet)
    x = 0
    for name, im in panels:
        sheet.paste(im, (x, label))
        draw.text((x + 4, 3), name, fill=(230, 230, 230))
        x += im.size[0] + 8
    sheet.save(out)
    print(f"{out}: {len(panels)} panels, crop {box} ×{scale}")
    return 0


if __name__ == '__main__':
    sys.exit(main())
