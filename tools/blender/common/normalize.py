"""Stage-1 helpers: import, flatten, remove strays, scale to the real length, move into WingSim model
space (origin at the nose tip on the fuselage centre line, -Y forward, +Z up, -X right wing)."""
import bpy
import mathutils

from . import meshes, scene


def import_source(path, merge_vertices=False):
    """Fresh scene + glTF import. `merge_vertices` welds the vertices glTF splits along UV/normal
    seams, so loose-part separation finds the real connected pieces."""
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=path, merge_vertices=merge_vertices)


def to_model_space(length, centre_objs, section_fraction=0.45, band=0.3, pre=None, exact_section=False):
    """Uniform scale so the overall Y extent equals `length`, nose (min Y) at y = 0, fuselage centre
    line (centre of a cross-section of `centre_objs` at `section_fraction` of the length) at x = z = 0.

    `exact_section` intersects the edges with the plane instead of collecting vertices within `band`
    (needed for low-poly meshes). `pre` is an optional rotation matrix (4x4) applied first, for sources that are not already
    nose -Y / up +Z / left wing +X. Returns the scale factor."""
    if pre is not None:
        scene.transform_all(pre)
    mn, mx = scene.world_bounds(scene.mesh_objects())
    src_length = mx.y - mn.y
    scale = length / src_length
    y_mid = mn.y + section_fraction * src_length
    if exact_section:
        section = scene.section_points(centre_objs, 1, y_mid)
    else:
        section = [o.matrix_world @ v.co for o in centre_objs for v in o.data.vertices
                   if abs((o.matrix_world @ v.co).y - y_mid) < band]
    cx = 0.5 * (min(p.x for p in section) + max(p.x for p in section))
    cz = 0.5 * (min(p.z for p in section) + max(p.z for p in section))
    nose_y = mn.y
    m = mathutils.Matrix.Scale(scale, 4) @ mathutils.Matrix.Translation((-cx, -nose_y, -cz))
    scene.transform_all(m)
    return scale


def report(ref_length, ref_span, ref_height, scale=None):
    mn, mx = scene.world_bounds(scene.mesh_objects())
    if scale is not None:
        print(f"STAGE1 scale={scale:.5f}")
    print(f"STAGE1 length={mx.y - mn.y:.2f} (ref {ref_length})  span={mx.x - mn.x:.2f} (ref {ref_span})  "
          f"height={mx.z - mn.z:.2f} (ref {ref_height})")
    print(f"STAGE1 bounds min={tuple(round(v, 3) for v in mn)} max={tuple(round(v, 3) for v in mx)}")
    return mn, mx


def remove_wires(min_length=3.0, max_radius=0.04, end_radius=0.25, end_max_tris=80, objs=None):
    """Deletes antenna wires (long, very thin loose parts) and the small fittings at their ends.

    Returns the removed object names."""
    objs = scene.mesh_objects(objs)
    removed = []
    ends = []
    for o in objs:
        mn, mx = scene.world_bounds([o])
        if (mx - mn).length < min_length:
            continue
        vs = [o.matrix_world @ v.co for v in o.data.vertices]
        length, radial = meshes.principal_extent(vs)
        if length >= min_length and radial <= max_radius:
            # The two extreme vertices along the principal direction are the attachment points.
            d = (mx - mn).normalized()
            ends += [min(vs, key=lambda p: p.dot(d)), max(vs, key=lambda p: p.dot(d))]
            removed.append(o.name)
    for o in objs:
        if o.name in removed or len(o.data.polygons) > end_max_tris:
            continue
        mn, mx = scene.world_bounds([o])
        c = (mn + mx) * 0.5
        if any((c - e).length < end_radius for e in ends) and (mx - mn).length < 2 * end_radius:
            removed.append(o.name)
    for n in removed:
        o = bpy.data.objects[n]
        mn, mx = scene.world_bounds([o])
        print(f"STAGE1   wire/fitting {n}: tris={len(o.data.polygons)} "
              f"min={tuple(round(v, 2) for v in mn)} max={tuple(round(v, 2) for v in mx)}")
        bpy.data.objects.remove(o, do_unlink=True)
    return removed


def remove_in_boxes(boxes, objs=None):
    """Deletes loose parts whose bounding box lies entirely inside one of `boxes` ((min, max) pairs)."""
    removed = []
    for o in scene.mesh_objects(objs):
        mn, mx = scene.world_bounds([o])
        for bmn, bmx in boxes:
            if all(bmn[i] <= mn[i] and mx[i] <= bmx[i] for i in range(3)):
                removed.append(o.name)
                break
    for n in removed:
        bpy.data.objects.remove(bpy.data.objects[n], do_unlink=True)
    return removed
