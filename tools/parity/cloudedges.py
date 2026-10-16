"""Cloud edge stairs, edge width, grain and fidelity of a capture (R-FIX item 4), on 8-bit luminance.

    python3 -I tools/parity/cloudedges.py IMAGE [X0 Y0 X1 Y1]            one image (whole frame without a box)
    python3 -I tools/parity/cloudedges.py --frames DIR [X0 Y0 X1 Y1]     temporal grain of a frame dump (frame_NNN.png)
    python3 -I tools/parity/cloudedges.py --scenes DIR [TRUTH]           the cloud scenes of a capture set (boxes below),
                                                                         against a supersampled truth set if given
    python3 -I tools/parity/cloudedges.py --self-test                    the metrics on synthetic edges

Metrics, on the luminance Y of the sRGB image (0-255), in each scene's cloud box:
- **stairs**: how much the edges snap to the pixel axes. On edge pixels (gradient above 2.5 levels/px, coherent
  structure tensor), cos 4θ of the local gradient (sigma 0.6 px) minus cos 4θ of the edge's course (structure tensor over
  sigma 3 px), weighted by the gradient: a staircase turns a slanted edge into runs and risers along the axes
  (cos 4θ = 1), whatever its period or grid phase; a smooth edge and the detail of an outline do not prefer the axes.
  Synthetic (--self-test, curved edges at five angles): point-sampled at 1/4 resolution and upsampled bilinearly 0.22,
  box-filtered then upsampled 0.02. The value depends on the scene (the course of its edges), so compare one scene
  across builds, or a TAA capture with its SMAA twin (the clouds are composited before the anti-aliasing, so SMAA shows
  what the TAA added). Stair amplitudes and grid-locked regressions were tried first and drowned in the outline's detail.
- **width**: the median 10-90 % edge width, px: local contrast (max - min of the smoothed image in a 9x9 window) over the
  gradient, x 0.8, on edge pixels. Removing the stairs by blurring would raise it.
- **grain**: speckle inside the clouds. On flat pixels (gradient of the image smoothed over sigma 3 px below 0.6
  levels/px, at least 4 px from an edge), the RMS of the image minus its sigma 1.5 px Gaussian, levels.
- **temporal** (--frames, and the scenes with a frame dump): the median over consecutive frame pairs of the RMS
  difference on the flat pixels of their mean, levels (a still camera: what changes is noise; the clouds' drift moves
  edges, which the flat mask leaves out).
- **edge error / flat error** (against TRUTH, the same scenes captured at twice the resolution with the clouds marched
  for every pixel, box-filtered down 2x2: CAPTURE_EXTRA="--cloud-reference 450 --size 3200x1800 --aa smaa", and
  450:history for a still camera, where the history averages the march noise without lagging): the RMS luminance
  difference on the truth's edge pixels (gradient above 2.5 levels/px, dilated by 1 px) and on the rest of the box,
  levels. Stairs, blur, lag and grain all raise the edge error; it cannot be lowered by trading one for another. The
  same build differs from run to run by about 0.2 (cruise) on it: compare means of three runs.
"""
import os
import sys

import numpy as np
from PIL import Image


def luminance(path):
    a = np.asarray(Image.open(path).convert('RGB')).astype(np.float64)
    return 0.2126 * a[..., 0] + 0.7152 * a[..., 1] + 0.0722 * a[..., 2]


def gaussian(img, sigma):
    if sigma <= 0:
        return img
    r = int(np.ceil(3 * sigma))
    x = np.arange(-r, r + 1)
    k = np.exp(-x * x / (2 * sigma * sigma))
    k /= k.sum()
    p = np.pad(img, r, mode='edge')
    tmp = np.zeros_like(p)
    for i, w in enumerate(k):
        tmp[:, r:-r] += w * p[:, i:i + p.shape[1] - 2 * r]
    out = np.zeros_like(img)
    for i, w in enumerate(k):
        out += w * tmp[i:i + img.shape[0], r:-r]
    return out


def grad(img):
    gy, gx = np.gradient(img)
    return gx, gy


def window_range(img, r):
    p = np.pad(img, r, mode='edge')
    h, w = img.shape
    hi = np.full_like(img, -1e9)
    lo = np.full_like(img, 1e9)
    for dy in range(2 * r + 1):
        for dx in range(2 * r + 1):
            s = p[dy:dy + h, dx:dx + w]
            hi = np.maximum(hi, s)
            lo = np.minimum(lo, s)
    return hi - lo


