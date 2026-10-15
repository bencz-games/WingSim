"""Spanwise planform correction for source models whose wings are out of proportion with the fuselage.

Some sources get the fuselage right but the wing span wrong (the KC-135R source, archived since in the git tag aircraft-archive-2026-10-15, was ~11 % too long in
span while chord, sweep line spacing and fuselage match the published data). A uniform scale cannot fix
that, and a plain non-uniform scale would make the engines and wheels oval. `stretch_span` therefore
maps only the spanwise coordinate of the wing structure, piecewise linearly from the side of body:

    |x'| = x0 + (|x| - x0) * k        for |x| > x0,   unchanged inboard of x0

(model space, x = span). Chords stay as modelled, the leading-edge sweep and the dihedral grow by 1/k
(tan Λ' = tan Λ / k), which is what a span-only error of the source means. Rigid groups (engines with
pylons, landing gear) are not deformed: each is translated by the displacement of an anchor point
(where it attaches to the wing), optionally slid along a given line to a published station.

Works on part objects at the end of stage 2 (before parenting): each object's world frame is mapped as
well — origin through the map, local X through its Jacobian — so hinge lines stay on the stretched
geometry and keep "local X along the hinge".
"""
import mathutils

from . import scene

V = mathutils.Vector


def span_map(p, x0, k):
    """Maps one model-space point (`x0` = side of body |x|, `k` = spanwise factor outboard of it)."""
    p = V(p)
    ax = abs(p.x)
    if ax <= x0:
        return p.copy()
    s = 1.0 if p.x >= 0 else -1.0
    return V((s * (x0 + (ax - x0) * k), p.y, p.z))


def _jacobian(p, x0, k):
    return mathutils.Matrix.Diagonal((k if abs(p.x) > x0 else 1.0, 1.0, 1.0))


def stretch_object(obj, x0, k):
    """Maps the geometry (world space) and the object frame of one unparented object."""
    mw = obj.matrix_world.copy()
    origin = mw.translation.copy()
    new_origin = span_map(origin, x0, k)
    rot = mw.to_3x3().normalized()
    j = _jacobian(origin, x0, k)
    x_axis = (j @ rot.col[0]).normalized()
    z_hint = (j @ rot.col[2]).normalized()
    if abs(x_axis.dot(z_hint)) > 0.95:
        z_hint = rot.col[1]
    frame = scene.frame_matrix(new_origin, x_axis, z_hint)
    if obj.type == 'MESH':
        inv = frame.inverted()
        for v in obj.data.vertices:
            v.co = inv @ span_map(mw @ v.co, x0, k)
        obj.data.update()
    obj.matrix_world = frame


def translate_object(obj, d):
    mw = obj.matrix_world.copy()
    mw.translation += V(d)
    obj.matrix_world = mw


def rigid_displacement(anchor, x0, k, station=None, slide=(0.0, 0.0)):
    """Displacement of a rigid group attached at `anchor`: the anchor follows the stretched wing and,
    when `station` (|x|, m) is given, slides along the stretched wing line with slopes `slide` =
    (dy/d|x|, dz/d|x|) to that published station."""
    a = V(anchor)
    d = span_map(a, x0, k) - a
    if station is not None:
        s = 1.0 if a.x >= 0 else -1.0
        dx = station - abs(a.x + d.x)
        d += V((s * dx, slide[0] * dx, slide[1] * dx))
    return d


def stretch_span(stretch_objs, x0, k, rigid_groups=()):
    """Stretches `stretch_objs` along the span and translates every rigid group.

    `rigid_groups`: iterable of (objects, displacement). Objects must be unparented (stage 2 builds the
    hierarchy afterwards). Prints a one-line report per group."""
    for o in stretch_objs:
        stretch_object(o, x0, k)
    for objs, d in rigid_groups:
        for o in objs:
            translate_object(o, d)
        print(f"STAGE2 span: rigid {','.join(o.name for o in objs)} moved by {tuple(round(c, 3) for c in d)}")
    print(f"STAGE2 span: {len(stretch_objs)} objects stretched by {k:.4f} outboard of |x| = {x0}")


