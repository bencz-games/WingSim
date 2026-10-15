"""Stage 4 of the FlightGear converter (research 14 E1 §5): the flexible-wing rig on the converted airframe.

FlightGear models have rigid wings; WingSim bends them with the `structure.beam` component (docs/AEROELASTICITY.md).
This stage splits the static wing mesh into `wing_L`/`wing_R`, parents the wing-mounted animation groups (ailerons,
spoilers, flaps and their fairings, slats, landing lights) to their wing, and runs the shared rig builder
(`common/rig.py`): a bone chain along the elastic axis, the low-poly wing bisected at every bone station and half
station so it bends smoothly, linear-blend weights on the spanwise coordinate, and every wing-mounted node moved onto
the bone at its spanwise centre (its hinge then follows the bending). Engines are a separate part: the runtime
attaches each engine to the bone named in `model.json` (`rig.json` lists the bone of every station).
"""
import re

import bpy
import mathutils

from common import meshes, rig as wingrig, scene as lib
from fgconvert.stage_parts import split_by_side


def rig_airframe(cfg, builder):
    wing = builder.statics.get("wing")
    if wing is None:
        raise RuntimeError("airframe has no 'wing' static mesh (config STATIC_SPLIT)")
    sides = split_by_side(wing, "wing_L", "wing_R")
    root = builder.root
    for rec in builder.info:
        if rec["node"] == "wing" and rec["kind"] == "static":
            rec["node"] = "wing_L"
            builder.info.append({"node": "wing_R", "kind": "static", "objects": rec["objects"]})
            break
    for o in sides.values():
        lib.parent_keep_transform(o, root)
    split_tip_devices(cfg, builder, root)
    mounted = [re.compile(p) for p in cfg.WING_MOUNTED]
    moved = 0
    for o in list(root.children):
        if o.name.startswith("wing_") or not any(r.search(o.name) for r in mounted):
            continue
        # The side of the geometry (a split tip device keeps the origin of the node it came from, on the centre line).
        side = "L" if geometry_centre_x(o) > 0 else "R"
        lib.parent_keep_transform(o, sides[side])
        moved += 1
    r = cfg.RIG
    stations = [r["side_of_body"] + (r["tip_station"] - r["side_of_body"]) * k / r["segments"] for k in range(r["segments"] + 1)]
    for o in list(sides["L"].children) + list(sides["R"].children):
        segment_surface(o, stations, builder, getattr(cfg, "SEGMENT_SPAN", 0))
    rig_cfg = wingrig.WingRig(root_object=root.name, side_of_body=r["side_of_body"], tip_station=r["tip_station"],
                              segments=r["segments"], elastic_axis_chord=r["elastic_axis_chord"],
                              chord_method="section", root_head=r["root_head"], root_tail=r["root_tail"],
                              straight_axis=r.get("straight_axis", False), attach_by_geometry=True)

    def refine(w, stations):
        xs = [abs(p.x) for p in stations]
        cuts = sorted(set(xs + [0.5 * (a + b) for a, b in zip(xs, xs[1:])]))
        before = len(w.data.vertices)
        meshes.subdivide_spanwise(w, [x * (1 if w.name.endswith("_L") else -1) for x in cuts], axis=0)
        print(f"STAGE4 {w.name}: spanwise cuts {len(cuts)}, vertices {before} -> {len(w.data.vertices)}")

    rig, stations = wingrig.rig_wings(rig_cfg, before_skin=refine)
    print(f"STAGE4 wing-mounted nodes: {moved}")
    bones = []
    for side, pts in stations.items():
        for k in range(1, len(pts)):
            head, tail = pts[k - 1], pts[k]
            bones.append({"name": f"wing_{side}_{k:02d}", "side": side, "head": list(head), "tail": list(tail),
                          "head_body": model_to_body(head), "tail_body": model_to_body(tail)})
    return {"rig": rig.name, "segments": r["segments"], "side_of_body": r["side_of_body"],
            "tip_station": r["tip_station"], "elastic_axis_chord": r["elastic_axis_chord"], "bones": bones}


def _span(o):
    xs = []
    for m in [o] + list(o.children_recursive):
        if m.type == 'MESH' and len(m.data.vertices):
            mn, mx = lib.object_bounds(m)
            xs += [abs(mn.x), abs(mx.x)]
    return (min(xs), max(xs)) if xs else None


def _copy_subtree(obj, suffix, parent):
    dup = obj.copy()
    if obj.data is not None:
        dup.data = obj.data.copy()
    bpy.context.scene.collection.objects.link(dup)
    dup.name = obj.name + suffix
    dup.parent = parent
    dup.matrix_parent_inverse = obj.matrix_parent_inverse.copy()
    out = {obj.name: dup}
    for c in obj.children:
        out.update(_copy_subtree(c, suffix, dup))
    return out


