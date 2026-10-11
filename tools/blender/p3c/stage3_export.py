"""Stage 3: PBR materials (source textures kept) and glTF export. No wing rig: the P-3 wing is stiff and
the flight model does not drive structure.beam bones for it.

Usage: blender -b stage2.blend --python stage3_export.py -- <out.blend> <out.glb>
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
from common import export, materials  # noqa: E402

out_blend, out_glb = sys.argv[sys.argv.index("--") + 1:][:2]


def classify(mat):
    return C.MATERIAL_FAMILY.get(mat.name, "paint")


materials.rebuild_materials(classify, pbr=C.PBR, double_sided=True, glass_alpha=C.GLASS_ALPHA)
export.strip_pipeline_props()
for key in [k for k in bpy.context.scene.keys() if k.startswith("p3c_")]:
    del bpy.context.scene[key]

bpy.ops.wm.save_as_mainfile(filepath=out_blend, compress=True)
export.export_glb(out_glb, texcoords=True)
