"""Hinge frames for movable parts.

WingSim convention: a movable node has its origin on the hinge, local X along the hinge and a
positive rotation about local X is the natural deployment direction. The `wingsim_positive` custom
property documents that direction:

  te_down  trailing edge down (ailerons, elevators, flaps)      te_up    trailing edge up (spoilers)
  le_down  leading edge down (slats, Krueger flaps)             te_right trailing edge to the right (rudder)
  retract  landing gear retraction                               open     doors
  down     part swings down (refuelling boom elevation)          right    part swings to the right
  spin     continuous rotation (fans, wheels)                    extend   translation along local X
"""
import mathutils

from . import scene

# Direction in which the part's centroid moves for a small positive rotation (model space).
MOTION = {
    "te_down": (0, 0, -1), "te_up": (0, 0, 1), "le_down": (0, 0, -1),
    "te_right": (-1, 0, 0), "te_left": (1, 0, 0), "down": (0, 0, -1), "up": (0, 0, 1),
    "right": (-1, 0, 0), "left": (1, 0, 0), "forward": (0, -1, 0), "aft": (0, 1, 0),
    "inboard_R": (1, 0, 0), "inboard_L": (-1, 0, 0),
}


def hinge_points(obj, edge):
    """Inboard/outboard points of the forward ("le") or aft ("te") edge of a spanwise surface."""
    vs = scene.world_verts([obj])
    ax = [abs(v.x) for v in vs]
    lo, hi = min(ax), max(ax)
    band = 0.06 * (hi - lo) + 0.02

    def edge_point(subset):
        if edge == "le":
            ext = min(v.y for v in subset)
            pts = [v for v in subset if v.y <= ext + 0.03]
        else:
            ext = max(v.y for v in subset)
            pts = [v for v in subset if v.y >= ext - 0.03]
        return sum(pts, mathutils.Vector()) / len(pts)

    inner = edge_point([v for v in vs if abs(v.x) <= lo + band])
    outer = edge_point([v for v in vs if abs(v.x) >= hi - band])
    return inner, outer


def place_pivot(obj, hinge, positive):
    """Spanwise surface pivot from its own geometry (737 pipeline): origin on the inboard end of the
    forward ("le") or aft ("te") edge, local X along that edge, oriented for `positive`."""
    if hinge == "none":
        mn, mx = scene.object_bounds(obj)
        scene.set_frame(obj, (mn + mx) * 0.5, (-1, 0, 0))
        return
    inner, outer = hinge_points(obj, hinge)
    axis = outer - inner
    # Orient local X so that a positive rotation is the natural deployment direction.
    # Rotating about an axis pointing to world -X moves aft points down.
    wants_minus_x = positive in ("te_down",)
    if positive in ("te_up", "le_down"):
        wants_minus_x = False
    if (axis.x < 0) != wants_minus_x:
        axis = -axis
    scene.set_frame(obj, inner, axis)
    obj["wingsim_positive"] = positive


def centroid(obj):
    vs = scene.world_verts([obj])
    return sum(vs, mathutils.Vector()) / max(1, len(vs))


def orient_axis(axis, origin, point, positive):
    """Flips `axis` so that a small positive rotation about it moves `point` along MOTION[positive]."""
    axis = mathutils.Vector(axis).normalized()
    want = mathutils.Vector(MOTION[positive])
    r = mathutils.Vector(point) - mathutils.Vector(origin)
    r -= axis * r.dot(axis)
    if axis.cross(r).dot(want) < 0:
        axis = -axis
    return axis


def place_hinge(obj, p0, p1, positive, up_hint=(0.0, 0.0, 1.0), ref=None):
    """Origin on the hinge line p0→p1 (at p0), local X along it, oriented so a positive rotation
    moves the part's centroid (or `ref`) in the natural deployment direction for `positive`."""
    p0, p1 = mathutils.Vector(p0), mathutils.Vector(p1)
    axis = orient_axis(p1 - p0, p0, centroid(obj) if ref is None else ref, positive)
    up = mathutils.Vector(up_hint)
    if abs(up.normalized().dot(axis)) > 0.95:
        up = mathutils.Vector((0, -1, 0))
    scene.set_frame(obj, p0, axis, up_hint=up)
    obj["wingsim_positive"] = positive


def le_hinge_line(obj, chord_dir=(0, 1, 0), span_dir=None):
    """Hinge line along the forward edge of a surface of any orientation: the extreme points along
    `-chord_dir` near both spanwise ends (span axis = principal horizontal extent if not given)."""
    vs = scene.world_verts([obj])
    chord = mathutils.Vector(chord_dir).normalized()
    if span_dir is None:
        mn, mx = scene.object_bounds(obj)
        ext = mx - mn
        span = mathutils.Vector((1, 0, 0)) if ext.x >= ext.z else mathutils.Vector((0, 0, 1))
    else:
        span = mathutils.Vector(span_dir).normalized()
    ts = [v.dot(span) for v in vs]
    lo, hi = min(ts), max(ts)
    band = 0.06 * (hi - lo) + 0.02

    def edge_point(subset):
        ext = min(v.dot(chord) for v in subset)
        pts = [v for v in subset if v.dot(chord) <= ext + 0.03]
        return sum(pts, mathutils.Vector()) / len(pts)

    a = edge_point([v for v, t in zip(vs, ts) if t <= lo + band])
    b = edge_point([v for v, t in zip(vs, ts) if t >= hi - band])
    return a, b
