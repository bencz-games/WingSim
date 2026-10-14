"""Stage 5 of the FlightGear converter (research 14 E1 §7): glTF export of one part and its node description.

The part is exported as a Y-up glTF binary with node extras, texture coordinates, MikkTSpace tangents when a normal
map is present and the custom vertex attributes whose name starts with "_" (`_LIGHTID` on the flight deck), then
post-processed by `common/glb_post.py` (alpha modes, JPEG colour images). The node description written next to it
(`<part>.part.json`) is what `assemble.py` turns into `animations.json`, `cockpit.json` and `model.json`.

LODs (research 14 E1 §3.1) are phase 2: the parts are exported at full detail.
"""
import math
import os

import bpy

from common import export, glb_post


def export_part(path_raw, path_final, normal_maps, attributes=False):
    os.makedirs(os.path.dirname(path_raw), exist_ok=True)
    bpy.ops.object.select_all(action='DESELECT')
    kwargs = dict(
        filepath=path_raw,
        export_format='GLB',
        export_yup=True,
        export_apply=False,
        export_skins=True,
        export_animations=False,
        export_extras=True,
        export_texcoords=True,
        export_normals=True,
        export_tangents=normal_maps,
        export_image_format='AUTO',
        export_cameras=False,
        export_lights=False,
    )
    if attributes:
        kwargs["export_attributes"] = True
    bpy.ops.export_scene.gltf(**kwargs)
    result = glb_post.post_process(path_raw, path_final)
    size = os.path.getsize(path_final)
    print(f"STAGE5 exported {path_final} ({size / 1e6:.1f} MB) {result}")
    return size, result


def strip(keys=("src_group", "src_mesh")):
    export.strip_pipeline_props(keys)