def cant_lower_tip_device(objs, root_x, root_z, half_span, separator_deg=30.0, blend=0.3):
    """Cants a wing-tip device's lower element down about its root until the span is `half_span` (|x|, m).

    Sources often model a split-tip winglet's lower feather too flat, which puts the aircraft's widest point
    outboard of the published span while the wing and the upper feather are right (737 MAX 8: lower feather
    tip at |x| 18.29 m, published span 35.92 m). A uniform squeeze would distort the upper feather, so only
    the vertices of the lower element are rotated, in the span/up (x, z) plane about the chordwise axis
    through (`root_x`, `root_z`) (both wings, mirrored). They are the vertices outboard of `root_x` and below
    the separator line rising at `separator_deg` from the root; the rotation ramps in over `blend` metres of
    span (smoothstep) so the junction stays closed. Custom split normals are rotated with their vertices.

    The angle is solved from the geometry: the outermost lower-element vertex lands on |x| = `half_span`.
    Returns the angle (deg)."""
    import math
    import numpy as np

    tan_sep = math.tan(math.radians(separator_deg))

    def region(ax, z):
        return (ax > root_x) & (z < root_z + (ax - root_x) * tan_sep)

    # Outermost vertex of the lower element over both wings.
    tip = None
    for o in objs:
        mw = o.matrix_world
        for v in o.data.vertices:
            w = mw @ v.co
            if region(abs(w.x), w.z) and (tip is None or abs(w.x) > tip[0]):
                tip = (abs(w.x), w.z)
    if tip is None:
        raise RuntimeError("cant_lower_tip_device: no vertex below the separator outboard of the root")
    dx, dz = tip[0] - root_x, tip[1] - root_z
    radius = math.hypot(dx, dz)
    if not root_x < half_span < tip[0]:
        raise RuntimeError(f"cant_lower_tip_device: target |x| {half_span} not between the root {root_x} and the tip {tip[0]:.3f}")
    phi0 = math.atan2(dz, dx)
    phi = -math.acos((half_span - root_x) / radius)
    theta = phi0 - phi  # > 0: tip goes down

    moved = 0
    for o in objs:
        me = o.data
        mw = o.matrix_world
        inv = mw.inverted()
        rot_w = mw.to_3x3()
        rot_inv = rot_w.inverted()
        custom = me.has_custom_normals and len(me.loops) > 0
        if custom:
            corner = np.empty(len(me.loops) * 3, dtype=np.float32)
            me.corner_normals.foreach_get("vector", corner)
            corner = corner.reshape(-1, 3)
        angles = {}
        for v in me.vertices:
            w = mw @ v.co
            ax = abs(w.x)
            if not region(ax, w.z):
                continue
            t = min(max((ax - root_x) / blend, 0.0), 1.0)
            a = -theta * t * t * (3.0 - 2.0 * t)
            if a == 0.0:
                continue
            s = 1.0 if w.x >= 0 else -1.0
            px, pz = ax - root_x, w.z - root_z
            c, sn = math.cos(a), math.sin(a)
            w.x = s * (root_x + c * px - sn * pz)
            w.z = root_z + sn * px + c * pz
            v.co = inv @ w
            angles[v.index] = (a, s)
            moved += 1
        if custom and angles:
            loop_vert = np.empty(len(me.loops), dtype=np.int64)
            me.loops.foreach_get("vertex_index", loop_vert)
            for li, vi in enumerate(loop_vert):
                if vi not in angles:
                    continue
                a, s = angles[vi]
                n = rot_w @ mathutils.Vector(corner[li])
                nx, nz = s * n.x, n.z
                c, sn = math.cos(a), math.sin(a)
                n.x, n.z = s * (c * nx - sn * nz), sn * nx + c * nz
                corner[li] = tuple((rot_inv @ n).normalized())
            me.normals_split_custom_set([tuple(v) for v in corner])
        me.update()
    print(f"STAGE2 tip device: lower element canted down {math.degrees(theta):.1f} deg about |x|={root_x}, z={root_z} "
          f"(tip |x| {tip[0]:.3f} -> {half_span}), {moved} vertices")
    return math.degrees(theta)
