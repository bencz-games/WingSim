"""Stage 1: import the Sketchfab glTF (merged by material), weld seams, split into loose parts, turn the
nose to -Y, scale to the real length, move into WingSim model space and correct the parts whose size
disagrees with the published P-3C dimensions (config.CORRECTIONS).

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
import corrections  # noqa: E402
import p3c_util  # noqa: E402
from common import meshes, normalize, scene  # noqa: E402

src, out = sys.argv[sys.argv.index("--") + 1:][:2]

normalize.import_source(src, merge_vertices=True)
scene.bake_transforms_and_flatten()
meshes.separate_loose(scene.mesh_objects(), tag=lambda o: o.data.materials[0].name)
print(f"STAGE1 loose parts={len(scene.mesh_objects())}")

# The source has the nose at +Y: turn it 180 deg about Z (left wing ends up at +X).
pre = mathutils.Matrix.Rotation(math.pi, 4, 'Z')
# Fuselage centre line from the two big fuselage skin halves (constant section ahead of the wing).
fuselage = sorted((o for o in scene.mesh_objects() if o["src_mesh"] in C.FUSELAGE_MATERIALS),
                  key=lambda o: -len(o.data.polygons))[:2]
scale = normalize.to_model_space(C.OVERALL_LENGTH, fuselage, section_fraction=0.20, exact_section=True, pre=pre)

wires = p3c_util.remove_sloping_wires(**C.WIRES)
print(f"STAGE1 removed antenna wires and fittings: {len(wires)} pieces")
normalize.report(C.OVERALL_LENGTH, C.WING_SPAN, C.OVERALL_HEIGHT, scale)

# Uncorrected model (scaled and centred only), kept for measuring the source.
bpy.ops.wm.save_as_mainfile(filepath=out.replace(".blend", "_raw.blend"), compress=True, copy=True)

# ---- part-wise corrections ----------------------------------------------------------------------
cfg = C.CORRECTIONS
morph = corrections.Morph(cfg)
mn, mx = scene.world_bounds(scene.mesh_objects())
ground = mn.z                        # bottom of the main tyres (the main gear only moves fore/aft)
fin_top = max(scene.world_verts(scene.mesh_objects()), key=lambda p: p.z)
fin_top_morphed = morph(fin_top).z   # with stretch None the fin is not stretched yet
cfg["fin"]["stretch"] = (ground + C.OVERALL_HEIGHT - cfg["fin"]["root_z"]) / (fin_top_morphed - cfg["fin"]["root_z"])
print(f"STAGE1 fin stretch above z={cfg['fin']['root_z']}: {cfg['fin']['stretch']:.4f}")
nose = cfg["gear"][2]
main_axle_z, nose_axle_z = C.SOURCE["main_axle"][2], C.SOURCE["nose_axle"][2]
lift = morph(mathutils.Vector(nose["anchor"])).z - nose["anchor"][2]
nose["lengthen"]["by"] = (nose_axle_z + lift) - (main_axle_z + C.NOSE_AXLE_ABOVE_MAIN)
hubs, gear = corrections.apply(cfg)
p3c_util.save_measurements(hubs, gear)
print(f"STAGE1 nose leg lengthened by {nose['lengthen']['by']:.3f} m")

dims = p3c_util.dimension_report(C)
for line in dims:
    print("STAGE1 " + line)
print(f"STAGE1 objects={len(scene.mesh_objects())} materials={len(bpy.data.materials)}")

bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
