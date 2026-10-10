"""Vectorised procedural building blocks for texture synthesis on baked position maps (numpy only,
runs inside Blender or plain Python): hashed value noise / fBm, line and rivet-row height profiles,
rounded-rectangle and ellipse outlines, smoothstep.

All functions take arrays of world positions (N, 3) or coordinates (N,) in metres and return float32
arrays; heights are in metres (negative = groove, positive = raised).
"""
import numpy as np

_M = np.uint64(0xFFFFFFFF)


def _hash3(ix, iy, iz, seed):
    h = (ix.astype(np.uint64) * np.uint64(0x8DA6B343)
         ^ iy.astype(np.uint64) * np.uint64(0xD8163841)
         ^ iz.astype(np.uint64) * np.uint64(0xCB1AB31F)
         ^ np.uint64(seed * 0x9E3779B1 & 0xFFFFFFFF)) & _M
    h ^= h >> np.uint64(15)
    h = (h * np.uint64(0x2C1B3C6D)) & _M
    h ^= h >> np.uint64(12)
    h = (h * np.uint64(0x297A2D39)) & _M
    h ^= h >> np.uint64(15)
    return (h & np.uint64(0xFFFFFF)).astype(np.float32) / np.float32(0xFFFFFF)


def value_noise(p, seed=0):
    """Smooth 3D value noise in [0, 1] (quintic interpolation between hashed lattice values)."""
    p = np.asarray(p, dtype=np.float64)
    i = np.floor(p)
    f = (p - i).astype(np.float32)
    i = i.astype(np.int64) + (1 << 20)  # keep lattice indices positive for the unsigned hash
    u = f * f * f * (f * (f * 6 - 15) + 10)
    x0, y0, z0 = i[:, 0], i[:, 1], i[:, 2]
    x1, y1, z1 = x0 + 1, y0 + 1, z0 + 1
    c000, c100 = _hash3(x0, y0, z0, seed), _hash3(x1, y0, z0, seed)
    c010, c110 = _hash3(x0, y1, z0, seed), _hash3(x1, y1, z0, seed)
    c001, c101 = _hash3(x0, y0, z1, seed), _hash3(x1, y0, z1, seed)
    c011, c111 = _hash3(x0, y1, z1, seed), _hash3(x1, y1, z1, seed)
    ux, uy, uz = u[:, 0], u[:, 1], u[:, 2]
    x00 = c000 + (c100 - c000) * ux
    x10 = c010 + (c110 - c010) * ux
    x01 = c001 + (c101 - c001) * ux
    x11 = c011 + (c111 - c011) * ux
    y0_ = x00 + (x10 - x00) * uy
    y1_ = x01 + (x11 - x01) * uy
    return y0_ + (y1_ - y0_) * uz


def fbm(p, scale=(1.0, 1.0, 1.0), octaves=4, gain=0.5, lacunarity=2.03, seed=0):
    """Fractal sum of value noise, normalised to [0, 1]. `scale` (per axis, 1/m) sets the base
    frequency; an anisotropic scale stretches the pattern (streaks along the low-frequency axis)."""
    p = np.asarray(p, dtype=np.float64) * np.asarray(scale, dtype=np.float64)
    total = np.zeros(len(p), dtype=np.float32)
    amp, norm = 1.0, 0.0
    for o in range(octaves):
        total += np.float32(amp) * value_noise(p, seed + 101 * o)
        norm += amp
        amp *= gain
        p = p * lacunarity + 17.31
    return total / np.float32(norm)


def smoothstep(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0.0, 1.0)
    return (t * t * (3 - 2 * t)).astype(np.float32)


def nearest_offset(coord, pitch, phase=0.0):
    """Signed distance from `coord` to the nearest line of a regular family coord = phase + k*pitch."""
    c = coord - phase
    return (c - pitch * np.round(c / pitch)).astype(np.float32)


def groove(d, width, depth):
    """Gaussian groove profile across a line at signed distance `d` (panel joint, door gap)."""
    return (-depth * np.exp(-(d / width) ** 2)).astype(np.float32)


def rivet_row(d_across, t_along, pitch, width, height, modulation=0.35):
    """A row of flush fasteners: a faint continuous line with a periodic bump at the fastener pitch.
    At airliner texel densities (~0.5-1 cm) single rivet heads are sub-texel, so the row is modelled
    as what survives filtering — a slightly raised, dotted line."""
    across = np.exp(-(d_across / width) ** 2)
    along = 1.0 - modulation + modulation * np.cos(2 * np.pi * t_along / pitch) ** 2
    return (height * across * along).astype(np.float32)


def rounded_box_sdf(u, v, u0, u1, v0, v1, radius):
    """Signed distance (m) to a rounded rectangle in a 2D chart: negative inside."""
    cu, cv = 0.5 * (u0 + u1), 0.5 * (v0 + v1)
    hu, hv = 0.5 * (u1 - u0) - radius, 0.5 * (v1 - v0) - radius
    qu = np.abs(u - cu) - hu
    qv = np.abs(v - cv) - hv
    outside = np.hypot(np.maximum(qu, 0), np.maximum(qv, 0))
    inside = np.minimum(np.maximum(qu, qv), 0)
    return (outside + inside - radius).astype(np.float32)


def ellipse_sdf(u, v, cu, cv, ru, rv):
    """Approximate signed distance to an axis-aligned ellipse (exact on the axes)."""
    k = np.hypot((u - cu) / ru, (v - cv) / rv)
    return ((k - 1.0) * min(ru, rv)).astype(np.float32)


def box_blur(img, radius, passes=2):
    """Separable box blur of a 2D array (edges clamped); two passes approximate a Gaussian. Used to
    denoise low-frequency bakes such as sky visibility."""
    out = np.asarray(img, dtype=np.float32)
    k = 2 * radius + 1
    for _ in range(passes):
        for axis in (0, 1):
            pad = [(0, 0), (0, 0)]
            pad[axis] = (radius + 1, radius)
            c = np.cumsum(np.pad(out, pad, mode='edge'), axis=axis, dtype=np.float64)
            hi = np.take(c, np.arange(k, c.shape[axis]), axis=axis)
            lo = np.take(c, np.arange(0, c.shape[axis] - k), axis=axis)
            out = ((hi - lo) / k).astype(np.float32)
    return out


def tangent_frame(n):
    """Two unit tangents (N, 3) orthogonal to the unit normals `n`."""
    a = np.where(np.abs(n[:, 2:3]) < 0.9, np.array([[0.0, 0.0, 1.0]]), np.array([[1.0, 0.0, 0.0]]))
    t1 = np.cross(n, a)
    t1 /= np.linalg.norm(t1, axis=1, keepdims=True) + 1e-12
    t2 = np.cross(n, t1)
    return t1.astype(np.float32), t2.astype(np.float32)


def perturb_normals(height_fn, p, n, eps):
    """World-space normals of the surface displaced by `height_fn(points) -> heights` along `n`:
    n' = normalize(n - grad_s h), with the surface gradient taken by central differences of size
    `eps` (≈ half a texel, which also acts as the reconstruction filter)."""
    t1, t2 = tangent_frame(n)
    d1 = (height_fn(p + eps * t1) - height_fn(p - eps * t1)) / (2 * eps)
    d2 = (height_fn(p + eps * t2) - height_fn(p - eps * t2)) / (2 * eps)
    out = n - d1[:, None] * t1 - d2[:, None] * t2
    out /= np.linalg.norm(out, axis=1, keepdims=True) + 1e-12
    return out.astype(np.float32)