def export_far_lod(path_raw, path_final, target_triangles, drop_roles=("glass", "lens")):
    """The far LOD of a part seen through windows (the flight deck from outside, research 14 E1 phase 2): every mesh
    in model space joined into one static mesh, decimated to about `target_triangles`, its materials replaced by
    untextured ones of the same mean colour (a texture's average, linear) and roughness; glass and lenses dropped.
    Run after the part's own export: it consumes the scene."""
    import numpy as np

    meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH' and len(o.data.polygons)]
    for o in meshes:
        o.modifiers.clear()
    bpy.ops.object.select_all(action='DESELECT')
    joined = []
    for o in meshes:
        me = o.data.copy()
        me.transform(o.matrix_world)
        dup = bpy.data.objects.new(o.name + "_far", me)
        bpy.context.scene.collection.objects.link(dup)
        joined.append(dup)
    for o in list(bpy.context.scene.objects):
        if o not in joined:
            bpy.data.objects.remove(o, do_unlink=True)
    bpy.context.view_layer.objects.active = joined[0]
    for o in joined:
        o.select_set(True)
    bpy.ops.object.join()
    far = bpy.context.view_layer.objects.active
    far.name = "flightdeck_far"
    for name in [a.name for a in far.data.attributes if a.name.startswith("_")]:
        far.data.attributes.remove(far.data.attributes[name])

    # Drop glass and lenses (the far view sees through the cockpit glass only once, the airframe's).
    import bmesh
    drop = {i for i, m in enumerate(far.data.materials) if m is not None and m.get("wingsim_role") in drop_roles}
    bm = bmesh.new()
    bm.from_mesh(far.data)
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.material_index in drop], context='FACES')
    bm.to_mesh(far.data)
    bm.free()

    before = sum(len(p.vertices) - 2 for p in far.data.polygons)
    ratio = min(1.0, target_triangles / max(before, 1))
    mod = far.modifiers.new("decimate", 'DECIMATE')
    mod.ratio = ratio
    mod.use_collapse_triangulate = True
    bpy.ops.object.modifier_apply(modifier=mod.name)
    after = sum(len(p.vertices) - 2 for p in far.data.polygons)

    # One material for the whole LOD (one draw per pass): each source material's mean colour is a 16 px block of a
    # palette texture and every face's UVs sit on its block's centre. 16 px blocks keep the colours apart down to the
    # mip level where the whole deck is a few pixels anyway.
    cache = {}
    colours = []
    for mat in far.data.materials:
        b = mat.node_tree.nodes.get("Principled BSDF") if mat is not None and mat.use_nodes else None
        colour = list(b.inputs["Base Color"].default_value[:3]) if b else [0.2, 0.2, 0.2]
        img = next((n.image for n in mat.node_tree.nodes if n.type == 'TEX_IMAGE' and n.image is not None
                    and n.image.colorspace_settings.name != 'Non-Color'), None) if b else None
        if img is not None:
            if img.name not in cache:
                px = np.array(img.pixels[:], dtype=np.float32).reshape(-1, 4)
                srgb = px[:, :3]
                lin = np.where(srgb <= 0.04045, srgb / 12.92, ((srgb + 0.055) / 1.055) ** 2.4)
                cache[img.name] = lin.mean(axis=0).tolist()
            colour = [c * t for c, t in zip(colour, cache[img.name])]
        if mat is not None and mat.get("wingsim_role") == "display":
            colour = [0.012, 0.013, 0.015]
        colours.append(colour)
    block = 16
    per_row = max(1, math.ceil(math.sqrt(len(colours))))
    size = 1 << max(4, math.ceil(math.log2(per_row * block)))
    pixels = np.zeros((size, size, 4), np.float32)
    pixels[..., 3] = 1.0
    centres = []
    for k, colour in enumerate(colours):
        r, c = divmod(k, per_row)
        srgb = [((x * 12.92) if x <= 0.0031308 else (1.055 * x ** (1 / 2.4) - 0.055)) for x in colour]
        pixels[r * block:(r + 1) * block, c * block:(c + 1) * block, :3] = srgb
        centres.append(((c + 0.5) * block / size, (r + 0.5) * block / size))
    palette = bpy.data.images.new("flightdeck_far_palette", size, size, alpha=False)
    palette.pixels.foreach_set(pixels.ravel())
    palette.pack()
    me = far.data
    if not me.uv_layers:
        me.uv_layers.new(name="UVMap")
    uv = me.uv_layers.active.data
    for poly in me.polygons:
        u, v = centres[poly.material_index]
        for li in poly.loop_indices:
            uv[li].uv = (u, v)
        poly.material_index = 0
    flat = bpy.data.materials.new("far|flightdeck")
    flat.use_nodes = True
    fb = flat.node_tree.nodes.get("Principled BSDF")
    tex = flat.node_tree.nodes.new("ShaderNodeTexImage")
    tex.image = palette
    tex.interpolation = 'Closest'
    flat.node_tree.links.new(tex.outputs["Color"], fb.inputs["Base Color"])
    fb.inputs["Roughness"].default_value = 0.7
    fb.inputs["Metallic"].default_value = 0.0
    flat["wingsim_alpha_mode"] = "OPAQUE"
    me.materials.clear()
    me.materials.append(flat)
    print(f"STAGE5 far LOD: {before} -> {after} triangles (ratio {ratio:.3f}), {len(colours)} colours in a {size}x{size} palette, 1 material")

    bpy.ops.object.select_all(action='DESELECT')
    far.select_set(True)
    bpy.ops.export_scene.gltf(filepath=path_raw, export_format='GLB', export_yup=True, use_selection=True,
                              export_apply=False, export_skins=False, export_animations=False, export_extras=True,
                              export_texcoords=True, export_normals=True, export_tangents=False,
                              export_cameras=False, export_lights=False)
    result = glb_post.post_process(path_raw, path_final)
    size = os.path.getsize(path_final)
    print(f"STAGE5 exported {path_final} ({size / 1e6:.2f} MB) {result}")
    return {"glb": path_final, "bytes": size, "triangles": after}
