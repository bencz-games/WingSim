"""Stage 3: PBR materials, flexible-wing rig (bones on the elastic axis), skin weights, glTF export.

Usage: blender -b stage2.blend --python stage3_rig_export.py -- <out.blend> <out.glb>

Rig layout (one armature, "wing_rig"):
  wing_root                    fixed, on the centre line
  ├── wing_L_01 … wing_L_10    beam segments from the side of body to the winglet root
  │   └── wing_L_11            winglet
  └── wing_R_01 … wing_R_11
Bone local axes: Y = spanwise outboard, Z = up (roll aligned), X = Y × Z.
A positive rotation about a bone's local X raises the tip on both wings (bending).
"""
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lib  # noqa: E402

out_blend, out_glb = sys.argv[sys.argv.index("--") + 1:][:2]

SIDE_OF_BODY = 1.95        # |x| where the wing leaves the fuselage (m)
WINGLET_ROOT = 16.95       # |x| where the blended winglet starts (m)
SEGMENTS = 10
ELASTIC_AXIS_CHORD = 0.40  # fraction of local chord from the leading edge


# ----------------------------------------------------------------------------------------------
# Materials: classify into PBR families and merge near-identical colours.
# ----------------------------------------------------------------------------------------------
METAL = {"material_1", "Gainsboro", "Silver", "material", "material_15", "material_18", "Color_001"}
RUBBER = {"material_7"}
LENS = {"Translucent_Glass_Gray"}
PBR = {  # family -> (metallic, roughness)
    "paint": (0.0, 0.32), "metal": (0.75, 0.35), "rubber": (0.0, 0.92),
    "glass": (0.0, 0.05), "lens": (0.0, 0.08), "interior": (0.0, 0.9),
}


def principled(mat):
    return mat.node_tree.nodes.get("Principled BSDF") if mat.node_tree else None


def classify(mat):
    b = principled(mat)
    alpha = b.inputs["Alpha"].default_value if b else 1.0
    if mat.name in LENS:
        return "lens"
    if alpha < 0.95:
        return "glass"
    if mat.name in RUBBER:
        return "rubber"
    if mat.name in METAL:
        return "metal"
    if mat.name == "Color_009":  # pure black back faces of the SketchUp export
        return "interior"
    return "paint"


def rebuild_materials():
    merged = {}
    remap = {}
    for mat in list(bpy.data.materials):
        b = principled(mat)
        if b is None:
            continue
        family = classify(mat)
        color = tuple(round(c / 0.02) * 0.02 for c in b.inputs["Base Color"].default_value[:3])
        alpha = round(b.inputs["Alpha"].default_value, 2) if family == "glass" else 1.0
        key = (family, color, alpha)
        if key not in merged:
            name = f"{family}_{''.join(f'{int(round(c * 255)):02x}' for c in color)}"
            new = bpy.data.materials.new(name)
            new.use_nodes = True
            nb = principled(new)
            nb.inputs["Base Color"].default_value = (*b.inputs["Base Color"].default_value[:3], 1.0)
            nb.inputs["Metallic"].default_value, nb.inputs["Roughness"].default_value = PBR[family]
            nb.inputs["Alpha"].default_value = alpha
            new.use_backface_culling = True
            new.blend_method = 'BLEND' if alpha < 1.0 else 'OPAQUE'
            if family == "lens":
                nb.inputs["Emission Color"].default_value = (1.0, 0.95, 0.8, 1.0)
                nb.inputs["Emission Strength"].default_value = 0.0  # driven at runtime (lights)
            new["wingsim_family"] = family
            merged[key] = new
        remap[mat.name] = merged[key]
    for o in lib.mesh_objects():
        for slot in o.material_slots:
            if slot.material and slot.material.name in remap:
                slot.material = remap[slot.material.name]
    for name in remap:
        m = bpy.data.materials.get(name)
        if m is not None and m.users == 0:
            bpy.data.materials.remove(m)
    print(f"STAGE3 materials: {len(remap)} -> {len(merged)}")


# ----------------------------------------------------------------------------------------------
# Wing rig
# ----------------------------------------------------------------------------------------------
def elastic_axis_point(wing, abs_x):
    sign = 1 if wing.name.endswith("_L") else -1
    vs = [wing.matrix_world @ v.co for v in wing.data.vertices]
    sl = [v for v in vs if abs(abs(v.x) - abs_x) < 0.15]
    le, te = min(v.y for v in sl), max(v.y for v in sl)
    y = le + ELASTIC_AXIS_CHORD * (te - le)
    near = [v for v in sl if abs(v.y - y) < 0.25] or sl
    z = 0.5 * (min(v.z for v in near) + max(v.z for v in near))
    return mathutils.Vector((sign * abs_x, y, z))


