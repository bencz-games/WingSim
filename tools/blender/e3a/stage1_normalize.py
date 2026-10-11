"""Stage 1: import the Sketchfab glTF (merged by material), weld seams, split into loose parts, remove
antenna wires, rotate into WingSim model space, scale to the real length and correct the source's dimensional
errors (rotodome diameter, landing gear leg length; see fixes.py).

Usage: blender -b --python stage1_normalize.py -- <source.glb> <out.blend>
"""
import math
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
from common import meshes, normalize, scene  # noqa: E402
import fixes  # noqa: E402

src, out = sys.argv[sys.argv.index("--") + 1:][:2]

normalize.import_source(src, merge_vertices=True)
scene.bake_transforms_and_flatten()

meshes.separate_loose(scene.mesh_objects(), tag=lambda o: o.data.materials[0].name)
print(f"STAGE1 loose parts={len(scene.mesh_objects())}")

wires = normalize.remove_wires(**C.WIRES)
print(f"STAGE1 removed antenna wires and fittings: {len(wires)} pieces")

# The source has the nose at -X, +Z up and the right wing at +Y: a +90 deg turn about Z puts the nose
# at -Y and the left wing at +X (a rotation, no mirroring).
pre = mathutils.Matrix.Rotation(math.radians(90.0), 4, 'Z')
# Centre line = mid-height / mid-width of the fuselage skin (the two large skin pieces) at a plain
# barrel station, away from the wing fairing and the rotodome struts.
skins = [max((o for o in scene.mesh_objects() if o["src_mesh"] == m), key=lambda o: len(o.data.polygons))
         for m in C.FUSELAGE_MATERIALS]
scale = normalize.to_model_space(C.OVERALL_LENGTH, skins, section_fraction=C.CENTRE_SECTION,
                                  exact_section=True, pre=pre)
print("STAGE1 as scaled (before the corrections):")
normalize.report(C.OVERALL_LENGTH, C.WING_SPAN, C.OVERALL_HEIGHT, scale)

fixes.apply(C)
normalize.report(C.OVERALL_LENGTH, C.WING_SPAN, C.OVERALL_HEIGHT)
print(f"STAGE1 objects={len(scene.mesh_objects())} materials={len(bpy.data.materials)}")

bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
