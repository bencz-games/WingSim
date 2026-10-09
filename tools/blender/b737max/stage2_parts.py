"""Stage 2: split the flattened model into named, animatable parts with pivots on their hinges.

Usage: blender -b stage1.blend --python stage2_parts.py -- <out.blend>
"""
import math
import os
import sys

import bmesh
import bpy
import mathutils
from mathutils.bvhtree import BVHTree

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lib  # noqa: E402
import parts_b737max as P  # noqa: E402

out_path = sys.argv[sys.argv.index("--") + 1]
MIRROR_TOL = 0.03
ABSORB_DIST = 0.04


# ----------------------------------------------------------------------------------------------
# Index
# ----------------------------------------------------------------------------------------------
class Info:
    __slots__ = ("obj", "mn", "mx", "tris", "group")

    def __init__(self, obj):
        self.obj = obj
        self.mn, self.mx = lib.object_bounds(obj)
        obj.data.calc_loop_triangles()
        self.tris = len(obj.data.loop_triangles)
        self.group = obj.get("src_group", "")

    @property
    def center(self):
        return (self.mn + self.mx) * 0.5


infos = {o.name: Info(o) for o in lib.mesh_objects()}
assigned = {}  # object name -> part name


def free(names):
    return [n for n in names if n in infos and n not in assigned]


_mirrored = set()


def mirror_of(name, tol=MIRROR_TOL):
    """Left-hand counterpart: mirrored bounds, same triangle count, preferably the same materials."""
    s = infos[name]
    mats = {m.name for m in s.obj.data.materials if m}
    candidates = []
    for n, i in infos.items():
        if n == name or n in _mirrored or n in assigned or abs(i.tris - s.tris) > 2:
            continue
        if (abs(i.mn.x + s.mx.x) < tol and abs(i.mx.x + s.mn.x) < tol
                and abs(i.mn.y - s.mn.y) < tol and abs(i.mx.y - s.mx.y) < tol
                and abs(i.mn.z - s.mn.z) < tol and abs(i.mx.z - s.mx.z) < tol):
            same = mats == {m.name for m in i.obj.data.materials if m}
            candidates.append((not same, n))
    if not candidates:
        raise RuntimeError(f"No mirror counterpart for {name}")
    best = min(candidates)[1]
    _mirrored.add(best)
    return best


def world_verts(objs):
    return [o.matrix_world @ v.co for o in objs for v in o.data.vertices]


def bvh_for(objs):
    verts, polys = [], []
    for o in objs:
        base = len(verts)
        verts += [o.matrix_world @ v.co for v in o.data.vertices]
        polys += [[base + i for i in p.vertices] for p in o.data.polygons]
    return BVHTree.FromPolygons(verts, polys)


def absorb(seed_names, group, max_tris=400):
    """Unassigned objects lying on the seeds' surface (panel lines, tabs, hinge covers)."""
    seeds = [infos[n].obj for n in seed_names]
    tree = bvh_for(seeds)
    mn = mathutils.Vector([min(infos[n].mn[i] for n in seed_names) - 0.05 for i in range(3)])
    mx = mathutils.Vector([max(infos[n].mx[i] for n in seed_names) + 0.05 for i in range(3)])
    found = []
    for n, i in infos.items():
        if n in assigned or n in seed_names or i.group != group or i.tris > max_tris:
            continue
        if any(i.mn[k] < mn[k] or i.mx[k] > mx[k] for k in range(3)):
            continue
        if all(tree.find_nearest(v, ABSORB_DIST)[0] is not None for v in world_verts([i.obj])):
            found.append(n)
    return found


def claim(names, part):
    for n in names:
        if n in assigned:
            raise RuntimeError(f"{n} already assigned to {assigned[n]} (wanted {part})")
        assigned[n] = part


def build_part(part, names):
    claim(names, part)
    return lib.join([infos[n].obj for n in names], part)


# ----------------------------------------------------------------------------------------------
# Hinges
# ----------------------------------------------------------------------------------------------
def hinge_points(obj, edge):
    """Inboard/outboard points of the forward ("le") or aft ("te") edge of a spanwise surface."""
    vs = world_verts([obj])
    ax = [abs(v.x) for v in vs]
    lo, hi = min(ax), max(ax)
    band = 0.06 * (hi - lo) + 0.02

    def edge_point(subset):
        if edge == "le":
            ext = min(v.y for v in subset)
            pts = [v for v in subset if v.y <= ext + 0.03]
        else:
            ext = max(v.y for v in subset)
            pts = [v for v in subset if v.y >= ext - 0.03]
        return sum(pts, mathutils.Vector()) / len(pts)

    inner = edge_point([v for v in vs if abs(v.x) <= lo + band])
    outer = edge_point([v for v in vs if abs(v.x) >= hi - band])
    return inner, outer


