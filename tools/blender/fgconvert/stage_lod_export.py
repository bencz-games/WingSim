"""Stage 5 of the FlightGear converter (research 14 E1 §7): glTF export of one part and its node description.

The part is exported as a Y-up glTF binary with node extras, texture coordinates, MikkTSpace tangents when a normal
map is present and the custom vertex attributes whose name starts with "_" (`_LIGHTID` on the flight deck), then
post-processed by `common/glb_post.py` (alpha modes, JPEG colour images). The node description written next to it
(`<part>.part.json`) is what `assemble.py` turns into `animations.json`, `cockpit.json` and `model.json`.

LODs (research 14 E1 §3.1) are phase 2: the parts are exported at full detail.
"""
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

    cache = {}
    for slot, mat in enumerate(far.data.materials):
        if mat is None:
            continue
        b = mat.node_tree.nodes.get("Principled BSDF") if mat.use_nodes else None
        colour = list(b.inputs["Base Color"].default_value[:3]) if b else [0.2, 0.2, 0.2]
        img = next((n.image for n in mat.node_tree.nodes if n.type == 'TEX_IMAGE' and n.image is not None
                    and n.image.colorspace_settings.name != 'Non-Color'), None) if mat.use_nodes else None
        if img is not None:
            key = img.name
            if key not in cache:
                px = np.array(img.pixels[:], dtype=np.float32).reshape(-1, 4)
                srgb = px[:, :3]
                lin = np.where(srgb <= 0.04045, srgb / 12.92, ((srgb + 0.055) / 1.055) ** 2.4)
                cache[key] = lin.mean(axis=0).tolist()
            colour = [c * t for c, t in zip(colour, cache[key])]
        rough = b.inputs["Roughness"].default_value if b else 0.7
        flat = bpy.data.materials.new(f"far|{mat.name}")
        flat.use_nodes = True
        fb = flat.node_tree.nodes.get("Principled BSDF")
        fb.inputs["Base Color"].default_value = (*colour, 1.0)
        fb.inputs["Roughness"].default_value = rough
        fb.inputs["Metallic"].default_value = b.inputs["Metallic"].default_value if b else 0.0
        if mat.get("wingsim_role") == "display":
            fb.inputs["Base Color"].default_value = (0.012, 0.013, 0.015, 1.0)
        flat["wingsim_alpha_mode"] = "OPAQUE"
        far.data.materials[slot] = flat
    print(f"STAGE5 far LOD: {before} -> {after} triangles (ratio {ratio:.3f}), {len(far.data.materials)} flat materials")

    bpy.ops.object.select_all(action='DESELECT')
    far.select_set(True)
    bpy.ops.export_scene.gltf(filepath=path_raw, export_format='GLB', export_yup=True, use_selection=True,
                              export_apply=False, export_skins=False, export_animations=False, export_extras=True,
                              export_texcoords=False, export_normals=True, export_tangents=False,
                              export_cameras=False, export_lights=False)
    result = glb_post.post_process(path_raw, path_final)
    size = os.path.getsize(path_final)
    print(f"STAGE5 exported {path_final} ({size / 1e6:.2f} MB) {result}")
    return {"glb": path_final, "bytes": size, "triangles": after}
