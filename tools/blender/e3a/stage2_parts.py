"""Stage 2: select the loose pieces of the E-3A into named, animatable parts with hinge frames.

Usage: blender -b stage1.blend --python stage2_parts.py -- <out.blend>

Everything aircraft-specific (regions, hinge lines, engines, gear, rotodome) comes from config.py; the
selection, mirroring and hinge machinery is in tools/blender/common.
"""
import math
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
from common import hinges, scene  # noqa: E402
from common.islands import Box, Capsule, Index, mirror_name  # noqa: E402

V = mathutils.Vector
out_path = sys.argv[sys.argv.index("--") + 1]

idx = Index()
parts = idx.parts
report = {}   # part -> islands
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


# ----------------------------------------------------------------------------------------------
# 1. Rotodome: every piece of the radome above the struts, within its radius.
# ----------------------------------------------------------------------------------------------
R = C.ROTODOME_REGION
ax, ay = R["axis_xy"]
dome = [n for n, i in idx.infos.items()
        if i.center.z > R["min_z"] and math.hypot(i.center.x - ax, i.center.y - ay) < R["radius"]]
rotodome = build("rotodome", need(dome, "rotodome"))
rmn, rmx = scene.object_bounds(rotodome)
centre = V((0.5 * (rmn.x + rmx.x), 0.5 * (rmn.y + rmx.y), 0.5 * (rmn.z + rmx.z)))
# Local X = rotation axis pointing up (model +Z), origin at the dome centre. A positive rotation is
# right-handed about +Z: counter-clockwise seen from above (negative rpm turns it clockwise).
scene.set_frame(rotodome, centre, (0, 0, 1), up_hint=(0, -1, 0))
rotodome["wingsim_positive"] = "spin"
print(f"STAGE2 rotodome: {len(dome)} pieces, centre={tuple(round(c, 3) for c in centre)}, "
      f"diameter={0.5 * ((rmx.x - rmn.x) + (rmx.y - rmn.y)):.3f}, thickness={rmx.z - rmn.z:.3f}")

# ----------------------------------------------------------------------------------------------
# 2. Engines: fan discs (both TF33 fan stages and the spinner) and nacelle + pylon.
# ----------------------------------------------------------------------------------------------
for e in C.ENGINES:
    for num, sx in ((e["number"], 1), (e["mirror"], -1)):
        ax_x = e["axis_x"] * sx
        fan_cap = Capsule((ax_x, e["fan_y"][0], e["axis_z"]), (ax_x, e["fan_y"][1], e["axis_z"]), e["fan_r"])
        build(f"fan_{num}", need(idx.select(fan_cap, src=C.ENGINE_MATERIALS, test="box"), "fan"))
        nac = e["nacelle"] if sx > 0 else e["nacelle"].mirror()
        build(f"engine_{num}", need(idx.select(nac, src=C.ENGINE_MATERIALS), "nacelle"))


