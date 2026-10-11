"""Spanwise planform correction for source models whose wings are out of proportion with the fuselage.

Some sources get the fuselage right but the wing span wrong (the KC-135R source is ~11 % too long in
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
