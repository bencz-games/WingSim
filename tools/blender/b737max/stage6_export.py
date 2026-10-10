"""Stage 6: wire the baked textures into glTF-exportable materials and export the GLB.

Usage: blender -b stage4.blend --python stage6_export.py -- <texture dir> <out.glb> [<out.blend>]

Every textured material becomes the node pattern the glTF exporter maps 1:1 onto
pbrMetallicRoughness (factor x texture):
  baseColor  = livery colour factor x <atlas>_basecolor.jpg  (weathering multiplier, sRGB)
  roughness  = role factor x ORM.G,  metallic = role metallic x ORM.B,  occlusion = ORM.R
  normal     = <atlas>_normal.png (tangent space, OpenGL/glTF convention, MikkTSpace tangents exported)
ORM is one image shared by occlusionTexture and metallicRoughnessTexture. Untextured roles (glass,
lenses, interior) keep plain factors. Lenses carry an emissive placeholder (the light colour) and
a `wingsim_light` extra naming the light.
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import surface_b737max as S  # noqa: E402
from common import export, glb_tangents, materials, uvs  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
tex_dir, out_glb = args[0], args[1]
out_blend = args[2] if len(args) > 2 else None


def load(name, colorspace):
    path = os.path.join(tex_dir, name)
    if not os.path.exists(path):
        raise FileNotFoundError(f"{path}: run stage5_bake.py first")
    img = bpy.data.images.load(path, check_existing=True)
    img.colorspace_settings.name = colorspace
    return img


def occlusion_group():
    """The custom node group the glTF exporter reads the occlusion texture from."""
    grp = bpy.data.node_groups.get("glTF Material Output")
    if grp is None:
        grp = bpy.data.node_groups.new("glTF Material Output", "ShaderNodeTree")
        grp.interface.new_socket("Occlusion", in_out='INPUT', socket_type='NodeSocketFloat')
    return grp


def wire(mat, atlas):
    role = mat["wingsim_role"]
    spec = S.ROLES[role]
    maps = S.ATLASES[atlas].get("maps", ("basecolor", "orm", "normal"))
    nt = mat.node_tree
    b = materials.principled(mat)
    color = tuple(b.inputs["Base Color"].default_value)
    nodes = []

    if "basecolor" in maps:
        base = nt.nodes.new("ShaderNodeTexImage")
        base.image = load(f"{atlas}_basecolor.jpg", 'sRGB')
        mix = nt.nodes.new("ShaderNodeMix")
        mix.data_type = 'RGBA'
        mix.blend_type = 'MULTIPLY'
        mix.inputs["Factor"].default_value = 1.0
        mix.inputs[7].default_value = color
        nt.links.new(base.outputs["Color"], mix.inputs[6])
        nt.links.new(mix.outputs[2], b.inputs["Base Color"])
        nodes.append(base)

    if "orm" in maps:
        orm = nt.nodes.new("ShaderNodeTexImage")
        orm.image = load(f"{atlas}_orm.png", 'Non-Color')
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        nt.links.new(orm.outputs["Color"], sep.inputs["Color"])
        rough = nt.nodes.new("ShaderNodeMath")
        rough.operation = 'MULTIPLY'
        rough.inputs[1].default_value = S.roughness_factor(role)
        nt.links.new(sep.outputs["Green"], rough.inputs[0])
        nt.links.new(rough.outputs[0], b.inputs["Roughness"])
        metal = nt.nodes.new("ShaderNodeMath")
        metal.operation = 'MULTIPLY'
        metal.inputs[1].default_value = spec["metallic"]
        nt.links.new(sep.outputs["Blue"], metal.inputs[0])
        nt.links.new(metal.outputs[0], b.inputs["Metallic"])
        occ = nt.nodes.new("ShaderNodeGroup")
        occ.node_tree = occlusion_group()
        nt.links.new(sep.outputs["Red"], occ.inputs["Occlusion"])
        nodes.append(orm)

    if "normal" in maps:
        nrm = nt.nodes.new("ShaderNodeTexImage")
        nrm.image = load(f"{atlas}_normal.png", 'Non-Color')
        nmap = nt.nodes.new("ShaderNodeNormalMap")
        nmap.uv_map = uvs.UV_NAME
        nt.links.new(nrm.outputs["Color"], nmap.inputs["Color"])
        nt.links.new(nmap.outputs["Normal"], b.inputs["Normal"])
        nodes.append(nrm)
    for node in nodes:
        node.interpolation = 'Linear'
        node.extension = 'EXTEND'


textured = 0
for mat in bpy.data.materials:
    if mat.users == 0 or not mat.get("wingsim_role"):
        continue
    atlas = mat.get("wingsim_atlas")
    if atlas:
        wire(mat, atlas)
        textured += 1
        del mat["wingsim_atlas"]
print(f"STAGE6 textured materials: {textured}, plain: {sum(1 for m in bpy.data.materials if m.users and not m.node_tree.nodes.get('Image Texture'))}")

for o in bpy.data.objects:
    if o.type == 'MESH':
        for name in ("wingsim_role", "wingsim_atlas"):
            attr = o.data.attributes.get(name)
            if attr is not None:
                o.data.attributes.remove(attr)
export.strip_pipeline_props(("src_group", "src_mesh", "wingsim_atlas"))

if out_blend:
    bpy.ops.wm.save_as_mainfile(filepath=out_blend, compress=True)
export.export_glb(out_glb, texcoords=True, tangents=True)
# Degenerate (zero-area) source faces get zero tangents from the exporter; glTF requires unit ones.
print(f"STAGE6 malformed tangents repaired: {glb_tangents.check(out_glb, fix=True)}")
