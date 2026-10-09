"""Stage 1: import the Sketchfab glTF (merged by material), weld seams, split into loose parts, remove
antenna wires, scale to the real length and move into WingSim model space.

Usage: blender -b --python stage1_normalize.py -- <source.glb> <out.blend>
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
from common import meshes, normalize, scene  # noqa: E402

src, out = sys.argv[sys.argv.index("--") + 1:][:2]

normalize.import_source(src, merge_vertices=True)
scene.bake_transforms_and_flatten()

# One object per loose part; `src_mesh` remembers the source material (wings, Detail, material…).
meshes.separate_loose(scene.mesh_objects(), tag=lambda o: o.data.materials[0].name)
print(f"STAGE1 loose parts={len(scene.mesh_objects())}")

wires = normalize.remove_wires(**C.WIRES)
print(f"STAGE1 removed antenna wires and fittings: {len(wires)} pieces")

# Fuselage centre line from the largest piece of the fuselage material.
fuselage = max((o for o in scene.mesh_objects() if o["src_mesh"] == C.FUSELAGE_MATERIAL),
               key=lambda o: len(o.data.polygons))
scale = normalize.to_model_space(C.OVERALL_LENGTH, [fuselage], section_fraction=C.CENTRE_SECTION,
                                  exact_section=True)
# The source has the nose at -Y, +Z up and the left wing at +X already (matches the convention).
normalize.report(C.OVERALL_LENGTH, C.WING_SPAN, C.OVERALL_HEIGHT, scale)
print(f"STAGE1 objects={len(scene.mesh_objects())} materials={len(bpy.data.materials)}")

bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
