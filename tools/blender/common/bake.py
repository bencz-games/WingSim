"""Cycles texture baking helpers (headless): data maps (position, normal, ids) as float images,
ambient occlusion, world-space -> tangent-space normal conversion, and numpy <-> image I/O.

Bakes run with a temporary material swapped into every slot of the baked objects, so the scene's
real materials are never modified.
"""
import os

import bpy
import numpy as np

from . import lookdev

POS_OFFSET, POS_SCALE = 64.0, 128.0   # positions are baked as (p + 64) / 128 (keeps colours positive)


def setup(samples=1):
    sc = bpy.context.scene
    device = lookdev.use_gpu()
    sc.cycles.samples = samples
    sc.cycles.use_denoising = False
    sc.cycles.use_adaptive_sampling = False
    sc.render.bake.target = 'IMAGE_TEXTURES'
    sc.render.bake.use_selected_to_active = False
    sc.render.bake.use_clear = False
    return device


def new_image(name, size, color=(0.0, 0.0, 0.0, 0.0), float_buffer=True):
    old = bpy.data.images.get(name)
    if old is not None:
        bpy.data.images.remove(old)
    img = bpy.data.images.new(name, size, size, alpha=True, float_buffer=float_buffer)
    img.colorspace_settings.name = 'Non-Color'
    px = np.empty((size * size, 4), dtype=np.float32)
    px[:] = color
    img.pixels.foreach_set(px.ravel())
    return img


def pixels(img):
    """(H, W, 4) float32 array, row 0 = bottom (Blender / UV convention)."""
    w, h = img.size
    a = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(a)
    return a.reshape(h, w, 4)


def set_pixels(img, arr):
    img.pixels.foreach_set(np.ascontiguousarray(arr, dtype=np.float32).ravel())


def _bake_material(build, image):
    mat = bpy.data.materials.new("__bake__")
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputMaterial")
    tex = nt.nodes.new("ShaderNodeTexImage")
    tex.image = image
    tex.interpolation = 'Closest'
    nt.nodes.active = tex
    shader = build(nt)
    nt.links.new(shader, out.inputs["Surface"])
    return mat


def bake(objects, image, build, kind='EMIT', margin=16, normal_space='TANGENT', samples=1):
    """Bakes `objects` into `image`. `build(node_tree) -> shader output socket` creates the shader
    (an Emission for data bakes, a BSDF whose Normal input is driven for NORMAL bakes)."""
    sc = bpy.context.scene
    sc.cycles.samples = samples
    mat = _bake_material(build, image)
    saved = {}
    for o in objects:
        saved[o.name] = [s.material for s in o.material_slots]
        for i in range(len(o.material_slots)):
            o.material_slots[i].material = mat
    bpy.ops.object.select_all(action='DESELECT')
    for o in objects:
        o.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    kwargs = dict(type=kind, margin=margin, margin_type='EXTEND', use_clear=False, target='IMAGE_TEXTURES')
    if kind == 'NORMAL':
        kwargs.update(normal_space=normal_space, normal_r='POS_X', normal_g='POS_Y', normal_b='POS_Z')
    try:
        bpy.ops.object.bake(**kwargs)
    finally:
        for o in objects:
            for i, m in enumerate(saved[o.name]):
                o.material_slots[i].material = m
        bpy.data.materials.remove(mat)


def emission_of(socket_fn):
    """`build` for data bakes: Emission(strength 1) of the colour returned by socket_fn(nt)."""
    def build(nt):
        em = nt.nodes.new("ShaderNodeEmission")
        em.inputs["Strength"].default_value = 1.0
        nt.links.new(socket_fn(nt), em.inputs["Color"])
        return em.outputs["Emission"]
    return build


def position_socket(nt):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    m = nt.nodes.new("ShaderNodeVectorMath")
    m.operation = 'MULTIPLY_ADD'
    m.inputs[1].default_value = (1.0 / POS_SCALE,) * 3
    m.inputs[2].default_value = (POS_OFFSET / POS_SCALE,) * 3
    nt.links.new(geo.outputs["Position"], m.inputs[0])
    return m.outputs["Vector"]