def build_rig():
    wings = {s: bpy.data.objects[f"wing_{s}"] for s in ("L", "R")}
    arm_data = bpy.data.armatures.new("wing_rig")
    rig = bpy.data.objects.new("wing_rig", arm_data)
    bpy.context.scene.collection.objects.link(rig)
    lib.parent_keep_transform(rig, bpy.data.objects["b737max8"])

    stations = {}
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode='EDIT')
    root = arm_data.edit_bones.new("wing_root")
    root.head, root.tail = (0, 18.0, -1.2), (0, 18.0, -0.7)
    for side, wing in wings.items():
        xs = [SIDE_OF_BODY + (WINGLET_ROOT - SIDE_OF_BODY) * k / SEGMENTS for k in range(SEGMENTS + 1)]
        pts = [elastic_axis_point(wing, x) for x in xs]
        tip_vs = [wing.matrix_world @ v.co for v in wing.data.vertices if abs(v.co.x) > WINGLET_ROOT]
        tip = max(tip_vs, key=lambda v: v.z)  # top of the winglet
        pts.append(mathutils.Vector((tip.x, pts[-1].y + 1.0, tip.z)))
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


def skin_wing(wing, rig, side, pts):
    """Linear blend between neighbouring bones, keyed on the spanwise coordinate |x|."""
    names = [f"wing_{side}_{k:02d}" for k in range(1, len(pts))]
    mids = [0.5 * (abs(pts[k - 1].x) + abs(pts[k].x)) for k in range(1, len(pts))]
    groups = {n: wing.vertex_groups.new(name=n) for n in names}
    root_group = wing.vertex_groups.new(name="wing_root")
    for v in wing.data.vertices:
        w = wing.matrix_world @ v.co
        s = abs(w.x)
        if s <= SIDE_OF_BODY:
            root_group.add([v.index], 1.0, 'REPLACE')
            continue
        if s > WINGLET_ROOT + 0.05:
            groups[names[-1]].add([v.index], 1.0, 'REPLACE')
            continue
        if s <= mids[0]:
            # between the side of body and the first bone's middle: root (fixed) -> bone 1
            t = (s - SIDE_OF_BODY) / (mids[0] - SIDE_OF_BODY)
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
    lib.parent_keep_transform(wing, rig)


def bone_for(side, pts, abs_x):
    for k in range(1, len(pts)):
        if abs_x <= abs(pts[k].x) or k == len(pts) - 1:
            return f"wing_{side}_{k:02d}" if abs_x > SIDE_OF_BODY else "wing_root"
    return f"wing_{side}_{len(pts) - 1:02d}"


def attach_to_bone(obj, rig, bone):
    world = obj.matrix_world.copy()
    obj.parent = rig
    obj.parent_type = 'BONE'
    obj.parent_bone = bone
    obj.matrix_world = world


rebuild_materials()
rig, stations = build_rig()
for side in ("L", "R"):
    wing = bpy.data.objects[f"wing_{side}"]
    children = list(wing.children)
    for child in children:
        lib.parent_keep_transform(child, bpy.data.objects["b737max8"])
    skin_wing(wing, rig, side, stations[side])
    for child in children:
        # Attach at the part's spanwise centre so long surfaces follow the local bending.
        mn, mx = lib.object_bounds(child) if child.type == 'MESH' else (child.matrix_world.translation,) * 2
        attach_to_bone(child, rig, bone_for(side, stations[side], abs(0.5 * (mn.x + mx.x))))
    print(f"STAGE3 wing_{side}: {len(stations[side]) - 1} bones, {len(children)} attached parts")

for o in bpy.data.objects:
    if "src_group" in o:
        del o["src_group"]  # pipeline-internal bookkeeping, not part of the asset

bpy.ops.wm.save_as_mainfile(filepath=out_blend, compress=True)

os.makedirs(os.path.dirname(out_glb), exist_ok=True)
bpy.ops.object.select_all(action='DESELECT')
bpy.ops.export_scene.gltf(
    filepath=out_glb,
    export_format='GLB',
    export_yup=True,
    export_apply=False,
    export_skins=True,
    export_animations=True,
    export_extras=True,
    export_texcoords=False,
    export_tangents=False,
    export_cameras=False,
    export_lights=False,
)
print(f"STAGE3 exported {out_glb} ({os.path.getsize(out_glb) / 1e6:.1f} MB)")
