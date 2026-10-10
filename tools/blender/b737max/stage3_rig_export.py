"""Stage 3: PBR material families, flexible-wing rig (bones on the elastic axis), skin weights.

Usage: blender -b stage2.blend --python stage3_rig_export.py -- <out.blend> [<flat.glb>]

The textured model is exported by stage 6; the optional <flat.glb> is the untextured
(factor-only) export of earlier pipeline versions, kept for debugging.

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

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from common import export, materials, rig as wingrig  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
out_blend, out_glb = args[0], (args[1] if len(args) > 1 else None)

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


def classify(mat):
    b = materials.principled(mat)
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


# ----------------------------------------------------------------------------------------------
# Wing rig (common.rig): bones on the elastic axis, the last one up the blended winglet.
# ----------------------------------------------------------------------------------------------
def winglet_bone(wing, pts):
    tip_vs = [wing.matrix_world @ v.co for v in wing.data.vertices if abs(v.co.x) > WINGLET_ROOT]
    tip = max(tip_vs, key=lambda v: v.z)  # top of the winglet
    return mathutils.Vector((tip.x, pts[-1].y + 1.0, tip.z))


RIG = wingrig.WingRig(root_object="b737max8", side_of_body=SIDE_OF_BODY, tip_station=WINGLET_ROOT,
                      segments=SEGMENTS, elastic_axis_chord=ELASTIC_AXIS_CHORD,
                      root_head=(0, 18.0, -1.2), root_tail=(0, 18.0, -0.7), tip_bone=winglet_bone)

materials.rebuild_materials(classify)
wingrig.rig_wings(RIG)
export.strip_pipeline_props()

bpy.ops.wm.save_as_mainfile(filepath=out_blend, compress=True)
if out_glb:
    export.export_glb(out_glb, texcoords=False)
