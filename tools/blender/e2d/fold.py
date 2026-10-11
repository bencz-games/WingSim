"""Grumman "Sto-Wing" fold: one skewed hinge axis that takes the outer wing panel from spread to stowed
(span pointing aft alongside the fuselage, leading edge down, upper surface facing outboard).

Given the spread frame of the panel (span s, chord c, upper normal u) and the wanted stowed frame
(s', c', u'), the rotation is R = [s' c' u'] [s c u]^T; its axis and angle follow from R. The rotation is
then placed in space with a hinge point h (p' = h + R (p - h)): any translation perpendicular to the axis
can be produced by moving h, so h is found by least squares from a wanted stowed position of the panel
root and checked against clearances (nacelle fairing, outer fins, deck), see `solve`.
"""
import math

import mathutils

V = mathutils.Vector
M = mathutils.Matrix


def frame(s, c_hint, u_hint):
    s = V(s).normalized()
    c = V(c_hint) - s * V(c_hint).dot(s)
    c.normalize()
    u = s.cross(c)
    if u.dot(V(u_hint)) < 0:
        u = -u
    return s, c, u


def rotation_between(src, dst):
    """Rotation taking the orthonormal triad `src` onto `dst` (same handedness required)."""
    S = M((src[0], src[1], src[2])).transposed()   # columns s, c, u
    D = M((dst[0], dst[1], dst[2])).transposed()
    if abs(S.determinant() - D.determinant()) > 1e-6:
        raise RuntimeError("fold frames of different handedness")
    return D @ S.transposed()


def axis_angle(R):
    tr = R[0][0] + R[1][1] + R[2][2]
    angle = math.acos(max(-1.0, min(1.0, (tr - 1) / 2)))
    axis = V((R[2][1] - R[1][2], R[0][2] - R[2][0], R[1][0] - R[0][1]))
    return axis.normalized(), angle


def hinge_point(R, axis, root, root_target, near):
    """Point h on the hinge such that R maps `root` as close as possible to `root_target`
    (exact perpendicular to the axis), chosen as the point of that axis line nearest `near`."""
    # (I - R) h = root_target - R root ; the axis direction is the null space of (I - R).
    rhs = V(root_target) - R @ V(root)
    rhs -= axis * rhs.dot(axis)                       # the axial part cannot be produced by a rotation
    A = M.Identity(3) - R
    # Solve in the plane perpendicular to the axis: least squares with the axis constraint.
    At = A.transposed()
    N = At @ A + M(((axis.x * axis.x, axis.x * axis.y, axis.x * axis.z),
                    (axis.y * axis.x, axis.y * axis.y, axis.y * axis.z),
                    (axis.z * axis.x, axis.z * axis.y, axis.z * axis.z)))
    h = N.inverted() @ (At @ rhs)
    # Slide along the axis to the point nearest `near`.
    return h + axis * (V(near) - h).dot(axis)


def apply(R, h, p):
    return h + R @ (V(p) - h)


def evaluate(points, R, h, side_sign, checks):
    """Clearance metrics of the stowed panel. side_sign: -1 right wing (-X), +1 left wing."""
    folded = [apply(R, h, p) for p in points]
    ax = [side_sign * q.x for q in folded]
    out = {"max_abs_x": max(ax), "min_abs_x": min(ax), "min_z": min(q.z for q in folded),
           "max_z": max(q.z for q in folded), "max_y": max(q.y for q in folded), "min_y": min(q.y for q in folded)}
    for name, (y0, y1, z0, z1) in checks.items():
        sel = [side_sign * q.x for q in folded if y0 <= q.y <= y1 and z0 <= q.z <= z1]
        out[name] = min(sel) if sel else float("inf")
    return out
