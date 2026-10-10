"""Stage-1 dimensional corrections of the E-3A source.

After scaling to the published length the source is right in length, span (+0.6 %), fuselage width,
fin and wings, but two things are off (measured, see README "E-3A notes"):

* Rotodome: 9.64 m across and 1.67 m thick; the real radome is 30 ft (9.14 m) across and 6 ft (1.83 m)
  thick (USAF E-3 fact sheet). It is rescaled alone: radially about its own vertical axis, and in
  height about its bottom so it stays seated on the struts.
* Landing gear legs: the extended-gear height was 13.83 m against the published 12.60 m (on the
  ground), with the fin, fuselage cross-section and wings identical to the KC-135R by the same author
  (whose height checks out). The legs are ~1 m too long: the main wheels hang 2.1 m below the fuselage
  bottom instead of ~1.2 m. Each leg is shortened along z between the wheels and its trunnion: vertices
  between `z_low` and `z_top` are compressed, everything below `z_low` (wheels, bogie, axles) moves up
  rigidly by `shorten`, nothing above `z_top` moves, so the leg stays continuous.
"""
import math

import mathutils

from common import scene


def _rotodome(C):
    R = C.ROTODOME
    ax, ay = R["axis_xy"]
    pieces = []
    for o in scene.mesh_objects():
        mn, mx = scene.object_bounds(o)
        c = (mn + mx) * 0.5
        if c.z > R["min_z"] and math.hypot(c.x - ax, c.y - ay) < R["search_radius"]:
            pieces.append(o)
    mn, mx = scene.world_bounds(pieces)
    cx, cy = 0.5 * (mn.x + mx.x), 0.5 * (mn.y + mx.y)
    diameter = 0.5 * ((mx.x - mn.x) + (mx.y - mn.y))
    thickness = mx.z - mn.z
    kr = R["diameter"] / diameter
    kz = R["thickness"] / thickness
    m = (mathutils.Matrix.Translation((cx, cy, mn.z))
         @ mathutils.Matrix.Diagonal((kr, kr, kz, 1.0))
         @ mathutils.Matrix.Translation((-cx, -cy, -mn.z)))
    for o in pieces:
        o.data.transform(m)
        o.data.update()
    print(f"STAGE1 rotodome: {len(pieces)} pieces, axis ({cx:.3f}, {cy:.3f}), diameter {diameter:.3f} -> "
          f"{R['diameter']}, thickness {thickness:.3f} -> {R['thickness']} (bottom z {mn.z:.3f} kept)")


def _gear(g):
    objs = [o for o in scene.mesh_objects() if o.name.split(".")[0] in g["source_objects"]]
    for bmn, bmx in g.get("extra_boxes", ()):
        for o in scene.mesh_objects():
            if o in objs:
                continue
            mn, mx = scene.object_bounds(o)
            if all(bmn[i] <= mn[i] and mx[i] <= bmx[i] for i in range(3)):
                objs.append(o)
    z_top, z_low, d = g["z_top"], g["z_low"], g["shorten"]
    f = (z_top - z_low - d) / (z_top - z_low)
    mn0, _ = scene.world_bounds(objs)
    for o in objs:
        for v in o.data.vertices:
            z = v.co.z
            if z < z_low:
                v.co.z = z + d
            elif z < z_top:
                v.co.z = z_top + (z - z_top) * f
        o.data.update()
    mn1, _ = scene.world_bounds(objs)
    print(f"STAGE1 gear {g['name']}: {len(objs)} pieces shortened by {d} m (leg factor {f:.3f}), "
          f"lowest z {mn0.z:.3f} -> {mn1.z:.3f}")


def apply(C):
    _rotodome(C)
    for g in C.GEAR_FIX:
        _gear(g)
