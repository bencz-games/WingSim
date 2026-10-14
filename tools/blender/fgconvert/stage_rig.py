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
    mounted = [re.compile(p) for p in cfg.WING_MOUNTED]
    moved = 0
    for o in list(root.children):
        if o.name.startswith("wing_") or not any(r.search(o.name) for r in mounted):
            continue
        side = "L" if o.matrix_world.translation.x > 0 else "R"
        lib.parent_keep_transform(o, sides[side])
        moved += 1
    r = cfg.RIG
    rig_cfg = wingrig.WingRig(root_object=root.name, side_of_body=r["side_of_body"], tip_station=r["tip_station"],
                              segments=r["segments"], elastic_axis_chord=r["elastic_axis_chord"],
                              chord_method="section", root_head=r["root_head"], root_tail=r["root_tail"],
                              straight_axis=r.get("straight_axis", False))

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