def place_pivot(obj, hinge, positive):
    if hinge == "none":
        mn, mx = lib.object_bounds(obj)
        lib.set_frame(obj, (mn + mx) * 0.5, (-1, 0, 0))
        return
    inner, outer = hinge_points(obj, hinge)
    axis = outer - inner
    # Orient local X so that a positive rotation is the natural deployment direction.
    # Rotating about an axis pointing to world -X moves aft points down.
    wants_minus_x = positive in ("te_down",)
    if positive in ("te_up", "le_down"):
        wants_minus_x = False
    if (axis.x < 0) != wants_minus_x:
        axis = -axis
    lib.set_frame(obj, inner, axis)
    obj["wingsim_positive"] = positive


# ----------------------------------------------------------------------------------------------
# Rudder: cut the fin along the hinge line
# ----------------------------------------------------------------------------------------------
def fin_chord_at(objs, z):
    ys = [v.y for v in world_verts(objs) if abs(v.z - z) < 0.06 and abs(v.x) < 0.45]
    return min(ys), max(ys)


def cut_rudder():
    fin = [i.obj for n, i in infos.items() if n not in assigned and i.group == "group_72"
           and i.mx.z > P.RUDDER_Z_RANGE[0] and i.mn.y > 30.0 and i.mn.x > -0.5 and i.mx.x < 0.5]
    z_lo, z_hi = P.RUDDER_Z_RANGE
    le_lo, te_lo = fin_chord_at(fin, z_lo + 0.05)
    le_hi, te_hi = fin_chord_at(fin, z_hi - 0.05)
    h_lo = mathutils.Vector((0, le_lo + P.RUDDER_HINGE_CHORD * (te_lo - le_lo), z_lo))
    h_hi = mathutils.Vector((0, le_hi + P.RUDDER_HINGE_CHORD * (te_hi - le_hi), z_hi))
    hinge_dir = (h_hi - h_lo).normalized()
    plane_no = hinge_dir.cross(mathutils.Vector((1, 0, 0))).normalized()
    if plane_no.y < 0:
        plane_no = -plane_no  # points aft

    pieces = []
    for o in fin:
        bm = bmesh.new()
        bm.from_mesh(o.data)
        for co, no in ((h_lo, plane_no), ((0, 0, z_lo), (0, 0, 1)), ((0, 0, z_hi), (0, 0, 1))):
            geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
            bmesh.ops.bisect_plane(bm, geom=geom, dist=1e-5, plane_co=co, plane_no=no)

        def is_rudder(f):
            c = f.calc_center_median()
            return (c - h_lo).dot(plane_no) > 0 and z_lo < c.z < z_hi and abs(c.x) < 0.45

        rudder_faces = [f for f in bm.faces if is_rudder(f)]
        if not rudder_faces:
            bm.free()
            continue
        part_bm = bm.copy()
        bmesh.ops.delete(part_bm, geom=[f for f in part_bm.faces if not is_rudder(f)], context='FACES')
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if is_rudder(f)], context='FACES')
        bm.to_mesh(o.data)
        bm.free()
        me = bpy.data.meshes.new(o.name + "_rudder")
        part_bm.to_mesh(me)
        part_bm.free()
        for m in o.data.materials:
            me.materials.append(m)
        piece = bpy.data.objects.new(me.name, me)
        bpy.context.scene.collection.objects.link(piece)
        pieces.append(piece)

    # Rounded rudder nose so no gap opens when it deflects (half-thickness at the hinge line).
    half_t = []
    for z in (z_lo + 0.1, z_hi - 0.1):
        t = z_lo + (z - z_lo)
        hy = h_lo.y + (h_hi.y - h_lo.y) * (z - z_lo) / (z_hi - z_lo)
        xs = [abs(v.x) for v in world_verts(fin) if abs(v.z - z) < 0.08 and abs(v.y - hy) < 0.08]
        half_t.append(max(xs) * 0.97 if xs else 0.08)
    nose = make_tapered_cylinder("rudder_nose", h_lo, h_hi, half_t[0], half_t[1], fin[0].data.materials[0])
    pieces.append(nose)

    rudder = lib.join(pieces, "rudder")
    lib.set_frame(rudder, h_lo, hinge_dir, up_hint=(0, -1, 0))
    rudder["wingsim_positive"] = "te_right"
    for o in fin:
        infos[o.name] = Info(o)
    return rudder


