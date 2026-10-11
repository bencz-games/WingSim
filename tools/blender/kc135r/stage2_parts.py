"""Stage 2: select the loose pieces of the KC-135R into named, animatable parts with hinge frames.

Usage: blender -b stage1.blend --python stage2_parts.py -- <out.blend>

Everything aircraft-specific (regions, hinge lines, engines, gear, boom) comes from config.py; the
selection, cutting, mirroring and hinge machinery is in tools/blender/common.
"""
import math
import os
import sys

import bpy
import mathutils
from mathutils.bvhtree import BVHTree

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
from common import cutting, hinges, planform, scene  # noqa: E402
from common.islands import Box, Capsule, Index, Slab, mirror_name  # noqa: E402

V = mathutils.Vector
out_path = sys.argv[sys.argv.index("--") + 1]

idx = Index()
parts = idx.parts
report = {}   # part -> (islands, faces created by cuts)
print(f"STAGE2 islands: {len(idx.infos)}")


def mx(p):
    return V((-p[0], p[1], p[2]))


def build(name, names, extra=(), cut_faces=0):
    obj = idx.build(name, names, extra)
    n_isl, n_cut = report.get(name, (0, 0))
    report[name] = (n_isl + len(names), n_cut + cut_faces)
    return obj


def need(names, what):
    if not names:
        raise RuntimeError(f"{what}: region selected nothing")
    return names


# ----------------------------------------------------------------------------------------------
# Upper-surface lifting for spoiler regions (ray cast from above onto the wing pieces).
# ----------------------------------------------------------------------------------------------
def wing_bvh():
    verts, polys = [], []
    for i in idx.infos.values():
        if i.src not in C.WING_MATERIALS:
            continue
        base = len(verts)
        mw = i.obj.matrix_world
        verts += [mw @ v.co for v in i.obj.data.vertices]
        polys += [[base + k for k in p.vertices] for p in i.obj.data.polygons]
    return BVHTree.FromPolygons(verts, polys)


_bvh = wing_bvh()


def upper_slab(quad_xy, below=0.06, above=0.10):
    pts = []
    for x, y in quad_xy:
        hit = _bvh.ray_cast(V((x, y, 20.0)), V((0, 0, -1)))
        if hit[0] is None:
            raise RuntimeError(f"no upper surface under ({x}, {y})")
        pts.append(hit[0])
    return Slab(pts, below, above)


# ----------------------------------------------------------------------------------------------
# 1. Refuelling boom: cut the outer tube where the telescoping tube starts, then the moving pieces.
# ----------------------------------------------------------------------------------------------
B = C.BOOM
a0, a1 = V(B["axis"][0]), V(B["axis"][1])
axis = (a1 - a0).normalized()
body = Capsule(a0 - axis * (a0.y - B["y_range"][0]) / axis.y, a0 + axis * (B["y_range"][1] - a0.y) / axis.y,
               B["capsule_r"])
t_point = a0 + axis * B["telescope_t"]
inner = Capsule(a0 - axis * 0.2, a1 + axis * 0.5, B["telescope_islands_r"])

# Inner telescoping tubes (already modelled as thin separate pieces along the axis).
tube_names = idx.select(inner, test="verts", min_size=2.0)
# The outer tube is one piece crossing the telescope station: carve its aft end off.
crossing = [n for n in idx.select(body, test="verts")
            if (idx.infos[n].mn - t_point).dot(axis) < 0 < (idx.infos[n].mx - t_point).dot(axis)
            and n not in tube_names and idx.infos[n].tris > 100]
tail, n_cut = cutting.carve([idx.infos[n].obj for n in crossing], [(t_point, axis)], "boom_tube_end", cap=True)
idx.refresh(crossing)
beyond = [n for n in idx.select(body, test="verts") if (idx.infos[n].center - t_point).dot(axis) > 0
          and n not in tube_names]
build("boom_tube", tube_names + beyond, extra=[tail] if tail else [], cut_faces=n_cut)
print(f"STAGE2 boom: cut {len(crossing)} outer tube piece(s) at t={B['telescope_t']} ({n_cut} faces split)")

for side, region in (("R", B["ruddevator"]), ("L", B["ruddevator"].mirror())):
    build(f"ruddevator_{side}", need(idx.select(region), "ruddevator"))
build("boom_pitch", need(idx.select(body, test="verts"), "boom"))

