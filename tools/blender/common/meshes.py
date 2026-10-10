"""Mesh construction and clean-up helpers: hinge noses, two-sided plates, loose-part separation."""
import math

import bmesh
import bpy
import mathutils


def make_tapered_cylinder(name, p0, p1, r0, r1, material, segments=16):
    """Open tapered tube from p0 (radius r0) to p1 (radius r1). Used as a hinge "nose" that fills
    the gap between a cut control surface and its fixed parent when the surface deflects."""
    bm = bmesh.new()
    axis = (p1 - p0).normalized()
    u = axis.orthogonal().normalized()
    v = axis.cross(u)
    rings = []
    for p, r in ((p0, r0), (p1, r1)):
        rings.append([bm.verts.new(p + (u * math.cos(a) + v * math.sin(a)) * r)
                      for a in (2 * math.pi * k / segments for k in range(segments))])
    for k in range(segments):
        k2 = (k + 1) % segments
        bm.faces.new((rings[0][k], rings[0][k2], rings[1][k2], rings[1][k]))
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    me = bpy.data.meshes.new(name)
    bm.to_mesh(me)
    bm.free()
    me.materials.append(material)
    obj = bpy.data.objects.new(name, me)
    bpy.context.scene.collection.objects.link(obj)
    return obj


def make_tube(name, p0, p1, r0, r1, material, segments=16, capped=True, uv_from=None):
    """Closed tapered tube (end caps) — e.g. the hidden part of a telescoping refuelling tube.

    `uv_from`: (u, v) given to every loop so a textured material samples one uniform texel."""
    obj = make_tapered_cylinder(name, mathutils.Vector(p0), mathutils.Vector(p1), r0, r1, material, segments)
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    if capped:
        boundary = [e for e in bm.edges if e.is_boundary]
        bmesh.ops.holes_fill(bm, edges=boundary, sides=0)
        bmesh.ops.recalc_face_normals(bm, faces=bm.faces[:])
    if uv_from is not None:
        layer = bm.loops.layers.uv.verify()
        for f in bm.faces:
            for loop in f.loops:
                loop[layer].uv = uv_from
    bm.to_mesh(obj.data)
    bm.free()
    return obj


def ensure_two_sided(obj):
    """Adds a flipped copy of every face that has no coincident back face (thin moving plates)."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    key = lambda f: tuple(sorted(tuple(round(c, 4) for c in v.co) for v in f.verts))
    counts = {}
    for f in bm.faces:
        counts[key(f)] = counts.get(key(f), 0) + 1
    singles = [f for f in bm.faces if counts[key(f)] == 1]
    dup = bmesh.ops.duplicate(bm, geom=singles)
    new_faces = [g for g in dup["geom"] if isinstance(g, bmesh.types.BMFace)]
    bmesh.ops.reverse_faces(bm, faces=new_faces)
    bm.to_mesh(obj.data)
    bm.free()
    return len(new_faces)


def separate_loose(objs, tag=None):
    """Splits every mesh into its connected pieces (one object per loose part).

    Sketchfab exports often merge a whole aircraft into one mesh per material; the individual parts
    usually survive as disconnected islands, which is what part selection works on. Every piece keeps
    a `src_mesh` property: `tag(obj)` of its source object (default: the source object name)."""
    for o in objs:
        o["src_mesh"] = tag(o) if tag else o.name
    for o in objs:
        bpy.ops.object.select_all(action='DESELECT')
        o.select_set(True)
        bpy.context.view_layer.objects.active = o
        bpy.ops.mesh.separate(type='LOOSE')
    bpy.ops.object.select_all(action='DESELECT')


def principal_extent(points):
    """(length along the principal axis, max distance from that axis) of a point cloud."""
    n = len(points)
    if n < 2:
        return 0.0, 0.0
    c = sum(points, mathutils.Vector()) / n
    cov = mathutils.Matrix(((0.0,) * 3,) * 3)
    for p in points:
        d = p - c
        for i in range(3):
            for j in range(3):
                cov[i][j] += d[i] * d[j]
    # Power iteration for the dominant eigenvector.
    v = mathutils.Vector((1.0, 0.7, 0.3))
    for _ in range(40):
        w = cov @ v
        if w.length < 1e-12:
            return 0.0, 0.0
        v = w.normalized()
    ts = [(p - c).dot(v) for p in points]
    radial = max(((p - c) - v * t).length for p, t in zip(points, ts))
    return max(ts) - min(ts), radial


def subdivide_spanwise(obj, stations, axis=0):
    """Bisects a mesh with planes `axis = s` (and `axis = -s`) so long, low-poly faces get vertices
    at every bone station — needed for smooth skinning of a flexible wing."""
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    inv = obj.matrix_world.inverted()
    no_w = mathutils.Vector((0.0, 0.0, 0.0))
    no_w[axis] = 1.0
    no = (inv.to_3x3().inverted().transposed() @ no_w).normalized()
    for s in stations:
        co_w = mathutils.Vector((0.0, 0.0, 0.0))
        co_w[axis] = s
        geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
        bmesh.ops.bisect_plane(bm, geom=geom, dist=1e-5, plane_co=inv @ co_w, plane_no=no)
    bm.to_mesh(obj.data)
    bm.free()


def fix_flipped_custom_normals(obj):
    """Negates the custom (split) normals of faces whose normals point against their winding.

    Baking the transform of a mirrored source instance (negative determinant) keeps the winding
    right but leaves its custom normals inside-out, so the mirrored copy (e.g. the left engine) was
    shaded as if lit from inside and its tangent frames disagreed with the other side's. Returns the
    number of faces fixed. Positions are not touched."""
    import numpy as np
    me = obj.data
    if not me.has_custom_normals or not me.polygons:
        return 0
    corner = np.empty(len(me.loops) * 3, dtype=np.float32)
    me.corner_normals.foreach_get("vector", corner)
    corner = corner.reshape(-1, 3)
    face_n = np.empty(len(me.polygons) * 3, dtype=np.float32)
    me.polygons.foreach_get("normal", face_n)
    face_n = face_n.reshape(-1, 3)
    totals = np.empty(len(me.polygons), dtype=np.int64)
    me.polygons.foreach_get("loop_total", totals)
    loop_face = np.repeat(np.arange(len(me.polygons)), totals)
    per_face = np.zeros((len(me.polygons), 3), dtype=np.float32)
    np.add.at(per_face, loop_face, corner)
    flipped = np.einsum("ij,ij->i", per_face, face_n) < 0.0
    if not flipped.any():
        return 0
    corner[flipped[loop_face]] *= -1.0
    me.normals_split_custom_set([tuple(v) for v in corner])
    me.update()
    return int(flipped.sum())
