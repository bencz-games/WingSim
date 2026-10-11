"""Stage 2: select the loose pieces of the (corrected) P-3C into named, animatable parts with hinge frames.

Usage: blender -b stage1.blend --python stage2_parts.py -- <out.blend>

Order: propellers (cylinders around the hubs measured in stage 1), landing gear (doors, wheels, lower
struts, legs), trailing-edge surfaces and tabs, leftovers absorbed by the movable parts, then the static
structure (nacelles, wings, stabilizer, fuselage). Everything aircraft-specific is in config.py.
"""
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
import p3c_util  # noqa: E402
from common import cutting, hinges, scene  # noqa: E402
from common.islands import All, Box, Capsule, Index, mirror_name  # noqa: E402

V = mathutils.Vector
out_path = sys.argv[sys.argv.index("--") + 1]

idx = Index()
parts = idx.parts
report = {}
print(f"STAGE2 islands: {len(idx.infos)}")


def mx(p):
    return V((-p[0], p[1], p[2]))


def build(name, names):
    obj = idx.build(name, names)
    report[name] = report.get(name, 0) + len(names)
    return obj


def need(names, what):
    if not names:
        raise RuntimeError(f"{what}: region selected nothing")
    return names


# ----------------------------------------------------------------------------------------------
# 1. Propellers: blades + spinner, origin at the hub, local X forward (positive spin = clockwise seen
#    from behind, the T56 / 54H60 rotation).
# ----------------------------------------------------------------------------------------------
for n in (1, 2, 3, 4):
    hub, _axis, radius = p3c_util.hub(n)
    r = C.PROP_REGION_RADIUS
    region = All(Capsule((hub.x, hub.y - 3.0, hub.z), (hub.x, hub.y + 3.0, hub.z), r),
                 Box((hub.x - r, hub.y - 1.3, hub.z - r), (hub.x + r, hub.y + 0.41, hub.z + r)))
    prop = build(f"prop_{n}", need(idx.select(region, test="box"), f"prop_{n}"))
    scene.set_frame(prop, hub, (0, -1, 0))
    prop["wingsim_positive"] = "spin"
    pmn, pmx = scene.object_bounds(prop)
    print(f"STAGE2 prop_{n}: hub {tuple(round(c, 3) for c in hub)} D={2 * radius:.3f} "
          f"bounds y[{pmn.y:.2f},{pmx.y:.2f}] x[{pmn.x:.2f},{pmx.x:.2f}] z[{pmn.z:.2f},{pmx.z:.2f}]")

# ----------------------------------------------------------------------------------------------
# 2. Landing gear: doors, wheels (round tyre pieces), lower strut (below split_z), leg.
# ----------------------------------------------------------------------------------------------
gear_report = {}


