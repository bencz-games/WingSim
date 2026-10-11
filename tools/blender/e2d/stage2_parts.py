"""Stage 2: select the loose pieces of the E-2D into named, animatable parts with hinge frames.

Usage: blender -b stage1.blend --python stage2_parts.py -- <out.blend>

Order of claims: propellers and rotodome (tagged in stage 1), gear doors, gear, tail hook, elevators,
rudders, trailing-edge surfaces, folding outer wing panels; everything left is the static fuselage
(fuselage, inner wing, nacelles, fins, stabilizer, rotodome pylon). Every number comes from config.py.
"""
import math
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
import fold  # noqa: E402
from common import hinges, scene  # noqa: E402
from common.islands import Box, Index, mirror_name  # noqa: E402

V = mathutils.Vector
out_path = sys.argv[sys.argv.index("--") + 1]

idx = Index()
parts = idx.parts
report = {}
print(f"STAGE2 islands: {len(idx.infos)}")


def mx(p):
    return V((-p[0], p[1], p[2]))


def build(name, names, extra=()):
    obj = idx.build(name, names, extra)
    report[name] = report.get(name, 0) + len(names)
    return obj


def need(names, what):
    if not names:
        raise RuntimeError(f"{what}: region selected nothing")
    return names


def tagged(group):
    return [n for n, i in idx.infos.items() if i.obj.get("e2d_group") == group]


MIRROR_MOTION = {"inboard_R": "inboard_L", "right": "left", "left": "right", "inboard_L": "inboard_R"}

# ----------------------------------------------------------------------------------------------
# 1. Propellers and rotodome (rigid, spin about local X).
# ----------------------------------------------------------------------------------------------
for name, sx in (("prop_1", 1), ("prop_2", -1)):
    p = build(name, need(tagged(name), name))
    # Local X forward: a positive spin is clockwise seen from behind (T56 / NP2000 rotation).
    scene.set_frame(p, (sx * C.PROP_HUB["x"], C.PROP_HUB["y"], C.PROP_HUB["z"]), (0, -1, 0))
    p["wingsim_positive"] = "spin"

dome = build("rotodome", need(tagged("rotodome"), "rotodome"))
a = C.ROTODOME_AXIS
# Local X points DOWN: a positive spin is clockwise seen from above.
scene.set_frame(dome, (a["x"], a["y"], a["z"]), (0, 0, -1), up_hint=(0, -1, 0))
dome["wingsim_positive"] = "spin"

# ----------------------------------------------------------------------------------------------
# 2. Gear doors (rest pose = open), gear legs, struts, wheels; tail hook.
# ----------------------------------------------------------------------------------------------
DOOR_ANGLES = {}


def door(defn, sx):
    name = defn["name"] if sx < 0 else mirror_name(defn["name"])
    box = defn["box"] if sx < 0 else defn["box"].mirror()
    obj = build(name, need(idx.select(box), name))
    vs = scene.world_verts([obj])
    ztop = max(v.z for v in vs)
    top = [v for v in vs if v.z > ztop - 0.03]
    if defn.get("hinge_axis", "y") == "y":      # side door: hinge along the well edge (fore-aft)
        y0, y1 = min(v.y for v in vs), max(v.y for v in vs)
        hx = sum(v.x for v in top) / len(top)
        p0, p1 = V((hx, y0, ztop)), V((hx, y1, ztop))
    else:                                        # forward door: lateral hinge at its top edge
        x0, x1 = min(v.x for v in vs), max(v.x for v in vs)
        hy = sum(v.y for v in top) / len(top)
        p0, p1 = V((x0, hy, ztop)), V((x1, hy, ztop))
    opens = defn["opens"] if sx < 0 else MIRROR_MOTION.get(defn["opens"], defn["opens"])
    hinges.place_hinge(obj, p0, p1, opens)
    obj["wingsim_positive"] = "open"
    # Closing angle: the door's lowest edge swings up to the hinge height (flush with the well opening).
    bottom = min(vs, key=lambda v: v.z)
    r = bottom - p0
    r -= (p1 - p0).normalized() * r.dot((p1 - p0).normalized())
    DOOR_ANGLES[name] = math.degrees(math.atan2(-r.z, math.hypot(r.x, r.y)))   # rotation (negative = close)
    return obj


for d in C.MAIN_DOORS_R:
    door(d, -1)
    door(d, 1)
