"""Stage 3 of the FlightGear converter (research 14 E1 §3.2, §7): AC3D/FlightGear materials -> glTF PBR.

AC3D materials are Phong (diffuse, specular, emission, shininess, transparency) and FlightGear adds the look
through effects (`<effect><inherits-from>` per object: gloss paint, matt wing paint, chrome, glass, decals, the
cockpit's interior shading). Each material gets a physical *role* from its effect (or, without one, from the AC3D
values), and the role sets metallic, roughness, alpha mode and the normal map:

  paint      glossy livery paint            metallic 0, roughness 0.30, normal map of its texture atlas
  paint_matt wing upper surfaces, nacelles  metallic 0, roughness 0.45
  metal      chrome gear struts, actuators  metallic 1, roughness 0.22
  glass      windows, lenses                BLEND, alpha from AC3D transparency (at least 0.12 of reflection)
  decal      placards (model-transparent)   MASK 0.5 on the texture alpha
  interior   flight deck panels, trim       metallic 0, roughness from the panel finish (0.55-0.75)
  default    no effect                      roughness from the Phong exponent: sqrt(2 / (shininess + 2))

Lens materials named in the configuration get a `wingsim_light` key (the runtime's light system drives their glow).
The values are written as material custom properties (`wingsim_role`, `wingsim_alpha_mode`, `wingsim_alpha_cutoff`),
which `stage_lod_export.py` copies into the glTF (Blender's exporter does not write MASK from a plain alpha input).
"""
import math
import os
import re

import bpy

ROLES = {
    "paint": (0.0, 0.30), "paint_matt": (0.0, 0.45), "metal": (1.0, 0.22), "glass": (0.0, 0.05),
    "decal": (0.0, 0.40), "interior": (0.0, 0.65), "rubber": (0.0, 0.90), "lens": (0.0, 0.08),
    "display": (0.0, 0.12),
}


def role_of(mat, cfg):
    effect = mat.get("fg_effect", "") or ""
    name = mat.get("ac_material", mat.name)
    if "wingsim_display" in mat:
        return "display"
    for rx, role in getattr(cfg, "MATERIAL_ROLES", []):
        if re.search(rx, name) or (effect and re.search(rx, effect)):
            return role
    if "glass" in effect or name.startswith("glass") or mat.get("ac_trans", 0.0) > 0.0:
        return "glass"
    if "transparent" in effect:
        return "decal"
    if "chrome" in effect:
        return "metal"
    if "matt" in effect:
        return "paint_matt"
    if "reflection" in effect:
        return "paint"
    if "interior" in effect or "irradiance" in effect:
        return "interior"
    return "default"


def normal_map_for(mat, cfg):
    tex = os.path.basename(mat.get("fg_texture", "") or "")
    for rx, path in getattr(cfg, "NORMAL_MAPS", []):
        if tex and re.search(rx, tex):
            return os.path.join(cfg.FG_DIR, path)
    return None


def finalize(cfg):
    """Sets PBR values, normal maps and alpha modes on every converted material. Returns {role: count}."""
    counts = {}
    lenses = getattr(cfg, "LENS_MATERIALS", {})
    for mat in bpy.data.materials:
        if "ac_material" not in mat:
            continue
        b = mat.node_tree.nodes.get("Principled BSDF")
        role = role_of(mat, cfg)
        counts[role] = counts.get(role, 0) + 1
        if role == "default":
            shi = float(mat.get("ac_shi", 10.0))
            rough = max(0.25, min(0.9, math.sqrt(2.0 / (shi + 2.0))))
            metallic = 0.0
        else:
            metallic, rough = ROLES[role]
        b.inputs["Metallic"].default_value = metallic
        b.inputs["Roughness"].default_value = rough
        mat["wingsim_role"] = role
        if role == "display":
            # Unlit placeholder until the display renderer (workstream E3) binds its render target: the dark cover
            # glass of a switched-off LCD (no texture, no emission).
            for link in list(b.inputs["Base Color"].links):
                mat.node_tree.links.remove(link)
            b.inputs["Base Color"].default_value = (0.012, 0.013, 0.015, 1.0)
        alpha_mode = "OPAQUE"
        if role == "glass":
            alpha = max(0.12, 1.0 - float(mat.get("ac_trans", 0.0)))
            glass = next((g for rx, g in getattr(cfg, "GLASS_MATERIALS", {}).items()
                          if re.search(rx, mat.get("ac_material", ""))), None)
            if glass is not None:
                alpha = glass["alpha"]
                b.inputs["Roughness"].default_value = glass["roughness"]
            b.inputs["Alpha"].default_value = alpha
            alpha_mode = "BLEND"
            mat.blend_method = 'BLEND'
            if hasattr(mat, "surface_render_method"):
                mat.surface_render_method = 'BLENDED'
        elif role == "decal":
            alpha_mode = "MASK"
            tex = _image_node(mat)
            if tex is not None:
                mat.node_tree.links.new(tex.outputs["Alpha"], b.inputs["Alpha"])
        mat["wingsim_alpha_mode"] = alpha_mode
        mat["wingsim_alpha_cutoff"] = 0.5
        key = lenses.get(mat["ac_material"])
        if key:
            mat["wingsim_light"] = key
            b.inputs["Emission Color"].default_value = (*[c ** 2.2 for c in mat.get("ac_rgb", (1, 1, 1))], 1.0)
            b.inputs["Emission Strength"].default_value = 1.0
        nrm = normal_map_for(mat, cfg)
        if nrm and os.path.exists(nrm):
            img = bpy.data.images.load(nrm, check_existing=True)
            img.colorspace_settings.name = 'Non-Color'
            node = mat.node_tree.nodes.new("ShaderNodeTexImage")
            node.image = img
            node.location = (-500, -250)
            nmap = mat.node_tree.nodes.new("ShaderNodeNormalMap")
            nmap.location = (-200, -250)
            mat.node_tree.links.new(node.outputs["Color"], nmap.inputs["Color"])
            mat.node_tree.links.new(nmap.outputs["Normal"], b.inputs["Normal"])
            mat["wingsim_normal_map"] = os.path.relpath(nrm, cfg.FG_DIR)
    print(f"STAGE3 materials by role: {dict(sorted(counts.items()))}")
    return counts


def _image_node(mat):
    for n in mat.node_tree.nodes:
        if n.type == 'TEX_IMAGE' and n.image is not None and n.image.colorspace_settings.name != 'Non-Color':
            return n
    return None


def any_normal_maps():
    return any("wingsim_normal_map" in m for m in bpy.data.materials)