def build_gear(g, gid, sx):
    def side(b):
        return b if sx > 0 else b.mirror()

    for d in g["doors"]:
        dname = d["name"] if sx > 0 else mirror_name(d["name"])
        door = build(dname, need(idx.select(side(d["box"])), dname))
        p0, p1 = (V(d["hinge"][0]), V(d["hinge"][1])) if sx > 0 else (mx(d["hinge"][0]), mx(d["hinge"][1]))
        positive = d["positive"] if sx > 0 else {"left": "right", "right": "left"}[d["positive"]]
        hinges.place_hinge(door, p0, p1, positive)
        door["wingsim_positive"] = "open"
    box = side(g["box"])
    t = g["tyre"]
    members = idx.select(box)
    tyres = [n for n in members if idx.infos[n].size.z > t["min_height"]
             and abs(idx.infos[n].size.y - idx.infos[n].size.z) < t["tol"] and idx.infos[n].size.x < t["max_width"]]
    boxes = []
    for n in sorted(tyres, key=lambda n: idx.infos[n].center.x):
        i = idx.infos[n]
        for b in boxes:
            if abs(i.center.x - b[0].x) < 0.25 and abs(i.center.y - b[0].y) < 0.1 and abs(i.center.z - b[0].z) < 0.1:
                b[1] = V([min(b[1][k], i.mn[k]) for k in range(3)])
                b[2] = V([max(b[2][k], i.mx[k]) for k in range(3)])
                b[0] = (b[1] + b[2]) * 0.5
                break
        else:
            boxes.append([i.center.copy(), i.mn.copy(), i.mx.copy()])
    wheels = []
    for k, (c, wmn, wmx) in enumerate(sorted(boxes, key=lambda b: b[0].x * sx), start=1):
        inside = idx.select(Box(wmn - V((0.03,) * 3), wmx + V((0.03,) * 3)), test="box")
        w = build(f"wheel_{gid}_{k}", need(inside, f"wheel_{gid}_{k}"))
        side_sign = 1 if c.x >= 0 else -1
        scene.set_frame(w, c, (side_sign, 0, 0))
        w["wingsim_positive"] = "spin"
        wheels.append((c, 0.5 * (wmx.z - wmn.z), 0.5 * (wmx.x - wmn.x)))
    lower = [n for n in idx.select(box) if idx.infos[n].mx.z < g["split_z"]]
    sl = build(f"strut_lower_{gid}", need(lower, f"strut_lower_{gid}"))
    smn, smx = scene.object_bounds(sl)
    scene.set_frame(sl, ((smn.x + smx.x) / 2, (smn.y + smx.y) / 2, smx.z), (1, 0, 0))
    sl["wingsim_positive"] = "extend"
    leg_pieces = [n for n in idx.select(box) if idx.infos[n].size.y <= g.get("max_piece_length", 99.0)]
    leg = build(f"gear_{gid}", need(leg_pieces, f"gear_{gid}"))
    pivot = V(g["pivot"]) if sx > 0 else mx(g["pivot"])
    gax = V(g["axis"]) if sx > 0 else mx(g["axis"])
    wheel_centre = sum((w[0] for w in wheels), V()) / len(wheels)
    hinges.place_hinge(leg, pivot, pivot + gax, g["positive"], ref=wheel_centre)
    leg["wingsim_positive"] = "retract"
    gear_report[gid] = dict(wheels=wheels, pivot=pivot, axis=leg.matrix_world.to_3x3() @ V((1, 0, 0)))
    print(f"STAGE2 gear_{gid}: {len(wheels)} wheels at {[tuple(round(v, 3) for v in w[0]) for w in wheels]} "
          f"radius {[round(w[1], 3) for w in wheels]}, pivot {tuple(round(c, 3) for c in pivot)}, "
          f"lower strut top z={smx.z:.3f}")


for g in C.GEAR:
    build_gear(g, g["id"], 1)
    if g["mirror"]:
        build_gear(g, g["mirror"], -1)

# ----------------------------------------------------------------------------------------------
# 3. Trailing-edge surfaces and tabs.
# ----------------------------------------------------------------------------------------------
def surface(defn, name, region, mirrored):
    obj = build(name, need(idx.select(region, test=defn.get("test", "center")), name))
    if defn.get("trim_inboard"):
        # Long source triangles run on inside the fuselage: cut them at the side of body (the inner
        # remainder stays with the fuselage) so a deflected surface does not poke out of the belly.
        sgn = 1.0 if mirrored else -1.0
        plane = (V((sgn * defn["trim_inboard"], 0, 0)), V((-sgn, 0, 0)))
        inner, n_cut = cutting.carve([obj], [plane], name + "_inner")
        if inner is not None:
            inner["src_mesh"] = ""
            idx.add(inner)
        print(f"STAGE2 {name}: trimmed at |x|={defn['trim_inboard']} ({n_cut} faces split)")
    h = defn.get("hinge", "le")
    if h == "le":
        p0, p1 = hinges.le_hinge_line(obj)
        if abs(p0.x) > abs(p1.x):
            p0, p1 = p1, p0
    elif h == "le_vertical":
        p0, p1 = hinges.le_hinge_line(obj, chord_dir=(0, 1, 0), span_dir=(0, 0, 1))
        if p0.z > p1.z:
            p0, p1 = p1, p0
    else:
        p0, p1 = (V(h[1]), V(h[2])) if not mirrored else (mx(h[1]), mx(h[2]))
    hinges.place_hinge(obj, p0, p1, defn["positive"])
    return p0, p1


hinge_lines = {}
for d in C.WING_SURFACES:
    hinge_lines[d["name"]] = surface(d, d["name"], d["region"], False)
    hinge_lines[mirror_name(d["name"])] = surface(d, mirror_name(d["name"]), d["region"].mirror(), True)