# ----------------------------------------------------------------------------------------------
# 3. Landing gear: wheels (round pieces), lower strut, leg. Each leg is one source mesh.
# ----------------------------------------------------------------------------------------------
def build_gear(g):
    gid = g["id"]
    members = [n for n in idx.free() if n.split(".")[0] == g["source"]]
    if "extra" in g:
        members += [n for n in idx.select(g["extra"], test="box") if n not in members]
    tyres = [n for n in members if idx.infos[n].size.z > 0.55 and abs(idx.infos[n].size.y - idx.infos[n].size.z) < 0.12
             and idx.infos[n].size.x < 0.55 and idx.infos[n].tris > 200]
    # One wheel per tyre; a tyre may be split into several pieces (sidewall slices), so merge boxes
    # on the same side of the leg axis.
    leg_x = g["pivot"][0]
    boxes = []
    for n in sorted(tyres, key=lambda n: (round(idx.infos[n].center.y, 1), abs(idx.infos[n].center.x))):
        i = idx.infos[n]
        for b in boxes:
            if (abs(i.center.y - b[0].y) < 0.15 and abs(i.center.z - b[0].z) < 0.15 and abs(i.center.x - b[0].x) < 0.3
                    and (i.center.x - leg_x) * (b[0].x - leg_x) > 0):
                b[1] = V([min(b[1][k], i.mn[k]) for k in range(3)])
                b[2] = V([max(b[2][k], i.mx[k]) for k in range(3)])
                b[0] = (b[1] + b[2]) * 0.5
                break
        else:
            boxes.append([i.center.copy(), i.mn.copy(), i.mx.copy()])
    wheels = []
    for k, (c, mn, mxx) in enumerate(boxes, start=1):
        inside = [n for n in members if n in idx.infos and n not in idx.assigned
                  and Box(mn - V((0.03,) * 3), mxx + V((0.03,) * 3)).contains(idx.infos[n].mn)
                  and Box(mn - V((0.03,) * 3), mxx + V((0.03,) * 3)).contains(idx.infos[n].mx)]
        w = build(f"wheel_{gid}_{k}", inside)
        scene.set_frame(w, c, (1 if c.x >= 0 else -1, 0, 0))
        w["wingsim_positive"] = "spin"
        wheels.append(w)
        print(f"STAGE2 wheel_{gid}_{k}: centre={tuple(round(v, 3) for v in c)} radius={0.5 * (mxx.z - mn.z):.3f} "
              f"width={mxx.x - mn.x:.3f} bottom={mn.z:.3f}")
    members = [n for n in members if n in idx.infos and n not in idx.assigned]
    lower = [n for n in members if idx.infos[n].mx.z < g["split_z"]]
    sl = build(f"strut_lower_{gid}", need(lower, "strut_lower"))
    smn, smx = scene.object_bounds(sl)
    scene.set_frame(sl, ((smn.x + smx.x) / 2, (smn.y + smx.y) / 2, smx.z), (1, 0, 0))
    leg = build(f"gear_{gid}", need([n for n in members if n not in lower], "gear leg"))
    pivot, gax = V(g["pivot"]), V(g["axis"])
    hinges.place_hinge(leg, pivot, pivot + gax, g["positive"])
    leg["wingsim_positive"] = "retract"
    print(f"STAGE2 gear_{gid}: {len(wheels)} wheels, pivot={tuple(round(c, 2) for c in pivot)}")


for g in C.GEAR:
    build_gear(g)


def outer_edge_hinge(obj):
    """Hinge along the door's outboard edge (largest |x|), at the height of that edge."""
    vs = scene.world_verts([obj])
    xo = max(abs(v.x) for v in vs)
    edge = [v for v in vs if abs(v.x) > xo - 0.05]
    z = sum(v.z for v in edge) / len(edge)
    x = xo if edge[0].x > 0 else -xo
    return V((x, min(v.y for v in vs), z)), V((x, max(v.y for v in vs), z))


for d in C.FUSELAGE_DOORS:
    for name, sx in ((d["name"], 1), (mirror_name(d["name"]), -1)):
        if sx < 0 and not d["mirror"]:
            continue
        obj = build(name, need(idx.select(d["box"] if sx > 0 else d["box"].mirror(), test="box"), name))
        p0, p1 = outer_edge_hinge(obj)
        hinges.place_hinge(obj, p0, p1, d["positive"])
        obj["wingsim_positive"] = "open"
        print(f"STAGE2 {name}: hinge {tuple(round(c, 2) for c in p0)} -> {tuple(round(c, 2) for c in p1)}")


# ----------------------------------------------------------------------------------------------
# 4. Wing and tail surfaces.
# ----------------------------------------------------------------------------------------------
def surface(defn, name, region, mirrored):
    obj = build(name, need(idx.select(region, max_size=defn.get("max_size")), name))
    h = defn["hinge"]
    if h == "le":
        p0, p1 = hinges.le_hinge_line(obj)
        if abs(p0.x) > abs(p1.x):
            p0, p1 = p1, p0
    else:
        p0, p1 = (V(h[1]), V(h[2])) if not mirrored else (mx(h[1]), mx(h[2]))
    hinges.place_hinge(obj, p0, p1, defn["positive"])


for d in C.WING_SURFACES:
    surface(d, d["name"], d["region"], False)
    surface(d, mirror_name(d["name"]), d["region"].mirror(), True)

for d in C.TAIL_SURFACES:
    surface(d, d["name"], d["region"], False)
    if d.get("mirror"):
        surface(d, mirror_name(d["name"]), d["region"].mirror(), True)