# ----------------------------------------------------------------------------------------------
# 2. Engines: fan disc (whole pieces within the fan capsule) and nacelle + pylon.
# ----------------------------------------------------------------------------------------------
for e in C.ENGINES:
    for num, sx in ((e["number"], 1), (e["mirror"], -1)):
        ax_x = e["axis_x"] * sx
        fan_cap = Capsule((ax_x, e["fan_y"][0], e["axis_z"]), (ax_x, e["fan_y"][1], e["axis_z"]), e["fan_r"])
        build(f"fan_{num}", need(idx.select(fan_cap, src=C.ENGINE_MATERIALS, test="box"), "fan"))
        nac = e["nacelle"] if sx > 0 else e["nacelle"].mirror()
        build(f"engine_{num}", need(idx.select(nac, src=C.ENGINE_MATERIALS), "nacelle"))

# ----------------------------------------------------------------------------------------------
# 3. Landing gear: doors on the leg, wheels (round pieces), lower strut, leg.
# ----------------------------------------------------------------------------------------------
def build_gear(g, gid, sx):
    box = g["box"] if sx > 0 else g["box"].mirror()
    for d in g["doors"]:
        dname = d["name"] if sx > 0 else mirror_name(d["name"])
        door = build(dname, need(idx.select(d["box"] if sx > 0 else d["box"].mirror()), dname))
        if "hinge" in d:
            p0, p1 = (V(d["hinge"][0]), V(d["hinge"][1])) if sx > 0 else (mx(d["hinge"][0]), mx(d["hinge"][1]))
            hinges.place_hinge(door, p0, p1, d["positive"])
            door["wingsim_positive"] = "open"
    members = idx.select(box)
    tyres = [n for n in members if idx.infos[n].size.z > 0.55 and abs(idx.infos[n].size.y - idx.infos[n].size.z) < 0.12
             and idx.infos[n].size.x < 0.45 and idx.infos[n].tris > 200]
    # One wheel per tyre; a tyre may be split into several pieces, so merge overlapping boxes.
    boxes = []
    for n in sorted(tyres, key=lambda n: (round(idx.infos[n].center.y, 1), idx.infos[n].center.x * sx)):
        i = idx.infos[n]
        for b in boxes:
            if abs(i.center.y - b[0].y) < 0.15 and abs(i.center.z - b[0].z) < 0.15 and abs(i.center.x - b[0].x) < 0.3:
                b[1] = V([min(b[1][k], i.mn[k]) for k in range(3)])
                b[2] = V([max(b[2][k], i.mx[k]) for k in range(3)])
                b[0] = (b[1] + b[2]) * 0.5
                break
        else:
            boxes.append([i.center.copy(), i.mn.copy(), i.mx.copy()])
    wheels = []
    for k, (c, mn, mxx) in enumerate(boxes, start=1):
        inside = [n for n in idx.select(Box(mn - V((0.03,) * 3), mxx + V((0.03,) * 3)), test="box")]
        w = build(f"wheel_{gid}_{k}", inside)
        side_sign = 1 if c.x >= 0 else -1
        scene.set_frame(w, c, (side_sign, 0, 0))
        w["wingsim_positive"] = "spin"
        wheels.append(w)
    lower = [n for n in idx.select(box) if idx.infos[n].mx.z < g["split_z"]]
    sl = build(f"strut_lower_{gid}", need(lower, "strut_lower"))
    smn, smx = scene.object_bounds(sl)
    scene.set_frame(sl, ((smn.x + smx.x) / 2, (smn.y + smx.y) / 2, smx.z), (1, 0, 0))
    leg = build(f"gear_{gid}", need(idx.select(box), "gear leg"))
    pivot = V(g["pivot"]) if sx > 0 else mx(g["pivot"])
    gax = V(g["axis"]) if sx > 0 else mx(g["axis"])
    positive = g["positive"] if sx > 0 else g["positive"].replace("_R", "_L")
    hinges.place_hinge(leg, pivot, pivot + gax, positive)
    leg["wingsim_positive"] = "retract"
    print(f"STAGE2 gear_{gid}: {len(wheels)} wheels, pivot={tuple(round(c, 2) for c in pivot)}")


for g in C.GEAR:
    build_gear(g, g["id"], 1)
    if g["mirror"]:
        build_gear(g, g["mirror"], -1)

