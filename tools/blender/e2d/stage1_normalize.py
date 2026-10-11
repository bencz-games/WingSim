"""Stage 1: import the Sketchfab glTF (4 meshes merged by material), weld seams, split into loose parts,
remove the antenna wires, scale to the published length and move into WingSim model space, then correct
the parts whose size disagrees with the published data (config.CORRECTIONS).

Usage: blender -b --python stage1_normalize.py -- <source.glb> <out.blend>
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
import e2d_fix  # noqa: E402
from common import meshes, normalize, scene  # noqa: E402

src, out = sys.argv[sys.argv.index("--") + 1:][:2]

normalize.import_source(src, merge_vertices=True)
scene.bake_transforms_and_flatten()

# One object per loose part; `src_mesh` remembers the source material (01..04___Default).
meshes.separate_loose(scene.mesh_objects(), tag=lambda o: o.data.materials[0].name)
print(f"STAGE1 loose parts={len(scene.mesh_objects())}")

# Fuselage centre line from a cross-section of the largest piece of the fuselage material.
fuselage = max((o for o in scene.mesh_objects() if o["src_mesh"] == C.FUSELAGE_MATERIAL),
               key=lambda o: len(o.data.polygons))
scale = normalize.to_model_space(C.OVERALL_LENGTH, [fuselage], section_fraction=C.CENTRE_SECTION,
                                 exact_section=True)
# The source already has the nose at -Y, +Z up and the left wing at +X.
print("STAGE1 as scaled:")
normalize.report(C.OVERALL_LENGTH, C.WING_SPAN, C.OVERALL_HEIGHT, scale)

# Antenna wires, part-wise size corrections (outer wings, rotodome, props), then the final dimension report.
e2d_fix.apply_corrections()
e2d_fix.dimension_report()
print(f"STAGE1 objects={len(scene.mesh_objects())} materials={len(bpy.data.materials)}")

bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