def edge_metrics(y):
    """Stairs (axis attraction of the edges), the median edge width and the number of edge pixels."""
    ys = gaussian(y, 0.6)
    gx, gy = grad(ys)
    g = np.hypot(gx, gy)
    local = np.arctan2(gy, gx)
    jxx, jxy, jyy = gaussian(gx * gx, 3.0), gaussian(gx * gy, 3.0), gaussian(gy * gy, 3.0)
    course = 0.5 * np.arctan2(2 * jxy, jxx - jyy)
    coherence = np.sqrt((jxx - jyy) ** 2 + 4 * jxy ** 2) / (jxx + jyy + 1e-9)
    edge = (g > 2.5) & (coherence > 0.5)
    edge[:4, :] = edge[-4:, :] = False
    edge[:, :4] = edge[:, -4:] = False
    if edge.sum() < 50:
        return float('nan'), float('nan'), int(edge.sum())
    w = g[edge]
    stairs = float(((np.cos(4 * local[edge]) - np.cos(4 * course[edge])) * w).sum() / w.sum())
    width = 0.8 * float(np.median(window_range(gaussian(y, 0.7), 4)[edge] / g[edge]))
    return stairs, width, int(edge.sum())


def flat_mask(y):
    gx, gy = grad(gaussian(y, 3.0))
    flat = np.hypot(gx, gy) < 0.6
    ex, ey = grad(gaussian(y, 0.7))
    near = gaussian((np.hypot(ex, ey) > 2.5).astype(np.float64), 2.0) > 0.02
    m = flat & ~near
    m[:4, :] = m[-4:, :] = False
    m[:, :4] = m[:, -4:] = False
    return m


def grain(y):
    m = flat_mask(y)
    if m.sum() < 100:
        return float('nan'), int(m.sum())
    r = y - gaussian(y, 1.5)
    return float(np.sqrt((r[m] ** 2).mean())), int(m.sum())


def crop(y, box):
    if box is None:
        return y
    x0, y0, x1, y1 = box
    return y[y0:y1, x0:x1]


def image_report(path, box=None):
    y = crop(luminance(path), box)
    stairs, width, n = edge_metrics(y)
    g, nf = grain(y)
    return stairs, width, n, g, nf


def temporal(directory, box=None):
    files = sorted(f for f in os.listdir(directory) if f.startswith('frame_') and f.endswith('.png'))
    frames = [crop(luminance(os.path.join(directory, f)), box) for f in files]
    if len(frames) < 3:
        return float('nan'), 0
    m = flat_mask(np.mean(frames, axis=0))
    diffs = [np.sqrt(((b - a)[m] ** 2).mean()) for a, b in zip(frames[:-1], frames[1:])]
    return float(np.median(diffs)), int(m.sum())


def truth_error(path, truth_path, box):
    """RMS difference to the supersampled truth on its edge pixels and elsewhere in the box, levels."""
    y = luminance(path)
    t = luminance(truth_path)
    k = t.shape[0] // y.shape[0]
    if k > 1:
        t = t[:y.shape[0] * k, :y.shape[1] * k].reshape(y.shape[0], k, y.shape[1], k).mean(axis=(1, 3))
    y, t = crop(y, box), crop(t, box)
    gx, gy = grad(gaussian(t, 0.7))
    edge = gaussian((np.hypot(gx, gy) > 2.5).astype(np.float64), 0.7) > 0.05
    d = y - t
    return float(np.sqrt((d[edge] ** 2).mean())), float(np.sqrt((d[~edge] ** 2).mean()))


# Cloud boxes of the parity scenes (tools/parity/capture.sh), clear of the aircraft and of the ground: the broken deck
# below the cruise, the cumulus above the approach and above the runway, the overcast bases; frame dumps for the
# temporal grain. The SMAA twins show the same clouds without the TAA.
SCENE_BOXES = {
    'broken-cruise': (0, 560, 1600, 900),
    'broken-cruise-smaa': (0, 560, 1600, 900),
    'scattered-approach': (0, 0, 1600, 250),
    'scattered-approach-smaa': (0, 0, 1600, 250),
    'cumulus-still': (0, 0, 1600, 255),
    'rain': (0, 0, 1600, 250),
    'overcast': (0, 0, 1600, 250),
    'bench-fog': (0, 0, 1600, 250),
    'ghosts-cloud': None,
}
FRAME_DUMPS = {'ghosts-cloud': 'ghosts-cloud-frames', 'cumulus-still': 'cumulus-still-frames'}


