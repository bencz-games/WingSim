"""Flexible-wing rig: a chain of bones along each wing's elastic axis, linear-blend skinning keyed on
the spanwise coordinate |x|, and rigid attachment of every wing-mounted part to the nearest bone.

Rig layout (one armature, "wing_rig"):
  wing_root                    fixed, on the centre line
  ├── wing_L_01 … wing_L_NN    beam segments from the side of body to the tip
  └── wing_R_01 … wing_R_NN
Bone local axes: Y = spanwise outboard, Z = up (roll aligned), X = Y × Z.
A positive rotation about a bone's local X raises the tip on both wings (bending).
"""
from dataclasses import dataclass, field
from typing import Callable, Optional

import bpy
import mathutils

from . import scene


@dataclass
class WingRig:
    root_object: str                       # name of the aircraft root empty
    side_of_body: float                    # |x| where the wing leaves the fuselage (m)
    tip_station: float                     # |x| of the last regular bone's tail (m)
    segments: int = 10
    elastic_axis_chord: float = 0.40       # fraction of local chord from the leading edge
    root_head: tuple = (0.0, 18.0, -1.2)
    root_tail: tuple = (0.0, 18.0, -0.7)
    # "vertices": chord from vertices near the station (dense meshes);
    # "section" : chord from an exact planar section (low-poly meshes with long faces).
    chord_method: str = "vertices"
    # Optional extra bone (e.g. a winglet): f(wing, pts) -> tail point or None.
    tip_bone: Optional[Callable] = None
    wing_names: dict = field(default_factory=lambda: {"L": "wing_L", "R": "wing_R"})
    # Straight elastic axis: the stations are a least-squares line through the section points (the root station, biased
    # by a wing-to-body fairing, left out of the fit), so the bone joints are the nodes of a straight beam
    # (StructureBeamDefinition: elastic axis from root to tip).
    straight_axis: bool = False
    # Attach a wing child by the spanwise centre of its geometry and its descendants' (an empty hinge node of a flap
    # chain has its origin at the whole flap's hinge; a segment of it belongs to the bone over its own geometry).
    attach_by_geometry: bool = False


def elastic_axis_point(wing, abs_x, cfg):
    sign = 1 if wing.name.endswith("_L") else -1
    if cfg.chord_method == "section":
        sl = scene.section_points([wing], 0, sign * abs_x)
    else:
        vs = [wing.matrix_world @ v.co for v in wing.data.vertices]
        sl = [v for v in vs if abs(abs(v.x) - abs_x) < 0.15]
    le, te = min(v.y for v in sl), max(v.y for v in sl)
    y = le + cfg.elastic_axis_chord * (te - le)
    near = [v for v in sl if abs(v.y - y) < 0.25] or sl
    z = 0.5 * (min(v.z for v in near) + max(v.z for v in near))
    return mathutils.Vector((sign * abs_x, y, z))


def build_rig(cfg):
    wings = {s: bpy.data.objects[n] for s, n in cfg.wing_names.items()}
    arm_data = bpy.data.armatures.new("wing_rig")
    rig = bpy.data.objects.new("wing_rig", arm_data)
    bpy.context.scene.collection.objects.link(rig)
    scene.parent_keep_transform(rig, bpy.data.objects[cfg.root_object])

    stations = {}
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='EDIT')
    root = arm_data.edit_bones.new("wing_root")
    root.head, root.tail = cfg.root_head, cfg.root_tail
    for side, wing in wings.items():
        xs = [cfg.side_of_body + (cfg.tip_station - cfg.side_of_body) * k / cfg.segments
              for k in range(cfg.segments + 1)]
        pts = [elastic_axis_point(wing, x, cfg) for x in xs]
        if cfg.straight_axis and len(pts) > 3:
            fit = pts[1:]
            n = len(fit)
            mx = sum(abs(p.x) for p in fit) / n
            my = sum(p.y for p in fit) / n
            mz = sum(p.z for p in fit) / n
            sxx = sum((abs(p.x) - mx) ** 2 for p in fit)
            ky = sum((abs(p.x) - mx) * (p.y - my) for p in fit) / sxx
            kz = sum((abs(p.x) - mx) * (p.z - mz) for p in fit) / sxx
            pts = [mathutils.Vector((p.x, my + ky * (abs(p.x) - mx), mz + kz * (abs(p.x) - mx))) for p in pts]
        if cfg.tip_bone is not None:
            extra = cfg.tip_bone(wing, pts)
            if extra is not None:
                pts.append(extra)
        stations[side] = pts
        parent = root
        for k in range(1, len(pts)):
            b = arm_data.edit_bones.new(f"wing_{side}_{k:02d}")
            b.head, b.tail = pts[k - 1], pts[k]
            b.parent = parent
            b.use_connect = k > 1
            b.align_roll(mathutils.Vector((0, 0, 1)))
            parent = b
    bpy.ops.object.mode_set(mode='OBJECT')
    return rig, stations