for wall in C.MAIN_WELL_WALLS_R:      # static: claimed for the fuselage before the gear legs are selected
    build("fuselage", idx.select(wall) + idx.select(wall.mirror()))
door(C.NOSE_DOOR_R, -1)
door(C.NOSE_DOOR_R, 1)
door(C.NOSE_DOOR_FWD, -1)


def build_gear(gid, box, split_z, pivot, positive, sx, extra_box=None, twist=None):
    members = idx.select(box)
    tyres = sorted([n for n in members if idx.infos[n].tris >= 500], key=lambda n: -idx.infos[n].center.x)
    wheels = []
    for k, n in enumerate(tyres, start=1):
        i = idx.infos[n]
        inside = [m for m in idx.select(Box(i.mn - V((0.03,) * 3), i.mx + V((0.03,) * 3)), test="box")]
        w = build(f"wheel_{gid}_{k}", inside)
        c = (i.mn + i.mx) * 0.5
        scene.set_frame(w, c, (1 if c.x >= 0 else -1, 0, 0))   # local X outboard along the axle
        w["wingsim_positive"] = "spin"
        wheels.append(w)
    lower = [n for n in idx.select(box) if idx.infos[n].mx.z < split_z]
    sl = build(f"strut_lower_{gid}", need(lower, "strut_lower"))
    smn, smx = scene.object_bounds(sl)
    if twist is None:
        scene.set_frame(sl, ((smn.x + smx.x) / 2, (smn.y + smx.y) / 2, smx.z), (1, 0, 0))
    else:
        # Local X along the strut axis (down on the right, up on the left, so +90 deg is the stowing twist on
        # both sides: with +90 deg of leg retraction the wheel then lies flat in the nacelle); the
        # compression translate binding uses body axes and is unaffected.
        tx, ty = twist
        scene.set_frame(sl, (tx, ty, smx.z), (0, 0, -1 if sx < 0 else 1), up_hint=(0, -1, 0))
        sl["wingsim_positive"] = "twist"
    leg_pieces = idx.select(box)
    if extra_box is not None:
        leg_pieces += [n for n in idx.select(extra_box, src=C.MAT_PARTS) if n not in leg_pieces]
    leg = build(f"gear_{gid}", need(leg_pieces, "gear leg"))
    pv = V(pivot)
    hinges.place_hinge(leg, pv, pv + V((1, 0, 0)), positive, ref=pv + V((0, 0, -1.0)))
    leg["wingsim_positive"] = "retract"
    print(f"STAGE2 gear_{gid}: {len(wheels)} wheel(s), pivot={tuple(round(c, 3) for c in pv)}")


g = C.NOSE_GEAR
build_gear("nose", g["box"], g["split_z"], g["pivot"], g["positive"], 1, extra_box=C.NOSE_GEAR_BRACE)
g = C.MAIN_GEAR_R
build_gear("main_R", g["box"], g["split_z"], g["pivot"], g["positive"], -1,
           twist=(g["twist_axis_x"], g["twist_axis_y"]))
build_gear("main_L", g["box"].mirror(), g["split_z"], mx(g["pivot"]), g["positive"], 1,
           twist=(-g["twist_axis_x"], g["twist_axis_y"]))
# Nose wheels: 1 = left (+X), 2 = right.

t = C.TAILHOOK
hook = build("tailhook", need(idx.select(t["box"], src=C.MAT_PARTS), "tailhook"))
pv = V(t["pivot"])
hinges.place_hinge(hook, pv, pv + V((1, 0, 0)), "down", ref=pv + V((0, 1.5, 0)))
hook["wingsim_positive"] = "extend"

# ----------------------------------------------------------------------------------------------
# 3. Tail surfaces.
# ----------------------------------------------------------------------------------------------
def surface(name, names, positive, span_dir=None, sort_axis=0):
    obj = build(name, need(names, name))
    p0, p1 = hinges.le_hinge_line(obj, span_dir=span_dir)
    if abs(p0[sort_axis]) > abs(p1[sort_axis]):
        p0, p1 = p1, p0
    hinges.place_hinge(obj, p0, p1, positive)
    return obj, p0, p1


HINGES = {}
for sx, side in ((-1, "R"), (1, "L")):
    region = C.ELEVATOR_R if sx < 0 else C.ELEVATOR_R.mirror()
    HINGES[f"elevator_{side}"] = surface(f"elevator_{side}", idx.select(region), "te_down")[1:]
