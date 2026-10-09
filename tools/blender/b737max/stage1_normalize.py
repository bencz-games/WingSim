"""Stage 1: import the Sketchfab glTF, flatten the SketchUp hierarchy, fix scale and orientation.

Usage: blender -b --python stage1_normalize.py -- <source.glb> <out.blend>
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from common import normalize, scene as lib  # noqa: E402

# Boeing 737 MAX 8 published dimensions (m).
OVERALL_LENGTH = 39.52
WING_SPAN = 35.92
OVERALL_HEIGHT = 12.29

src, out = sys.argv[sys.argv.index("--") + 1:][:2]

normalize.import_source(src)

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

scale = normalize.to_model_space(OVERALL_LENGTH, fuselage_meshes, section_fraction=0.45, band=0.3)

# The source has the nose at -Y and the left wing at +X already (matches the convention).
normalize.report(OVERALL_LENGTH, WING_SPAN, OVERALL_HEIGHT, scale)
print(f"STAGE1 objects={len(lib.mesh_objects())} meshes={len(bpy.data.meshes)} materials={len(bpy.data.materials)}")

bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