def normal_socket(nt):
    geo = nt.nodes.new("ShaderNodeNewGeometry")
    m = nt.nodes.new("ShaderNodeVectorMath")
    m.operation = 'MULTIPLY_ADD'
    m.inputs[1].default_value = (0.5, 0.5, 0.5)
    m.inputs[2].default_value = (0.5, 0.5, 0.5)
    nt.links.new(geo.outputs["Normal"], m.inputs[0])
    return m.outputs["Vector"]


def join_for_bake(objects, name, part_attribute="wingsim_part"):
    """One mesh in world space holding the evaluated geometry of `objects` (materials, UVs, custom
    normals and face attributes kept), each face tagged with its source object's `pass_index` in the
    face attribute `part_attribute`. Cycles bakes a single object much faster than dozens of small
    ones (scene sync per object), and the originals can then be deleted from the bake copy."""
    dg = bpy.context.evaluated_depsgraph_get()
    pieces = []
    for o in objects:
        me = bpy.data.meshes.new_from_object(o.evaluated_get(dg), preserve_all_data_layers=True, depsgraph=dg)
        me.transform(o.matrix_world)
        attr = me.attributes.new(part_attribute, 'INT', 'FACE')
        attr.data.foreach_set("value", [o.pass_index] * len(me.polygons))
        ob = bpy.data.objects.new(f"__bake_{o.name}", me)
        bpy.context.scene.collection.objects.link(ob)
        pieces.append(ob)
    bpy.ops.object.select_all(action='DESELECT')
    for ob in pieces:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = pieces[0]
    if len(pieces) > 1:
        bpy.ops.object.join()
    joined = bpy.context.view_layer.objects.active
    joined.name = name
    return joined


def _delete_faces(obj, attribute, predicate):
    import bmesh
    me = obj.data
    values = np.empty(len(me.polygons), dtype=np.int32)
    me.attributes[attribute].data.foreach_get("value", values)
    bm = bmesh.new()
    bm.from_mesh(me)
    bm.faces.ensure_lookup_table()
    doomed = [bm.faces[i] for i in np.flatnonzero(predicate(values))]
    bmesh.ops.delete(bm, geom=doomed, context='FACES_ONLY')
    bm.to_mesh(me)
    bm.free()
    me.update()


def keep_faces(obj, attribute, value):
    """Deletes the faces whose int face attribute differs from `value`."""
    _delete_faces(obj, attribute, lambda v: v != value)


def drop_faces(obj, attribute, values):
    """Deletes the faces whose int face attribute is one of `values`."""
    _delete_faces(obj, attribute, lambda v: np.isin(v, values))


def ids_socket(attribute, part_attribute="wingsim_part"):
    """R = face attribute `attribute` / 255, G = face attribute `part_attribute` / 255."""
    def fn(nt):
        attr = nt.nodes.new("ShaderNodeAttribute")
        attr.attribute_type = 'GEOMETRY'
        attr.attribute_name = attribute
        info = nt.nodes.new("ShaderNodeAttribute")
        info.attribute_type = 'GEOMETRY'
        info.attribute_name = part_attribute
        comb = nt.nodes.new("ShaderNodeCombineXYZ")
        d1 = nt.nodes.new("ShaderNodeMath")
        d1.operation = 'DIVIDE'
        d1.inputs[1].default_value = 255.0
        d2 = nt.nodes.new("ShaderNodeMath")
        d2.operation = 'DIVIDE'
        d2.inputs[1].default_value = 255.0
        nt.links.new(attr.outputs["Fac"], d1.inputs[0])
        nt.links.new(info.outputs["Fac"], d2.inputs[0])
        nt.links.new(d1.outputs[0], comb.inputs["X"])
        nt.links.new(d2.outputs[0], comb.inputs["Y"])
        return comb.outputs["Vector"]
    return fn


def constant_socket(value=(1.0, 1.0, 1.0)):
    def fn(nt):
        rgb = nt.nodes.new("ShaderNodeRGB")
        rgb.outputs[0].default_value = (*value, 1.0)
        return rgb.outputs[0]
    return fn