def scenes(directory, truth=None):
    print(f'{"scene":24} {"stairs":>7} {"width px":>8} {"grain":>6} {"temporal":>8} {"edge px":>8} {"edge err":>8} {"flat err":>8}')
    for name, box in SCENE_BOXES.items():
        path = os.path.join(directory, name + '.png')
        if not os.path.exists(path):
            continue
        stairs, width, n, g, _ = image_report(path, box)
        dump = os.path.join(directory, FRAME_DUMPS.get(name, '-'))
        t = temporal(dump, box)[0] if os.path.isdir(dump) else float('nan')
        edge_err = flat_err = float('nan')
        truth_path = os.path.join(truth, name.removesuffix('-smaa') + '.png') if truth else None
        if truth_path and os.path.exists(truth_path):
            edge_err, flat_err = truth_error(path, truth_path, box)
        print(f'{name:24} {stairs:7.3f} {width:8.2f} {g:6.2f} {t:8.2f} {n:8d} {edge_err:8.2f} {flat_err:8.2f}')


def synthetic(scale, filtered, angle, size=320):
    """A curved edge (an arc of radius 600 px through the centre, tangent at `angle`), 8x supersampled, reduced by
    `scale` with a box filter (filtered) or by point sampling (aliased), then upsampled bilinearly back."""
    ss = 8
    n = size * ss
    yy, xx = np.mgrid[0:n, 0:n] / ss
    a = np.radians(angle)
    cx, cy = size / 2 - 600 * np.sin(a), size / 2 + 600 * np.cos(a)
    inside = np.hypot(xx - cx, yy - cy) < 600
    full = inside.reshape(size, ss, size, ss).mean(axis=(1, 3)) * 100 + 100
    if scale == 1:
        return np.round(full)
    if filtered:
        low = full.reshape(size // scale, scale, size // scale, scale).mean(axis=(1, 3))
    else:
        step = scale * ss
        low = inside[step // 2::step, step // 2::step] * 100.0 + 100
    m = low.shape[0]
    xs = (np.arange(size) + 0.5) / scale - 0.5
    i0 = np.clip(np.floor(xs).astype(int), 0, m - 1)
    i1 = np.clip(i0 + 1, 0, m - 1)
    f = np.clip(xs - np.floor(xs), 0, 1)
    rows = low[:, i0] * (1 - f) + low[:, i1] * f
    return np.round(rows[i0, :] * (1 - f)[:, None] + rows[i1, :] * f[:, None])


def self_test():
    angles = (12.0, 27.0, 41.0, 63.0, 78.0)
    for scale, filtered in ((1, True), (2, True), (2, False), (4, True), (4, False)):
        values = np.array([edge_metrics(synthetic(scale, filtered, angle))[:2] for angle in angles]).mean(axis=0)
        kind = 'box-filtered' if filtered else 'point-sampled'
        print(f'{kind:13} 1/{scale} then bilinear: stairs {values[0]:.3f}  width {values[1]:.2f} px')
    rng = np.random.default_rng(1)
    flat = np.full((200, 200), 150.0)
    print(f'flat, quantised: grain {grain(np.round(flat + rng.normal(0, 0.01, flat.shape)))[0]:.2f}')
    print(f'flat + noise sigma 2: grain {grain(np.round(flat + rng.normal(0, 2, flat.shape)))[0]:.2f}')


def main():
    args = sys.argv[1:]
    if args and args[0] == '--self-test':
        self_test()
        return
    if args and args[0] == '--scenes':
        scenes(args[1], args[2] if len(args) > 2 else None)
        return
    if args and args[0] == '--frames':
        box = tuple(int(v) for v in args[2:6]) if len(args) >= 6 else None
        t, n = temporal(args[1], box)
        print(f'{args[1]}: temporal {t:.2f} levels ({n} flat px)')
        return
    box = tuple(int(v) for v in args[1:5]) if len(args) >= 5 else None
    stairs, width, n, g, nf = image_report(args[0], box)
    print(f'{args[0]}: stairs {stairs:.3f}  width {width:.2f} px  ({n} edge px)  grain {g:.2f} levels ({nf} flat px)')


if __name__ == '__main__':
    main()