for r in C.RUDDERS:
    # Hinge along the fin's forward rudder edge; span along the (canted) fin.
    HINGES[r["name"]] = surface(r["name"], idx.select(r["box"], src=C.MAT_PARTS), "te_right",
                                span_dir=(0, 0, 1), sort_axis=2)[1:]

# ----------------------------------------------------------------------------------------------
# 4. Wing trailing-edge surfaces and the folding outer panels.
# ----------------------------------------------------------------------------------------------
for d in C.WING_SURFACES:
    for sx in (-1, 1):
        name = d["name"] if sx < 0 else mirror_name(d["name"])
        box = d["box"] if sx < 0 else d["box"].mirror()
        HINGES[name] = surface(name, idx.select(box, src=C.MAT_SKIN), d["positive"], span_dir=(1, 0, 0))[1:]

for sx, side in ((-1, "R"), (1, "L")):
    box = C.WING_FOLD_R if sx < 0 else C.WING_FOLD_R.mirror()
    build(f"wing_fold_{side}", need(idx.select(box), f"wing_fold_{side}"))

# Small loose pieces lying on a movable part (hinge strips, tabs, wicks) follow it.
movable = [n for n in parts if n not in ("prop_1", "prop_2", "rotodome")]
absorbed = idx.absorb_leftovers(max_dist=0.02, only=movable)
print(f"STAGE2 absorbed onto movable parts: {sum(absorbed.values())} pieces")