for d in C.FUSELAGE_DOORS:
    for name, sx in ((d["name"], 1), (mirror_name(d["name"]), -1)):
        if sx < 0 and not d["mirror"]:
            continue
        obj = build(name, need(idx.select(d["box"] if sx > 0 else d["box"].mirror()), name))
        p0, p1 = (V(d["hinge"][0]), V(d["hinge"][1])) if sx > 0 else (mx(d["hinge"][0]), mx(d["hinge"][1]))
        hinges.place_hinge(obj, p0, p1, d["positive"])
        obj["wingsim_positive"] = "open"

# ----------------------------------------------------------------------------------------------
# 4. Wing and tail surfaces.
# ----------------------------------------------------------------------------------------------
def surface(defn, name, region, mirrored):
    obj = build(name, need(idx.select(region), name))
    h = defn["hinge"]
    if h == "le":
        p0, p1 = hinges.le_hinge_line(obj)
        if abs(p0.x) > abs(p1.x):
            p0, p1 = p1, p0
    else:
        p0, p1 = (V(h[1]), V(h[2])) if not mirrored else (mx(h[1]), mx(h[2]))
    hinges.place_hinge(obj, p0, p1, defn["positive"])


for d in C.WING_SURFACES:
    region = upper_slab(d["upper"]) if "upper" in d else d["region"]
    surface(d, d["name"], region, False)
    surface(d, mirror_name(d["name"]), region.mirror(), True)

for d in C.TAIL_SURFACES:
    surface(d, d["name"], d["region"], False)
    if d.get("mirror"):
        surface(d, mirror_name(d["name"]), d["region"].mirror(), True)

# Small loose pieces lying on a movable part (panel lines, tabs, hinge fairings) follow it.
movable = [n for n in parts if not n.startswith(("engine_",))]
absorbed = idx.absorb_leftovers(max_dist=0.02, only=movable)
print(f"STAGE2 absorbed onto movable parts: {sum(absorbed.values())} pieces")

# ----------------------------------------------------------------------------------------------
# 5. Static structure.
# ----------------------------------------------------------------------------------------------
build("wing_R", need(idx.select(C.WING_BOX, src=C.WING_MATERIALS), "wing_R"))
build("wing_L", need(idx.select(C.WING_BOX.mirror(), src=C.WING_MATERIALS), "wing_L"))
stab = build("stabilizer", need(idx.select(C.STABILIZER_BOX, src=C.WING_MATERIALS), "stabilizer"))
sp0, sp1 = V(C.STABILIZER_PIVOT[0]), V(C.STABILIZER_PIVOT[1])
# Positive = trailing edge down (the reference point is aft of the pivot line).
hinges.place_hinge(stab, sp0, sp1, "te_down", ref=V((0.0, sp0.y + 3.0, sp0.z)))
build("fuselage", idx.free())

# Boom frames: roll (empty, local X aft along the fuselage), pitch (local X lateral, positive lowers
# the boom), telescoping tube (local X along the boom axis, positive translation extends it).
pivot = V(B["pivot"])
roll_axis = hinges.orient_axis((0, 1, 0), pivot, pivot + V((0, 0, -1)), "right")
roll = scene.new_empty("boom_roll", matrix=scene.frame_matrix(pivot, roll_axis, (0, 0, 1)))
roll.empty_display_size = 0.4
roll["wingsim_positive"] = "right"
hinges.place_hinge(parts["boom_pitch"], pivot, pivot + V((1, 0, 0)), "down")
scene.set_frame(parts["boom_tube"], t_point, axis, up_hint=(0, 0, 1))
parts["boom_tube"]["wingsim_positive"] = "extend"
parts["boom_tube"]["wingsim_max_extension_m"] = B["max_extension"]
for side in ("L", "R"):
    rv = parts[f"ruddevator_{side}"]
    p0, p1 = hinges.le_hinge_line(rv)
    if abs(p0.x) > abs(p1.x):
        p0, p1 = p1, p0
    hinges.place_hinge(rv, p0, p1, "te_down")

# Engines and fans (fan local X forward: spin about local X; nacelle frame on the engine axis).
for e in C.ENGINES:
    for num, sx in ((e["number"], 1), (e["mirror"], -1)):
        ax_x = e["axis_x"] * sx
        scene.set_frame(parts[f"fan_{num}"], (ax_x, e["fan_y"][0], e["axis_z"]), (0, -1, 0))
        parts[f"fan_{num}"]["wingsim_positive"] = "spin"
        nmn, _ = scene.object_bounds(parts[f"engine_{num}"])
        scene.set_frame(parts[f"engine_{num}"], (ax_x, nmn.y, e["axis_z"]), (0, -1, 0))

