"""Stage 3: PBR materials (textures kept), flexible-wing rig + skin, glTF export.

Usage: blender -b stage2.blend --python stage3_rig_export.py -- <out.blend> <out.glb>

Rig: wing_root + wing_{L,R}_01..NN along the elastic axis from the side of body to the tip
(common/rig.py). The low-poly wing skin is bisected at every bone station and half station first,
so the long source triangles get vertices where the beam bends.
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
from common import export, materials, meshes, rig as wingrig  # noqa: E402

out_blend, out_glb = sys.argv[sys.argv.index("--") + 1:][:2]


def classify(mat):
    return C.MATERIAL_FAMILY.get(mat.name, "paint")


def refine_wing(wing, stations):
    xs = [abs(p.x) for p in stations]
    cuts = sorted(set(xs + [0.5 * (a + b) for a, b in zip(xs, xs[1:])]))
    before = len(wing.data.vertices)
    meshes.subdivide_spanwise(wing, [x * (1 if wing.name.endswith("_L") else -1) for x in cuts], axis=0)
    print(f"STAGE3 {wing.name}: spanwise cuts {len(cuts)}, vertices {before} -> {len(wing.data.vertices)}")


RIG = wingrig.WingRig(root_object=C.ROOT, side_of_body=C.SIDE_OF_BODY, tip_station=C.TIP_STATION,
                      segments=C.RIG_SEGMENTS, elastic_axis_chord=0.40, chord_method="section",
                      root_head=(0.0, 23.0, -1.4), root_tail=(0.0, 23.0, -0.9))

materials.rebuild_materials(classify, pbr=C.PBR, double_sided=True, glass_alpha=C.GLASS_ALPHA)
rig, stations = wingrig.rig_wings(RIG, before_skin=refine_wing)
for side, pts in stations.items():
    print(f"STAGE3 rig {side}: " + " ".join(f"({p.x:.2f},{p.y:.2f},{p.z:.2f})" for p in pts))
export.strip_pipeline_props()

bpy.ops.wm.save_as_mainfile(filepath=out_blend, compress=True)
export.export_glb(out_glb, texcoords=True)