# ----------------------------------------------------------------------------------------------
# 5. Fold hinge (Sto-Wing): solved on the right wing, mirrored to the left.
# ----------------------------------------------------------------------------------------------
panel = [parts["wing_fold_R"], parts["aileron_R"], parts["flap_R_out"]]
pts = scene.world_verts(panel)
pts = pts[::max(1, len(pts) // 6000)]
jx = C.FOLD_JOINT_X
root_sec = [p for p in scene.world_verts([parts["wing_fold_R"]]) if abs(-p.x - jx) < 0.25]
tip_x = min(p.x for p in pts)
tip_sec = [p for p in scene.world_verts([parts["wing_fold_R"]]) if p.x < tip_x + 0.4]
root_le = min(root_sec, key=lambda p: p.y)
tip_le = min(tip_sec, key=lambda p: p.y)
root_te = max(root_sec, key=lambda p: p.y)
src = fold.frame(tip_le - root_le, (0, 1, 0), (0, 0, 1))
joint = V((-jx, 0.5 * (root_le.y + root_te.y), 0.5 * (min(p.z for p in root_sec) + max(p.z for p in root_sec))))

S = C.FOLD_SEARCH
best = None
for tilt in S["tilt_deg"]:
    for droop in S["droop_deg"]:
        t_, d_ = math.radians(tilt), math.radians(droop)
        span_dst = V((-math.sin(t_), math.cos(t_) * math.cos(d_), -math.sin(d_)))   # aft, outboard (-x), down
        dst = fold.frame(span_dst, (0, 0, 1), (-1, 0, 0))                          # chord up, upper outboard
        R = fold.rotation_between(src, dst)
        axis, angle = fold.axis_angle(R)
        for dy, z, rx in ((a, b, c) for a in S["root_dy"] for b in S["root_z"] for c in S["root_x"]):
            if True:
                target = V((-rx, root_le.y + dy, z))
                h = fold.hinge_point(R, axis, root_le, target, joint)
                m = fold.evaluate(pts, R, h, -1, {k: v[0] for k, v in C.FOLD_CHECKS.items()})
                ok = all(m[k] >= v[1] for k, v in C.FOLD_CHECKS.items()) and m["min_z"] >= C.FOLD_MIN_Z
                score = abs(m["max_abs_x"] - S["target_half_width"]) + 0.25 * (h - joint).length
                if ok and (best is None or score < best[0]):
                    best = (score, tilt, droop, dy, z, R, axis, angle, h, m)
if best is None:
    raise RuntimeError("fold: no stowed position satisfies the clearances")
score, tilt, droop, dy, z, R, axis, angle, h, m = best
print(f"STAGE2 FOLD tilt={tilt} droop={droop} root_dy={dy} root_z={z} angle={math.degrees(angle):.2f} deg "
      f"axis={tuple(round(c, 4) for c in axis)} hinge={tuple(round(c, 3) for c in h)} "
      f"(joint {tuple(round(c, 3) for c in joint)}, offset {(h - joint).length:.3f} m)")
far = max(pts, key=lambda p: -fold.apply(R, h, p).x)
near_ = min(pts, key=lambda p: -fold.apply(R, h, p).x)
print(f"STAGE2 FOLD widest point (spread) {tuple(round(c, 2) for c in far)} -> {tuple(round(c, 2) for c in fold.apply(R, h, far))}; "
      f"innermost {tuple(round(c, 2) for c in near_)} -> {tuple(round(c, 2) for c in fold.apply(R, h, near_))}")
print(f"STAGE2 FOLD stowed: half width {m['max_abs_x']:.3f} (folded width {2 * m['max_abs_x']:.3f} m, published "
      f"{C.PUBLISHED['folded_width']}), y {m['min_y']:.2f}..{m['max_y']:.2f}, z {m['min_z']:.2f}..{m['max_z']:.2f}, "
      f"nacelle clearance |x|>={m['clear_nacelle']:.3f}, fins |x|>={m['clear_fins']:.3f}")
FOLD = dict(angle=math.degrees(angle), axis_R=axis, hinge_R=h)
for side, sx in (("R", -1), ("L", 1)):
    if sx < 0:
        ax_, hp = axis, h
    else:
        ax_, hp = -mx(axis), mx(h)      # mirror of a rotation: axis reflected and reversed, same angle
    scene.set_frame(parts[f"wing_fold_{side}"], hp, ax_, up_hint=(0, 0, 1))
    parts[f"wing_fold_{side}"]["wingsim_positive"] = "fold"
    parts[f"wing_fold_{side}"]["wingsim_fold_deg"] = round(math.degrees(angle), 3)

# ----------------------------------------------------------------------------------------------
# 6. Static structure and hierarchy.
# ----------------------------------------------------------------------------------------------
build("fuselage", idx.free())
root = scene.new_empty(C.ROOT)
hierarchy = {"fuselage": C.ROOT, "prop_1": C.ROOT, "prop_2": C.ROOT, "rotodome": C.ROOT, "tailhook": C.ROOT,
             "elevator_L": C.ROOT, "elevator_R": C.ROOT, "rudder_1": C.ROOT, "rudder_2": C.ROOT, "rudder_3": C.ROOT,
             "wing_fold_L": C.ROOT, "wing_fold_R": C.ROOT, "flap_L_in": C.ROOT, "flap_R_in": C.ROOT,
             "flap_L_out": "wing_fold_L", "flap_R_out": "wing_fold_R",
             "aileron_L": "wing_fold_L", "aileron_R": "wing_fold_R",
             "gear_nose": C.ROOT, "gear_main_L": C.ROOT, "gear_main_R": C.ROOT,
             "door_nose_L": C.ROOT, "door_nose_R": C.ROOT, "door_nose_fwd": C.ROOT}
for name in parts:
    if name in hierarchy:
        continue
    if name.startswith("strut_lower_"):
        hierarchy[name] = "gear_" + name[len("strut_lower_"):]
    elif name.startswith("wheel_"):
        hierarchy[name] = "strut_lower_" + name[len("wheel_"):].rsplit("_", 1)[0]
    elif name.startswith("door_main_"):
        hierarchy[name] = C.ROOT
    else:
        raise RuntimeError(f"no parent for {name}")
for child, parent in hierarchy.items():
    scene.parent_keep_transform(parts[child], parts[parent] if parent in parts else root)
root["wingsim_fold_deg"] = round(FOLD["angle"], 3)

scene.purge_orphans()
print("STAGE2 parts:", len(parts))
for name in sorted(parts):
    o = parts[name]
    o.data.calc_loop_triangles()
    xa = o.matrix_world.to_3x3() @ V((1, 0, 0))
    print(f"STAGE2 {name:16s} tris={len(o.data.loop_triangles):6d} pieces={report.get(name, 0):5d} "
          f"parent={o.parent.name:12s} pivot={tuple(round(c, 3) for c in o.matrix_world.translation)} "
          f"localX={tuple(round(c, 3) for c in xa)} {o.get('wingsim_positive', '')}")
for name, (p0, p1) in sorted(HINGES.items()):
    print(f"STAGE2 HINGE {name:12s} {tuple(round(c, 3) for c in p0)} -> {tuple(round(c, 3) for c in p1)}")
for name, ang in sorted(DOOR_ANGLES.items()):
    print(f"STAGE2 DOOR {name:16s} close by about {ang:.0f} deg (negative rotation)")
bpy.ops.wm.save_as_mainfile(filepath=out_path, compress=True)