def _keep_between(o, lo, hi):
    """Cuts a mesh object to the faces between |x| = lo and hi (world), bisecting the faces that cross."""
    import bmesh
    me = o.data
    bm = bmesh.new()
    bm.from_mesh(me)
    mw = o.matrix_world
    inv = mw.inverted()
    sign = 1.0 if sum((mw @ v.co).x for v in bm.verts) >= 0 else -1.0
    for x, keep_above in ((lo, True), (hi, False)):
        co = inv @ mathutils.Vector((sign * x, 0, 0))
        no = (inv.to_3x3().transposed().inverted() @ mathutils.Vector((sign, 0, 0))).normalized()
        geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
        bmesh.ops.bisect_plane(bm, geom=geom, plane_co=co, plane_no=no, clear_inner=keep_above, clear_outer=not keep_above)
    bm.to_mesh(me)
    bm.free()


def segment_surface(o, stations, builder, max_span):
    """A movable wing surface longer than `max_span` (a 10 m slat, the outer flap, the aileron) becomes one copy of its
    node chain per rig bone it spans, each cut to that bone's stations and riding that bone, every copy animated like the
    original (its records duplicated). A rigid surface on the bending wing opens at its ends (25 cm on the outer slat
    at a 2.5 g pull); the segments follow the curve within millimetres."""
    if max_span <= 0:
        return
    span = _span(o)
    if span is None or span[1] - span[0] <= max_span:
        return
    lo, hi = span
    cuts = [s for s in stations if lo + 0.3 < s < hi - 0.3]
    bounds = [lo - 0.01] + cuts + [hi + 0.01]
    names = [o.name] + [c.name for c in o.children_recursive]
    parent = o.parent
    made = []
    for k in range(len(bounds) - 1):
        copies = _copy_subtree(o, f"_s{k + 1}", parent)
        for c in copies.values():
            if c.type == 'MESH':
                _keep_between(c, bounds[k], bounds[k + 1])
        made.append(copies)
    for name in reversed(names):
        bpy.data.objects.remove(bpy.data.objects[name], do_unlink=True)
    for rec in list(builder.info):
        if rec["node"] in names:
            builder.info.remove(rec)
            for k, copies in enumerate(made):
                dup = {**rec, "node": copies[rec["node"]].name}
                if rec.get("parent") in copies:
                    dup["parent"] = copies[rec["parent"]].name
                builder.info.append(dup)
    print(f"STAGE4 {names[0]}: |x| {lo:.2f}..{hi:.2f} m in {len(made)} segments at {[round(c, 2) for c in cuts]}")


def geometry_centre_x(o):
    """Spanwise centre (model x) of a node's geometry, its descendants' included; the origin when it has none (a hinge
    origin can sit on the other side of the centre line from the part it moves)."""
    xs = []
    for m in [o] + list(o.children_recursive):
        if m.type == 'MESH' and len(m.data.vertices):
            mn, mx = lib.object_bounds(m)
            xs += [mn.x, mx.x]
    return 0.5 * (min(xs) + max(xs)) if xs else o.matrix_world.translation.x


def split_tip_devices(cfg, builder, root):
    """Nodes holding both wings' tip devices (config WING_TIP_SPLIT) become <name>_L and <name>_R, each with its side's
    geometry and children, so each can ride its own wing's tip bone; the node's animation record is kept for both."""
    for pattern in getattr(cfg, "WING_TIP_SPLIT", []):
        rx = re.compile(pattern)
        for o in [c for c in root.children if rx.search(c.name)]:
            name = o.name
            kids = list(o.children)
            for k in kids:
                lib.parent_keep_transform(k, root)
            if o.type == 'MESH':
                halves = split_by_side(o, f"{name}_L", f"{name}_R")
            else:
                halves = {}
                for side in ("L", "R"):
                    e = lib.new_empty(f"{name}_{side}")
                    e.matrix_world = o.matrix_world.copy()
                    halves[side] = e
                bpy.data.objects.remove(o, do_unlink=True)
            for h in halves.values():
                lib.parent_keep_transform(h, root)
            for k in kids:
                mn, mx = lib.object_bounds(k) if k.type == 'MESH' else (k.matrix_world.translation,) * 2
                lib.parent_keep_transform(k, halves["L" if 0.5 * (mn.x + mx.x) > 0 else "R"])
            for rec in list(builder.info):
                if rec["node"] == name:
                    rec["node"] = f"{name}_L"
                    builder.info.append({**rec, "node": f"{name}_R"})
            print(f"STAGE4 {name}: split into {name}_L / {name}_R ({len(kids)} children)")


def model_to_body(p):
    """Blender model space -> aircraft body axes (X fwd, Y right, Z down) from the nose datum."""
    p = mathutils.Vector(p)
    return [-p.y, -p.x, -p.z]


def bone_for_station(rig_info, side, abs_x):
    """Name of the bone whose span contains |x| (the attachment of an engine or another rigid part)."""
    for b in rig_info["bones"]:
        if b["side"] != side:
            continue
        lo, hi = abs(b["head"][0]), abs(b["tail"][0])
        if lo <= abs_x <= hi:
            return b["name"]
    return None