for d in C.TAIL_SURFACES:
    hinge_lines[d["name"]] = surface(d, d["name"], d["region"], False)
    if d.get("mirror"):
        hinge_lines[mirror_name(d["name"])] = surface(d, mirror_name(d["name"]), d["region"].mirror(), True)

# Small loose pieces lying on a movable part (hinge fittings, static wicks, tab actuators) follow it.
movable = [n for n in parts if n.startswith(("aileron_", "flap_", "elevator", "rudder", "door_", "gear_",
                                              "strut_lower_"))]
absorbed = idx.absorb_leftovers(max_dist=0.02, only=movable)
print(f"STAGE2 absorbed onto movable parts: {sum(absorbed.values())} pieces")

# ----------------------------------------------------------------------------------------------
# 4. Static structure: nacelles, wings, stabilizer, fuselage (with the fin and the MAD boom).
# ----------------------------------------------------------------------------------------------
for n, (x, z) in C.NACELLES.items():
    h = C.NACELLE_HALF_WIDTH
    eng = build(f"engine_{n}", need(idx.select(Box((x - h, 6.5, -1.70), (x + h, 17.5, 1.8))), f"engine_{n}"))
    hub, _, _ = p3c_util.hub(n)
    scene.set_frame(eng, hub, (0, -1, 0))
build("wing_R", need(idx.select(C.WING_BOX), "wing_R"))
build("wing_L", need(idx.select(C.WING_BOX.mirror()), "wing_L"))
build("stabilizer", need(idx.select(C.STABILIZER_BOX) + idx.select(C.STABILIZER_BOX.mirror()), "stabilizer"))
build("fuselage", idx.free())

# ----------------------------------------------------------------------------------------------
# 5. Hierarchy.
# ----------------------------------------------------------------------------------------------
root = scene.new_empty(C.ROOT)
hierarchy = {"fuselage": C.ROOT, "wing_L": C.ROOT, "wing_R": C.ROOT, "stabilizer": C.ROOT, "rudder": C.ROOT,
             "rudder_tab": "rudder", "elevator_L": "stabilizer", "elevator_R": "stabilizer",
             "elevator_tab_L": "elevator_L", "elevator_tab_R": "elevator_R",
             "gear_nose": "fuselage", "door_nose_L": "fuselage", "door_nose_R": "fuselage"}
for n in (1, 2, 3, 4):
    side = "L" if n <= 2 else "R"
    hierarchy[f"engine_{n}"] = f"wing_{side}"
    hierarchy[f"prop_{n}"] = f"engine_{n}"
inboard = {"L": "engine_2", "R": "engine_3"}
for name in parts:
    if name in hierarchy:
        continue
    side = "L" if "_L" in name else ("R" if "_R" in name else None)
    if name.startswith(("aileron_", "flap_")):
        hierarchy[name] = f"wing_{side}"
    elif name.startswith(("gear_main_", "door_main_")):
        hierarchy[name] = inboard[side]
    elif name.startswith("strut_lower_"):
        hierarchy[name] = "gear_" + name[len("strut_lower_"):]
    elif name.startswith("wheel_"):
        hierarchy[name] = "strut_lower_" + name[len("wheel_"):].rsplit("_", 1)[0]
    else:
        raise RuntimeError(f"no parent for {name}")
for child, parent in hierarchy.items():
    scene.parent_keep_transform(parts[child], parts[parent] if parent in parts else root)

scene.purge_orphans()
print("STAGE2 parts:", len(parts))
for name in sorted(parts):
    o = parts[name]
    o.data.calc_loop_triangles()
    x_axis = o.matrix_world.to_3x3() @ V((1, 0, 0))
    print(f"STAGE2 {name:16s} tris={len(o.data.loop_triangles):6d} pieces={report.get(name, 0):5d} "
          f"parent={o.parent.name:12s} pivot={tuple(round(c, 3) for c in o.matrix_world.translation)} "
          f"localX={tuple(round(c, 3) for c in x_axis)} {o.get('wingsim_positive', '')}")
for name, (p0, p1) in sorted(hinge_lines.items()):
    print(f"STAGE2 hinge {name:16s} {tuple(round(c, 3) for c in p0)} -> {tuple(round(c, 3) for c in p1)}")
bpy.ops.wm.save_as_mainfile(filepath=out_path, compress=True)
