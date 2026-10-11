"""E-2D specific stage-1 helpers: antenna-wire removal, part-wise size corrections and the dimension report.

Every correction keeps rigid parts rigid: the propellers and the rotodome are scaled uniformly about their
own centres; only the outer wing panels are stretched, spanwise, outboard of the fold joint (which also
keeps the nacelles, the gear track and the inner wing untouched).
"""
import math
import os

import bpy
import mathutils

import config as C
from common import meshes, scene

V = mathutils.Vector


# ----------------------------------------------------------------------------------------------
# Wires
# ----------------------------------------------------------------------------------------------
def remove_wires():
    """The source's HF antenna wires (fuselage spine -> outer fins) are long ribbons of a few triangles
    near the centre line. The thin trailing-edge strips of the ailerons are excluded by |x|."""
    w = C.WIRES
    removed = []
    for o in scene.mesh_objects():
        if len(o.data.polygons) > w["max_tris"]:
            continue
        mn, mx = scene.object_bounds(o)
        if max(abs(mn.x), abs(mx.x)) > w["max_abs_x"] or (mx - mn).length < w["min_length"]:
            continue
        length, radial = meshes.principal_extent([o.matrix_world @ v.co for v in o.data.vertices])
        if length >= w["min_length"] and radial <= w["max_radius"]:
            removed.append(o)
    for o in removed:
        mn, mx = scene.object_bounds(o)
        print(f"STAGE1   wire {o.name}: tris={len(o.data.polygons)} min={tuple(round(v, 2) for v in mn)} "
              f"max={tuple(round(v, 2) for v in mx)}")
        bpy.data.objects.remove(o, do_unlink=True)
    print(f"STAGE1 removed antenna wires: {len(removed)} pieces")


# ----------------------------------------------------------------------------------------------
# Selections used by the corrections and the report
# ----------------------------------------------------------------------------------------------
def prop_pieces(sign):
    """Loose pieces of one propeller (spinner, back plate, 8 blades): bounding box inside a capsule
    around the hub axis, forward of the nacelle."""
    p = C.PROP
    hub_x = sign * p["hub_x"]
    out = []
    for o in scene.mesh_objects():
        mn, mx = scene.object_bounds(o)
        if mn.y < p["y_range"][0] or mx.y > p["y_range"][1]:
            continue
        ok = True
        for x in (mn.x, mx.x):
            for z in (mn.z, mx.z):
                if math.hypot(x - hub_x, z - p["hub_z"]) > p["capture_radius"]:
                    ok = False
        if ok:
            out.append(o)
    return out


def axial_radius(objs, centre_x, centre_z):
    return max(math.hypot(v.x - centre_x, v.z - centre_z) for v in scene.world_verts(objs))


def rotodome_pieces():
    r = C.ROTODOME
    out = []
    for o in scene.mesh_objects():
        mn, mx = scene.object_bounds(o)
        if mn.z < r["min_z"]:
            continue
        c = (mn + mx) * 0.5
        half = max(mx.x - mn.x, mx.y - mn.y) * 0.5
        if math.hypot(c.x, c.y - r["centre_y"]) + half <= r["capture_radius"] + 0.05:
            out.append(o)
    return out


def _apply(objs, fn):
    for o in objs:
        me = o.data
        for v in me.vertices:
            v.co = fn(o.matrix_world @ v.co)   # identity transforms after stage 1 (world == local)
        me.update()


def scale_about(objs, centre, factor):
    c = V(centre)
    _apply(objs, lambda p: c + (p - c) * factor)


# ----------------------------------------------------------------------------------------------
# Corrections
# ----------------------------------------------------------------------------------------------
def apply_corrections():
    remove_wires()
    p = C.PROP
    for sign, label in ((1, "prop_1 (left)"), (-1, "prop_2 (right)")):
        objs = prop_pieces(sign)
        for o in objs:
            o["e2d_group"] = "prop_1" if sign > 0 else "prop_2"
        if os.environ.get("E2D_DEBUG"):
            for o in sorted(objs, key=lambda o: -len(o.data.polygons))[:60]:
                mn, mx = scene.object_bounds(o)
                print("DEBUG prop", o.name, len(o.data.polygons), tuple(round(v, 2) for v in mn), tuple(round(v, 2) for v in mx))
        cx = sign * p["hub_x"]
        d0 = 2 * axial_radius(objs, cx, p["hub_z"])
        f = p["diameter"] / d0
        scale_about(objs, (cx, p["disc_y"], p["hub_z"]), f)
        print(f"STAGE1 FIX {label}: {len(objs)} pieces, diameter {d0:.3f} -> {p['diameter']:.3f} m (x{f:.4f} about the hub)")

    r = C.ROTODOME
    dome = rotodome_pieces()
    for o in dome:
        o["e2d_group"] = "rotodome"
    mn, mx = scene.world_bounds(dome)
    d0 = max(mx.x - mn.x, mx.y - mn.y)
    centre = ((mn.x + mx.x) / 2, (mn.y + mx.y) / 2, r["centre_z"])
    f = r["diameter"] / d0
    scale_about(dome, centre, f)
    print(f"STAGE1 FIX rotodome: {len(dome)} pieces, diameter {d0:.3f} -> {r['diameter']:.3f} m (x{f:.4f} about "
          f"{tuple(round(c, 3) for c in centre)})")

    # Outer wings: spanwise stretch outboard of the fold joint so the span matches the published one.
    w = C.OUTER_WING
    region = [o for o in scene.mesh_objects() if _in_wing_band(o, w)]
    tip = max(abs(v.x) for v in scene.world_verts(region))
    s = (C.WING_SPAN / 2 - w["fold_x"]) / (tip - w["fold_x"])
    x0 = w["fold_x"]

    def stretch(q):
        ax = abs(q.x)
        if ax <= x0:
            return q
        return V((math.copysign(x0 + (ax - x0) * s, q.x), q.y, q.z))

    _apply(region, stretch)
    print(f"STAGE1 FIX outer wings: {len(region)} pieces stretched spanwise x{s:.4f} outboard of |x|={x0} "
          f"(tip {tip:.3f} -> {x0 + (tip - x0) * s:.3f} m)")


