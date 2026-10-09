"""Stage 1: import the Sketchfab glTF, flatten the SketchUp hierarchy, fix scale and orientation.

Usage: blender -b --python stage1_normalize.py -- <source.glb> <out.blend>
"""
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import lib  # noqa: E402

# Boeing 737 MAX 8 published dimensions (m).
OVERALL_LENGTH = 39.52
WING_SPAN = 35.92
OVERALL_HEIGHT = 12.29

src, out = sys.argv[sys.argv.index("--") + 1:][:2]

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)

# The fuselage lives in the "group_72" SketchUp group; use it to find the centre line before flattening.
fuselage_group = next(o for o in bpy.data.objects if o.name.startswith("group_72_"))
fuselage_names = {c.name for c in fuselage_group.children_recursive if c.type == 'MESH'}

# Remember which top-level SketchUp group every mesh came from (wing, stabiliser, gear, fuselage...).
root_group = next(o for o in bpy.data.objects if o.name.startswith("group_0_"))
for top in root_group.children:
    for c in top.children_recursive:
        if c.type == 'MESH':
            c["src_group"] = top.name.split("_")[0] + "_" + top.name.split("_")[1]

lib.bake_transforms_and_flatten()
fuselage_meshes = [o for o in lib.mesh_objects() if o.name in fuselage_names]

mn, mx = lib.world_bounds(lib.mesh_objects())
length = mx.y - mn.y
scale = OVERALL_LENGTH / length

# Fuselage centre line: cross-section of the fuselage group around mid length.
y_mid = mn.y + 0.45 * length
section = [o.matrix_world @ v.co for o in fuselage_meshes for v in o.data.vertices
           if abs((o.matrix_world @ v.co).y - y_mid) < 0.3]
cx = 0.5 * (min(p.x for p in section) + max(p.x for p in section))
cz = 0.5 * (min(p.z for p in section) + max(p.z for p in section))
nose_y = mn.y

to_model_space = mathutils.Matrix.Scale(scale, 4) @ mathutils.Matrix.Translation((-cx, -nose_y, -cz))
lib.transform_all(to_model_space)

# The source has the nose at -Y and the left wing at +X already (matches the convention).
mn, mx = lib.world_bounds(lib.mesh_objects())
print(f"STAGE1 scale={scale:.5f}")
print(f"STAGE1 length={mx.y - mn.y:.2f} (ref {OVERALL_LENGTH})  span={mx.x - mn.x:.2f} (ref {WING_SPAN})  "
      f"height={mx.z - mn.z:.2f} (ref {OVERALL_HEIGHT})")
print(f"STAGE1 bounds min={tuple(round(v, 3) for v in mn)} max={tuple(round(v, 3) for v in mx)}")
print(f"STAGE1 objects={len(lib.mesh_objects())} meshes={len(bpy.data.meshes)} materials={len(bpy.data.materials)}")

bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