# Large wing skin panels first: the source layers skins over the control surfaces, so a big panel's
# centre can lie on an aileron and would otherwise be absorbed by it.
for side, box in (("R", C.WING_BOX), ("L", C.WING_BOX.mirror())):
    big = [n for n in idx.select(box, src=C.WING_MATERIALS) if max(idx.infos[n].size) > C.WING_SKIN_MIN_SIZE]
    build(f"wing_{side}", need(big, f"wing_{side} skins"))

# Small loose pieces lying on a movable part (panel lines, tabs, hinge fairings) follow it.
movable = [n for n in parts if not n.startswith(("engine_", "rotodome", "wing_"))]
absorbed = idx.absorb_leftovers(max_dist=0.02, only=movable)
print(f"STAGE2 absorbed onto movable parts: {sum(absorbed.values())} pieces")

# ----------------------------------------------------------------------------------------------
# 5. Static structure.
# ----------------------------------------------------------------------------------------------
build("wing_R", need(idx.select(C.WING_BOX, src=C.WING_MATERIALS), "wing_R"))
build("wing_L", need(idx.select(C.WING_BOX.mirror(), src=C.WING_MATERIALS), "wing_L"))
stab = build("stabilizer", need(idx.select(C.STABILIZER_BOX, src=C.TAIL_MATERIALS), "stabilizer"))
sp0, sp1 = V(C.STABILIZER_PIVOT[0]), V(C.STABILIZER_PIVOT[1])
# Positive = trailing edge down (the reference point is aft of the pivot line).
hinges.place_hinge(stab, sp0, sp1, "te_down", ref=V((0.0, sp0.y + 3.0, sp0.z)))
build("fuselage", idx.free())

# Engines and fans (fan local X forward: spin about local X; nacelle frame on the engine axis).
for e in C.ENGINES:
    for num, sx in ((e["number"], 1), (e["mirror"], -1)):
        ax_x = e["axis_x"] * sx
        scene.set_frame(parts[f"fan_{num}"], (ax_x, e["fan_y"][0], e["axis_z"]), (0, -1, 0))
        parts[f"fan_{num}"]["wingsim_positive"] = "spin"
        nmn, _ = scene.object_bounds(parts[f"engine_{num}"])
        scene.set_frame(parts[f"engine_{num}"], (ax_x, nmn.y, e["axis_z"]), (0, -1, 0))

# ----------------------------------------------------------------------------------------------
# 6. Hierarchy.
# ----------------------------------------------------------------------------------------------
root = scene.new_empty(C.ROOT)
hierarchy = {"fuselage": C.ROOT, "wing_L": C.ROOT, "wing_R": C.ROOT, "stabilizer": C.ROOT, "rudder": C.ROOT,
             "elevator_L": "stabilizer", "elevator_R": "stabilizer", "rotodome": "fuselage",
             "gear_nose": "fuselage"}
for e in C.ENGINES:
    for num, side in ((e["number"], "R"), (e["mirror"], "L")):
        hierarchy[f"engine_{num}"] = f"wing_{side}"
        hierarchy[f"fan_{num}"] = f"engine_{num}"
for name in parts:
    if name in hierarchy:
        continue
    side = "L" if "_L" in name else ("R" if "_R" in name else None)
    if name.startswith(("spoiler_", "aileron_", "flap_", "krueger_", "gear_main_")):
        hierarchy[name] = f"wing_{side}"
    elif name.startswith("strut_lower_"):
        hierarchy[name] = "gear_" + name[len("strut_lower_"):]
    elif name.startswith("wheel_"):
        hierarchy[name] = "strut_lower_" + name[len("wheel_"):].rsplit("_", 1)[0]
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
    o.data.calc_loop_triangles()
    mn, mxx = scene.object_bounds(o)
    print(f"STAGE2 {name:18s} tris={len(o.data.loop_triangles):6d} pieces={report.get(name, 0):5d} "
          f"parent={o.parent.name:14s} pivot={tuple(round(c, 2) for c in o.matrix_world.translation)} "
          f"{o.get('wingsim_positive', ''):8s} bounds={tuple(round(c, 2) for c in mn)}..{tuple(round(c, 2) for c in mxx)}")
bpy.ops.wm.save_as_mainfile(filepath=out_path, compress=True)