def _in_wing_band(o, w):
    mn, mx = scene.object_bounds(o)
    if mx.x < w["fold_x"] and mn.x > -w["fold_x"]:
        return False
    return w["y_range"][0] <= mn.y and mx.y <= w["y_range"][1] and w["z_range"][0] <= mn.z and mx.z <= w["z_range"][1]


# ----------------------------------------------------------------------------------------------
# Report
# ----------------------------------------------------------------------------------------------
def _row(name, model, ref):
    if ref:
        print(f"STAGE1 DIM {name:34s} model {model:7.3f} m   published {ref:7.3f} m   {100 * (model - ref) / ref:+6.2f} %")
    else:
        print(f"STAGE1 DIM {name:34s} model {model:7.3f} m")


def group(name):
    """Pieces tagged by the corrections (props, rotodome)."""
    return [o for o in scene.mesh_objects() if o.get("e2d_group") == name]


def dimension_report():
    objs = scene.mesh_objects()
    mn, mx = scene.world_bounds(objs)
    pub = C.PUBLISHED
    _row("length", mx.y - mn.y, pub["length"])
    _row("span", mx.x - mn.x, pub["span"])
    _row("height (gear extended, rest pose)", mx.z - mn.z, None)
    dome = group("rotodome")
    dmn, dmx = scene.world_bounds(dome)
    _row("rotodome diameter", max(dmx.x - dmn.x, dmx.y - dmn.y), pub["rotodome_diameter"])
    _row("rotodome thickness (with top fairing)", dmx.z - dmn.z, None)
    _row("ground -> rotodome top (gear extended)", dmx.z - mn.z, pub["height"])
    p = C.PROP
    for sign, label in ((1, "prop_1"), (-1, "prop_2")):
        _row(label + " diameter", 2 * axial_radius(group(label), sign * p["hub_x"], p["hub_z"]), pub["prop_diameter"])
    g = C.GEAR_REPORT
    wheels = {}
    for name, box in g.items():
        sel = [o for o in objs if _inside(o, box) and len(o.data.polygons) >= box[2]]   # tyres only
        bmn, bmx = scene.world_bounds(sel)
        wheels[name] = ((bmn + bmx) * 0.5, bmn.z)
    track = abs(wheels["main_L"][0].x - wheels["main_R"][0].x)
    _row("main gear track (wheel centres)", track, pub["track"])
    _row("wheelbase", wheels["main_L"][0].y - wheels["nose"][0].y, pub["wheelbase"])
    sec = scene.section_points(objs, 1, C.FUSELAGE_STATION)
    near = [q for q in sec if abs(q.x) < 1.3 and -1.6 < q.z < 1.3]
    _row(f"fuselage width at y={C.FUSELAGE_STATION}", max(q.x for q in near) - min(q.x for q in near), None)
    _row(f"fuselage height at y={C.FUSELAGE_STATION}", max(q.z for q in near) - min(q.z for q in near), None)
    tail = [o for o in objs if _inside(o, C.TAIL_REPORT_BOX)]
    tmn, tmx = scene.world_bounds(tail)
    _row("horizontal tail span (incl. outer fins)", tmx.x - tmn.x, pub.get("tail_span"))
    print(f"STAGE1 DIM wheel bottoms: " + ", ".join(f"{k} z={v[1]:.3f}" for k, v in wheels.items()))


def _inside(o, box):
    mn, mx = scene.object_bounds(o)
    c = (mn + mx) * 0.5
    return all(box[0][i] <= c[i] <= box[1][i] for i in range(3))