def make_tapered_cylinder(name, p0, p1, r0, r1, material, segments=16):
    bm = bmesh.new()
    axis = (p1 - p0).normalized()
    u = axis.orthogonal().normalized()
    v = axis.cross(u)
    rings = []
    for p, r in ((p0, r0), (p1, r1)):
        rings.append([bm.verts.new(p + (u * math.cos(a) + v * math.sin(a)) * r)
                      for a in (2 * math.pi * k / segments for k in range(segments))])
    for k in range(segments):
        k2 = (k + 1) % segments
        bm.faces.new((rings[0][k], rings[0][k2], rings[1][k2], rings[1][k]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.materials.append(material)
    obj = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(obj)
    return obj


# ----------------------------------------------------------------------------------------------
# Build
# ----------------------------------------------------------------------------------------------
parts = {}


def build_surface(defn, side_name, seeds):
    names = seeds + absorb(seeds, infos[seeds[0]].group)
    obj = build_part(side_name, names)
    place_pivot(obj, defn["hinge"], defn["positive"])
    parts[side_name] = obj


# Resolve every left-hand counterpart up front, before any join removes the right-hand seeds.
left_seeds = {d["name"]: [mirror_of(n) for n in d["seeds"]] for d in P.WING_PARTS}
left_inlet = [mirror_of(n, 0.1) for n in P.ENGINE_INLET_SEEDS_R]
left_reverser = [mirror_of(n, 0.1) for n in P.REVERSER_SEEDS_R]

# 1. Wing movables (right seeds + mirrored left).
for d in P.WING_PARTS:
    build_surface(d, d["name"], d["seeds"])
    build_surface(d, d["name"].replace("_R", "_L"), left_seeds[d["name"]])

# 2. Elevators (both sides listed explicitly).
for d in P.TAIL_PARTS:
    build_surface(d, d["name"], d["seeds"])

# 3. Engines: fan disc + reverser sleeve + static nacelle/pylon.
for side, inlet in (("R", P.ENGINE_INLET_SEEDS_R), ("L", left_inlet)):
    imn = mathutils.Vector([min(infos[n].mn[k] for n in inlet) for k in range(3)])
    imx = mathutils.Vector([max(infos[n].mx[k] for n in inlet) for k in range(3)])
    inlet_c = (imn + imx) * 0.5
    fan_y0, fan_y1 = imx.y - 0.25, imx.y + 0.85

    # The LEAP-1B nacelle is not circular (flattened lower lip), so the inlet box centre is not the
    # engine axis. The spinner is axisymmetric: its box centre is the true axis.
    spinner_candidates = [i for n, i in infos.items() if n not in assigned and i.group == "group_1"
                          and i.mn.y >= fan_y0 and i.mx.y <= fan_y1
                          and (i.mx.x - i.mn.x) < 0.8 and (i.mx.z - i.mn.z) < 0.8
                          and math.hypot(i.center.x - inlet_c.x, i.center.z - inlet_c.z) < 0.3]
    spinner = max(spinner_candidates, key=lambda i: i.tris)
    axis_c = mathutils.Vector((spinner.center.x, inlet_c.y, spinner.center.z))

    def in_fan(i):
        if i.group != "group_1" or i.mn.y < fan_y0 or i.mx.y > fan_y1:
            return False
        corners = [(x, z) for x in (i.mn.x, i.mx.x) for z in (i.mn.z, i.mx.z)]
        return all(math.hypot(x - axis_c.x, z - axis_c.z) < 0.97 for x, z in corners)

    fan_names = [n for n, i in infos.items() if n not in assigned and in_fan(i)]
    fan = build_part(f"fan_{side}", fan_names)
    lib.set_frame(fan, (axis_c.x, fan_y0, axis_c.z), (0, -1, 0))
    print(f"STAGE2 fan_{side}: {len(fan_names)} pieces, axis x={axis_c.x:.3f} z={axis_c.z:.3f} (inlet centre z={inlet_c.z:.3f})")
    parts[fan.name] = fan

    rev_seeds = P.REVERSER_SEEDS_R if side == "R" else left_reverser
    rev = build_part(f"reverser_{side}", rev_seeds + absorb(rev_seeds, "group_1"))
    rmn, rmx = lib.object_bounds(rev)
    lib.set_frame(rev, (axis_c.x, rmn.y, axis_c.z), (0, -1, 0))
    parts[rev.name] = rev

    def in_nacelle(i):
        c = i.center
        return (i.group == "group_1" and abs(c.x - axis_c.x) < 1.3 and c.z < axis_c.z + 1.6
                and imn.y - 0.2 < c.y < imx.y + 7.5 and (i.mx.x - i.mn.x) < 3.0)

    nac = build_part(f"engine_{side}", [n for n, i in infos.items() if n not in assigned and in_nacelle(i)])
    lib.set_frame(nac, (axis_c.x, imn.y, axis_c.z), (0, -1, 0))
    parts[nac.name] = nac

# 4. Rudder (cut from the fin before the fuselage is assembled).
parts["rudder"] = cut_rudder()

# 5. Landing gear.
gear_groups = ("group_50", "group_62")


def gear_zone(i):
    c = i.center
    if i.group not in gear_groups:
        return None
    if P.NOSE_GEAR_Y[0] < c.y < P.NOSE_GEAR_Y[1]:
        return "nose"
    if P.MAIN_GEAR_Y[0] < c.y < P.MAIN_GEAR_Y[1]:
        return "main_L" if c.x > 0 else "main_R"
    return None


for gid in ("nose", "main_L", "main_R"):
    members = [n for n, i in infos.items() if n not in assigned and gear_zone(i) == gid]
    doors = [n for n in members if infos[n].group == "group_62"]
    leg = [n for n in members if infos[n].group == "group_50"]

    # Wheels: one per tyre (tyres use 'material_7'); hubs/brakes are inside the tyre's box.
    tyres = [n for n in leg if any(m and m.name.startswith("material_7") for m in infos[n].obj.data.materials)
             and infos[n].mx.z - infos[n].mn.z > 0.4]
    tyre_boxes = []
    for n in sorted(tyres, key=lambda n: infos[n].center.x):
        i = infos[n]
        if not any((i.center - b[0]).length < 0.15 for b in tyre_boxes):
            tyre_boxes.append((i.center, i.mn, i.mx))
    axle_z = None
    for k, (c, mn, mx) in enumerate(tyre_boxes, start=1):
        inside = [n for n in leg if n not in assigned
                  and all(mn[a] - 0.03 <= infos[n].mn[a] and infos[n].mx[a] <= mx[a] + 0.03 for a in range(3))]
        wheel = build_part(f"wheel_{gid}_{k}", inside)
        side_sign = 1 if c.x >= 0 else -1
        lib.set_frame(wheel, c, (side_sign, 0, 0))
        parts[wheel.name] = wheel
        axle_z = c.z if axle_z is None else max(axle_z, c.z)
        tyre_radius = 0.5 * (mx.z - mn.z)

    leg = [n for n in leg if n not in assigned]
    lower = [n for n in leg if infos[n].mx.z < axle_z + 0.6 * tyre_radius]
    strut_lower = build_part(f"strut_lower_{gid}", lower)
    smn, smx = lib.object_bounds(strut_lower)
    lib.set_frame(strut_lower, ((smn.x + smx.x) / 2, (smn.y + smx.y) / 2, smx.z), (1, 0, 0))
    parts[strut_lower.name] = strut_lower

    gear = build_part(f"gear_{gid}", [n for n in leg if n not in assigned])
    gmn, gmx = lib.object_bounds(gear)
    top = [v for v in world_verts([gear]) if v.z > gmx.z - 0.05]
    pivot = sum(top, mathutils.Vector()) / len(top)
    # 737: nose gear retracts forward (lateral axis); main gears retract inboard (fore-aft axis).
    # Axes are chosen so that a positive rotation about local X retracts the gear.
    lib.set_frame(gear, pivot, (-1, 0, 0) if gid == "nose" else (0, 1 if gid == "main_L" else -1, 0))
    gear["wingsim_positive"] = "retract"
    parts[gear.name] = gear

    if gid == "nose":
        for side, sel in (("L", lambda i: i.center.x > 0.1), ("R", lambda i: i.center.x < -0.1)):
            names = [n for n in doors if n not in assigned and sel(infos[n])]
            if names:
                door = build_part(f"door_nose_{side}", names)
                dmn, dmx = lib.object_bounds(door)
                lib.set_frame(door, ((dmn.x + dmx.x) / 2, dmn.y, dmx.z), (0, 1, 0))
                parts[door.name] = door
    else:
        side = gid[-1]
        strut_doors = [n for n in doors if n not in assigned and abs(infos[n].center.x) > 1.95]
        bay_doors = [n for n in doors if n not in assigned and abs(infos[n].center.x) <= 1.95]
        if strut_doors:
            d = build_part(f"door_strut_{side}", strut_doors)
            dmn, dmx = lib.object_bounds(d)
            lib.set_frame(d, ((dmn.x + dmx.x) / 2, (dmn.y + dmx.y) / 2, dmx.z), (0, 1, 0))
            parts[d.name] = d
        if bay_doors:
            d = build_part(f"door_main_{side}", bay_doors)
            dmn, dmx = lib.object_bounds(d)
            lib.set_frame(d, ((dmn.x + dmx.x) / 2, (dmn.y + dmx.y) / 2, dmx.z), (0, 1, 0))
            parts[d.name] = d

# 6. Static structure.
for side, sel in (("L", lambda i: i.center.x > 0), ("R", lambda i: i.center.x <= 0)):
    parts[f"wing_{side}"] = build_part(
        f"wing_{side}", [n for n, i in infos.items() if n not in assigned and i.group == "group_1" and sel(i)])

stab = build_part("stabilizer", [n for n, i in infos.items() if n not in assigned and i.group == "group_43"])
elev_pivot = parts["elevator_R"].matrix_world.translation
lib.set_frame(stab, (0, elev_pivot.y - 0.45, elev_pivot.z), (-1, 0, 0))
parts["stabilizer"] = stab

parts["fuselage"] = build_part("fuselage", [n for n in infos if n not in assigned])

# 7. Two-sided movable plates + back-face culling everywhere.
def ensure_two_sided(obj):
    """Adds a flipped copy of every face that has no coincident back face (thin moving plates)."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    key = lambda f: tuple(sorted(tuple(round(c, 4) for c in v.co) for v in f.verts))
    counts = {}
    for f in bm.faces:
        counts[key(f)] = counts.get(key(f), 0) + 1
    singles = [f for f in bm.faces if counts[key(f)] == 1]
    dup = bmesh.ops.duplicate(bm, geom=singles)
    new_faces = [g for g in dup["geom"] if isinstance(g, bmesh.types.BMFace)]
    bmesh.ops.reverse_faces(bm, faces=new_faces)
    bm.to_mesh(obj.data)
    bm.free()
    return len(new_faces)


TWO_SIDED = ("slat_", "krueger_", "spoiler_", "aileron_", "flap_L", "flap_R", "elevator_", "rudder", "door_")
added = sum(ensure_two_sided(o) for n, o in parts.items() if n.startswith(TWO_SIDED))
print(f"STAGE2 two-sided faces added: {added}")
for m in bpy.data.materials:
    m.use_backface_culling = True

# 8. Hierarchy.
root = bpy.data.objects.new("b737max8", None)
bpy.context.scene.collection.objects.link(root)
hierarchy = {
    "fuselage": "b737max8", "wing_L": "b737max8", "wing_R": "b737max8", "stabilizer": "b737max8",
    "rudder": "b737max8", "elevator_L": "stabilizer", "elevator_R": "stabilizer",
}
for name in parts:
    if name in hierarchy:
        continue
    side = "L" if name.endswith("_L") or "_L_" in name or name.endswith("L1") else None
    for s in ("L", "R"):
        if f"_{s}" in name:
            side = s
    if name.startswith(("slat_", "krueger_", "spoiler_", "aileron_", "flap_", "engine_")):
        hierarchy[name] = f"wing_{side}"
    elif name.startswith(("fan_", "reverser_")):
        hierarchy[name] = f"engine_{side}"
    elif name.startswith("gear_"):
        hierarchy[name] = "fuselage" if name == "gear_nose" else f"wing_{side}"
    elif name.startswith("strut_lower_"):
        hierarchy[name] = "gear_" + name[len("strut_lower_"):]
    elif name.startswith("wheel_"):
        gid = name[len("wheel_"):].rsplit("_", 1)[0]
        hierarchy[name] = "strut_lower_" + gid
    elif name.startswith("door_strut_"):
        hierarchy[name] = f"gear_main_{side}"
    elif name.startswith("door_"):
        hierarchy[name] = "fuselage"
for child, parent in hierarchy.items():
    lib.parent_keep_transform(parts[child], parts[parent] if parent in parts else root)

lib.purge_orphans()
print("STAGE2 parts:", len(parts))
for name in sorted(parts):
    o = parts[name]
    o.data.calc_loop_triangles()
    print(f"STAGE2 {name:18s} tris={len(o.data.loop_triangles):6d} parent={o.parent.name:12s} "
          f"pivot={tuple(round(c, 2) for c in o.matrix_world.translation)}")
bpy.ops.wm.save_as_mainfile(filepath=out_path, compress=True)
