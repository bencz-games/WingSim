"""PBR material clean-up: classify every source material into a family (paint, metal, rubber, glass,
lens, interior…), give it physically plausible metallic/roughness values and merge near-identical
untextured colours. Image textures feeding Base Color are kept (texture coordinates must then be
exported, see export.export_glb)."""
import bpy

DEFAULT_PBR = {  # family -> (metallic, roughness)
    "paint": (0.0, 0.32), "metal": (0.75, 0.35), "rubber": (0.0, 0.92),
    "glass": (0.0, 0.05), "lens": (0.0, 0.08), "interior": (0.0, 0.9),
}


def principled(mat):
    return mat.node_tree.nodes.get("Principled BSDF") if mat.node_tree else None


def base_color_image(mat):
    b = principled(mat)
    if b is None:
        return None
    for link in b.inputs["Base Color"].links:
        if link.from_node.type == 'TEX_IMAGE' and link.from_node.image is not None:
            return link.from_node.image
    return None


def _new_material(name, family, base_rgb, alpha, pbr, double_sided, image=None):
    new = bpy.data.materials.new(name)
    new.use_nodes = True
    nb = principled(new)
    nb.inputs["Base Color"].default_value = (*base_rgb, 1.0)
    nb.inputs["Metallic"].default_value, nb.inputs["Roughness"].default_value = pbr[family]
    nb.inputs["Alpha"].default_value = alpha
    if image is not None:
        tex = new.node_tree.nodes.new("ShaderNodeTexImage")
        tex.image = image
        tex.location = (-400, 200)
        new.node_tree.links.new(tex.outputs["Color"], nb.inputs["Base Color"])
    new.use_backface_culling = not double_sided
    new.blend_method = 'BLEND' if alpha < 1.0 else 'OPAQUE'
    if family == "lens":
        nb.inputs["Emission Color"].default_value = (1.0, 0.95, 0.8, 1.0)
        nb.inputs["Emission Strength"].default_value = 0.0  # driven at runtime (lights)
    new["wingsim_family"] = family
    return new


def rebuild_materials(classify, pbr=None, double_sided=False, objects=None, glass_alpha=None):
    """Replaces every material by a clean PBR one. `classify(mat) -> family`.

    Untextured materials with the same family and (quantised) colour are merged; textured ones are
    kept per image. `glass_alpha` forces the opacity of the glass family (sources whose alpha comes
    from a linked node rather than the BSDF default). Returns {old name: new material}."""
    pbr = pbr or DEFAULT_PBR
    merged = {}
    remap = {}
    for mat in list(bpy.data.materials):
        b = principled(mat)
        if b is None:
            continue
        family = classify(mat)
        image = base_color_image(mat)
        alpha_in = b.inputs["Alpha"].default_value
        if image is None:
            color = tuple(round(c / 0.02) * 0.02 for c in b.inputs["Base Color"].default_value[:3])
            alpha = round(alpha_in, 2) if family == "glass" else 1.0
            key = (family, color, alpha)
            if key not in merged:
                name = f"{family}_{''.join(f'{int(round(c * 255)):02x}' for c in color)}"
                merged[key] = _new_material(name, family, b.inputs["Base Color"].default_value[:3], alpha,
                                            pbr, double_sided)
        else:
            alpha = round(alpha_in, 2) if family == "glass" else 1.0
            if family == "glass" and glass_alpha is not None:
                alpha = glass_alpha
            key = (family, image.name, alpha)
            if key not in merged:
                merged[key] = _new_material(f"{family}_{mat.name}", family, (1.0, 1.0, 1.0), alpha, pbr,
                                            double_sided, image)
        remap[mat.name] = merged[key]
    from .scene import mesh_objects
    for o in mesh_objects(objects):
        for slot in o.material_slots:
            if slot.material and slot.material.name in remap:
                slot.material = remap[slot.material.name]
    for name in remap:
        m = bpy.data.materials.get(name)
        if m is not None and m.users == 0:
            bpy.data.materials.remove(m)
    print(f"STAGE3 materials: {len(remap)} -> {len(merged)}")
    return remap
