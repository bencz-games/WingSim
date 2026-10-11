"""Stage 3: materials and glTF export.

Usage: blender -b stage2.blend --python stage3_rig_export.py -- <out.blend> <out.glb>

The source already carries complete glTF PBR materials (base colour, ORM, tangent-space normal maps; the
glass/lens material with alpha and emission), so they are kept as imported instead of being rebuilt from
the base colour only; each gets its `wingsim_family` for the runtime. No wing-flex rig: the inner wing is
part of the fuselage shell in the source and the outer panels fold (see the package README).
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import config as C  # noqa: E402
from common import export  # noqa: E402

out_blend, out_glb = sys.argv[sys.argv.index("--") + 1:][:2]

for m in bpy.data.materials:
    family = C.MATERIAL_FAMILY.get(m.name)
    if family is None:
        continue
    m["wingsim_family"] = family
    if family != "glass":
        m.blend_method = 'OPAQUE'
        m.use_backface_culling = False     # the source relies on double-sided faces
print(f"STAGE3 materials kept: {', '.join(sorted(m.name for m in bpy.data.materials if m.users))}")

export.strip_pipeline_props(keys=("src_group", "src_mesh", "e2d_group"))
bpy.ops.wm.save_as_mainfile(filepath=out_blend, compress=True)
export.export_glb(out_glb, texcoords=True, tangents=True)
