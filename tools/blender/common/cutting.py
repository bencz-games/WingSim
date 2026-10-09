"""Planar cutting of merged meshes into parts.

A cut region is a convex volume: the intersection of half-spaces `(point, normal)`, each keeping
the side the normal points to. `carve()` bisects the candidate meshes along every region plane
(UVs and materials are interpolated by bmesh), moves the faces whose centre lies inside the region
into a new object and, optionally, caps the openings on both sides so no hole shows when the cut part
moves. `hinge_nose()` adds a rounded tube along a hinge line (the rudder approach of the 737
pipeline) so a deflected surface never opens a visible gap.
"""
import bmesh
import bpy
import mathutils

from . import meshes


def V(p):
    return mathutils.Vector(p)


def halfspaces_from_hinge(p0, p1, aft_dir, ends=True, depth=None):
    """Region aft of the hinge line p0→p1 (inboard→outboard), bounded by the planes through p0 and p1
    perpendicular to the hinge. `aft_dir` is a vector pointing into the movable surface."""
    p0, p1, aft = V(p0), V(p1), V(aft_dir)
    axis = (p1 - p0).normalized()
    n = aft - axis * aft.dot(axis)
    n.normalize()
    planes = [(p0, n)]
    if ends:
        planes += [(p0, axis), (p1, -axis)]
    if depth is not None:
        planes.append((p0 + n * depth, -n))
    return planes


def inside(c, planes, eps=0.0):
    return all((c - co).dot(no) > eps for co, no in planes)


def _cap(bm, planes, tol=1e-4):
    """Fills boundary loops lying on any of the planes (the openings left by a cut)."""
    edges = []
    for e in bm.edges:
        if not e.is_boundary:
            continue
        a, b = e.verts[0].co, e.verts[1].co
        if any(abs((a - co).dot(no)) < tol and abs((b - co).dot(no)) < tol for co, no in planes):
            edges.append(e)
    if not edges:
        return 0
    res = bmesh.ops.holes_fill(bm, edges=edges, sides=0)
    faces = res.get("faces", [])
    uv = bm.loops.layers.uv.active
    for f in faces:
        # Give the cap the material and texture coordinates of a neighbouring face, so a textured
        # material shows the surface colour instead of an arbitrary texel.
        neighbour = None
        for e in f.edges:
            for lf in e.link_faces:
                if lf is not f and lf not in faces:
                    neighbour = lf
                    break
            if neighbour:
                break
        if neighbour is not None:
            f.material_index = neighbour.material_index
            if uv is not None:
                for loop in f.loops:
                    src = next((l for l in loop.vert.link_loops if l.face is not f and l.face not in faces), None)
                    if src is not None:
                        loop[uv].uv = src[uv].uv
    return len(faces)


def carve(objs, planes, name, cap=False, select=None):
    """Moves every face of `objs` whose centre lies inside the convex region into a new object.

    Returns (new_object or None, number_of_faces_split_by_the_planes). The source objects keep the
    remaining faces. `select(centre)` is an optional extra test that is not used as a cutting plane.
    Objects are expected to have identity transforms (world == local), as every object after stage 1."""
    pieces = []
    split_total = 0
    for o in objs:
        bm = bmesh.new()
        bm.from_mesh(o.data)
        before = len(bm.faces)
        for co, no in planes:
            geom = bm.verts[:] + bm.edges[:] + bm.faces[:]
            bmesh.ops.bisect_plane(bm, geom=geom, dist=1e-5, plane_co=co, plane_no=no)
        split_total += len(bm.faces) - before

        def is_in(f):
            c = f.calc_center_median()
            return inside(c, planes) and (select is None or select(c))

        if not any(is_in(f) for f in bm.faces):
            bm.free()
            continue
        part_bm = bm.copy()
        bmesh.ops.delete(part_bm, geom=[f for f in part_bm.faces if not is_in(f)], context='FACES')
        bmesh.ops.delete(bm, geom=[f for f in bm.faces if is_in(f)], context='FACES')
        if cap:
            _cap(part_bm, planes)
            _cap(bm, planes)
        bm.to_mesh(o.data)
        bm.free()
        me = bpy.data.meshes.new(o.name + "_" + name)
        part_bm.to_mesh(me)
        part_bm.free()
        for m in o.data.materials:
            me.materials.append(m)
        piece = bpy.data.objects.new(me.name, me)
        bpy.context.scene.collection.objects.link(piece)
        for k in o.keys():
            piece[k] = o[k]
        pieces.append(piece)
    if not pieces:
        return None, split_total
    from .scene import join
    return join(pieces, name), split_total


def half_thickness_along(objs, p0, p1, normal, samples=(0.1, 0.9), band=0.08):
    """Half thickness of the shell around the hinge line (distance along `normal`), sampled near both
    ends — the radius of a hinge nose that fills the gap."""
    p0, p1, normal = V(p0), V(p1), V(normal).normalized()
    axis = (p1 - p0)
    length = axis.length
    axis.normalize()
    vs = [o.matrix_world @ v.co for o in objs for v in o.data.vertices]
    out = []
    for s in samples:
        c = p0 + axis * (s * length)
        near = [v for v in vs if abs((v - c).dot(axis)) < band and ((v - c) - axis * (v - c).dot(axis)).length < 0.6]
        ds = [abs((v - c).dot(normal)) for v in near]
        out.append(max(ds) * 0.97 if ds else 0.05)
    return out


def hinge_nose(name, p0, p1, r0, r1, material, segments=16):
    return meshes.make_tapered_cylinder(name, V(p0), V(p1), r0, r1, material, segments)