def skin_wing(wing, rig, side, pts, cfg):
    """Linear blend between neighbouring bones, keyed on the spanwise coordinate |x|."""
    names = [f"wing_{side}_{k:02d}" for k in range(1, len(pts))]
    mids = [0.5 * (abs(pts[k - 1].x) + abs(pts[k].x)) for k in range(1, len(pts))]
    groups = {n: wing.vertex_groups.new(name=n) for n in names}
    root_group = wing.vertex_groups.new(name="wing_root")
    sob, tip = cfg.side_of_body, cfg.tip_station
    for v in wing.data.vertices:
        w = wing.matrix_world @ v.co
        s = abs(w.x)
        if s <= sob:
            root_group.add([v.index], 1.0, 'REPLACE')
            continue
        if s > tip + 0.05:
            groups[names[-1]].add([v.index], 1.0, 'REPLACE')
            continue
        if s <= mids[0]:
            # between the side of body and the first bone's middle: root (fixed) -> bone 1
            t = (s - sob) / (mids[0] - sob)
            root_group.add([v.index], 1.0 - t, 'REPLACE')
            groups[names[0]].add([v.index], t, 'REPLACE')
            continue
        for k in range(1, len(mids)):
            if s <= mids[k] or k == len(mids) - 1:
                t = min(1.0, (s - mids[k - 1]) / (mids[k] - mids[k - 1]))
                groups[names[k - 1]].add([v.index], 1.0 - t, 'REPLACE')
                groups[names[k]].add([v.index], t, 'REPLACE')
                break
    mod = wing.modifiers.new("wing_rig", 'ARMATURE')
    mod.object = rig
    scene.parent_keep_transform(wing, rig)


def bone_for(side, pts, abs_x, cfg):
    for k in range(1, len(pts)):
        if abs_x <= abs(pts[k].x) or k == len(pts) - 1:
            return f"wing_{side}_{k:02d}" if abs_x > cfg.side_of_body else "wing_root"
    return f"wing_{side}_{len(pts) - 1:02d}"


def attach_to_bone(obj, rig, bone):
    world = obj.matrix_world.copy()
    obj.parent = rig
    obj.parent_type = 'BONE'
    obj.parent_bone = bone
    obj.matrix_world = world


def rig_wings(cfg, before_skin=None):
    """Builds the rig, skins both wings and moves every wing child onto the bone at its spanwise
    centre (so long surfaces follow the local bending). `before_skin(wing, stations)` may refine the
    wing mesh (e.g. add spanwise vertices) before weights are assigned."""
    rig, stations = build_rig(cfg)
    root = bpy.data.objects[cfg.root_object]
    for side, wname in cfg.wing_names.items():
        wing = bpy.data.objects[wname]
        children = list(wing.children)
        for child in children:
            scene.parent_keep_transform(child, root)
        if before_skin is not None:
            before_skin(wing, stations[side])
        skin_wing(wing, rig, side, stations[side], cfg)
        for child in children:
            if cfg.attach_by_geometry:
                xs = [c for m in [child] + list(child.children_recursive) if m.type == 'MESH' and len(m.data.vertices)
                      for c in (scene.object_bounds(m)[0].x, scene.object_bounds(m)[1].x)]
                centre = 0.5 * (min(xs) + max(xs)) if xs else child.matrix_world.translation.x
            else:
                mn, mx = scene.object_bounds(child) if child.type == 'MESH' else (child.matrix_world.translation,) * 2
                centre = 0.5 * (mn.x + mx.x)
            attach_to_bone(child, rig, bone_for(side, stations[side], abs(centre), cfg))
        print(f"STAGE3 {wname}: {len(stations[side]) - 1} bones, {len(children)} attached parts")
    return rig, stations