def world_normal_to_tangent(objects, world_normal_img, out_img, margin=16):
    """Converts a world-space normal map (encoded n * 0.5 + 0.5, same UVs) into a tangent-space one
    using the MikkTSpace tangents Cycles (and the glTF exporter) derive from the UV map."""
    def build(nt):
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = world_normal_img
        tex.interpolation = 'Closest'
        dec = nt.nodes.new("ShaderNodeVectorMath")
        dec.operation = 'MULTIPLY_ADD'
        dec.inputs[1].default_value = (2.0, 2.0, 2.0)
        dec.inputs[2].default_value = (-1.0, -1.0, -1.0)
        nrm = nt.nodes.new("ShaderNodeVectorMath")
        nrm.operation = 'NORMALIZE'
        bsdf = nt.nodes.new("ShaderNodeBsdfDiffuse")
        nt.links.new(tex.outputs["Color"], dec.inputs[0])
        nt.links.new(dec.outputs["Vector"], nrm.inputs[0])
        nt.links.new(nrm.outputs["Vector"], bsdf.inputs["Normal"])
        return bsdf.outputs["BSDF"]
    bake(objects, out_img, build, kind='NORMAL', margin=margin)


def ambient_occlusion(objects, image, distance, samples, margin=16):
    """Cycles AO (every visible object occludes) into `image`."""
    world = bpy.context.scene.world or bpy.data.worlds.new("bake_world")
    bpy.context.scene.world = world
    world.light_settings.distance = distance

    def build(nt):
        return nt.nodes.new("ShaderNodeBsdfDiffuse").outputs["BSDF"]
    bake(objects, image, build, kind='AO', margin=margin, samples=samples)


def offset_along_normals(objects, distance):
    """Moves every vertex `distance` along its (area-weighted) vertex normal. Used only on the bake
    copy: the SketchUp source pairs most skins with a coincident, inward-facing duplicate, which
    makes occlusion rays self-intersect; after the offset the two sheets are 2*distance apart and
    face away from each other."""
    for o in objects:
        me = o.data
        n = len(me.vertices)
        co = np.empty(n * 3, dtype=np.float32)
        me.vertices.foreach_get("co", co)
        nv = np.empty(n * 3, dtype=np.float32)
        me.vertices.foreach_get("normal", nv)
        co += distance * nv
        me.vertices.foreach_set("co", co)
        me.update()


def save(arr, path, fmt, srgb_encode=False, quality=92):
    """Writes an (H, W, 3|4) float array in [0, 1] (row 0 = bottom) as 8-bit PNG/JPEG. With
    `srgb_encode` the linear values are encoded with the sRGB transfer function first (colour
    textures); data maps (normals, ORM) are written as-is."""
    h, w = arr.shape[:2]
    rgb = np.clip(arr[..., :3], 0.0, 1.0)
    if srgb_encode:
        rgb = np.where(rgb <= 0.0031308, 12.92 * rgb, 1.055 * np.power(rgb, 1 / 2.4) - 0.055)
    rgba = np.ones((h, w, 4), dtype=np.float32)
    rgba[..., :3] = np.round(rgb * 255.0) / 255.0
    img = bpy.data.images.new(os.path.basename(path), w, h, alpha=False, float_buffer=False)
    img.colorspace_settings.name = 'Non-Color'
    img.pixels.foreach_set(rgba.ravel())
    img.filepath_raw = path
    img.file_format = fmt
    os.makedirs(os.path.dirname(path), exist_ok=True)
    if fmt == 'JPEG':
        img.save(filepath=path, quality=quality)
    else:
        img.save(filepath=path)
    bpy.data.images.remove(img)
    if fmt == 'PNG':
        _optimise_png(path)
    return os.path.getsize(path)


def _optimise_png(path):
    """Re-encodes a PNG as 8-bit RGB with maximum zlib effort when Pillow is available (Blender's
    writer keeps an alpha channel and uses light compression). Optional: skipped without Pillow."""
    try:
        from PIL import Image
    except ImportError:
        return
    with Image.open(path) as im:
        im = im.convert("RGB")
        im.save(path, optimize=True, compress_level=9)