# ----------------------------------------------------------------------------------------------
# 5b. Span correction (config.SPAN_FACTOR, common/planform.py): wing structure stretched along the span
#     from the side of body, engines + pylons and main gear moved rigidly with their attachment point.
# ----------------------------------------------------------------------------------------------
x0, k = C.SIDE_OF_BODY, C.SPAN_FACTOR
rigid = []
for e in C.ENGINES:
    for num, sx in ((e["number"], 1), (e["mirror"], -1)):
        group = [parts[f"engine_{num}"], parts[f"fan_{num}"]]
        rigid.append((group, planform.rigid_displacement((e["axis_x"] * sx, 0.0, 0.0), x0, k)))
for g in C.GEAR:
    for gid, sx in ((g["id"], 1), (g["mirror"], -1)):
        if gid is None or not gid.startswith("main"):
            continue
        group = [o for n, o in parts.items()
                 if n in (f"gear_{gid}", f"strut_lower_{gid}", f"door_leg_{gid[-1]}") or n.startswith(f"wheel_{gid}_")]
        pivot = V(g["pivot"]) if sx > 0 else mx(g["pivot"])
        rigid.append((group, planform.rigid_displacement(pivot, x0, k)))
rigid_names = {o.name for objs, _ in rigid for o in objs}
# Wing structure only (the tailplane keeps its modelled span); the fuselage carries a few wing-root fairing
# and leading-edge pieces outboard of the side of body, which must follow the wing.
stretched = [o for n, o in parts.items() if n not in rigid_names and o.type == 'MESH'
             and n.startswith(("wing_", "flap_", "aileron_", "spoiler_", "door_gear_", "fuselage"))]
planform.stretch_span(stretched, x0, k, rigid)

# ----------------------------------------------------------------------------------------------
# 6. Hierarchy.
# ----------------------------------------------------------------------------------------------
root = scene.new_empty(C.ROOT)
hierarchy = {"fuselage": C.ROOT, "wing_L": C.ROOT, "wing_R": C.ROOT, "stabilizer": C.ROOT, "rudder": C.ROOT,
             "elevator_L": "stabilizer", "elevator_R": "stabilizer", "boom_roll": "fuselage",
             "boom_pitch": "boom_roll", "boom_tube": "boom_pitch", "ruddevator_L": "boom_pitch",
             "ruddevator_R": "boom_pitch", "gear_nose": "fuselage"}
parts["boom_roll"] = roll
for e in C.ENGINES:
    for num, side in ((e["number"], "R"), (e["mirror"], "L")):
        hierarchy[f"engine_{num}"] = f"wing_{side}"
        hierarchy[f"fan_{num}"] = f"engine_{num}"
for name in parts:
    if name in hierarchy:
        continue
    side = "L" if "_L" in name else ("R" if "_R" in name else None)
    if name.startswith(("spoiler_", "aileron_", "flap_", "gear_main_")):
        hierarchy[name] = f"wing_{side}"
    elif name.startswith("strut_lower_"):
        hierarchy[name] = "gear_" + name[len("strut_lower_"):]
    elif name.startswith("wheel_"):
        hierarchy[name] = "strut_lower_" + name[len("wheel_"):].rsplit("_", 1)[0]
    elif name.startswith("door_leg_"):
        hierarchy[name] = f"gear_main_{side}"
    elif name.startswith("door_"):
        hierarchy[name] = "fuselage"
    else:
        raise RuntimeError(f"no parent for {name}")
for child, parent in hierarchy.items():
    scene.parent_keep_transform(parts[child], parts[parent] if parent in parts else root)

scene.purge_orphans()
print("STAGE2 parts:", len(parts))
for name in sorted(parts):
    o = parts[name]
    tris = 0
    if o.type == 'MESH':
        o.data.calc_loop_triangles()
        tris = len(o.data.loop_triangles)
    n_isl, n_cut = report.get(name, (0, 0))
    print(f"STAGE2 {name:18s} tris={tris:6d} pieces={n_isl:5d} cut={n_cut:4d} parent={o.parent.name:12s} "
          f"pivot={tuple(round(c, 2) for c in o.matrix_world.translation)} {o.get('wingsim_positive', '')}")
bpy.ops.wm.save_as_mainfile(filepath=out_path, compress=True)
