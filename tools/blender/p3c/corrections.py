"""Part-wise size corrections of the P-3 source (run at the end of stage 1, in model space).

The Sketchfab model has the right length and wing position, but its wing is ~14 % too long, its
fuselage ~7 % too fat, its fin ~20 % too short, its props sit on nacelles that are too far apart and
its landing gear is ~1.9 m (main) / 0.6 m (nose) too far forward. Every correction is a smooth
per-vertex map of the deformable structure (fuselage, wing skins, tail) plus rigid motions of the parts
that must keep their shape (nacelles with their props, landing gear). See config.CORRECTIONS.
"""
import math

import mathutils

from common import scene

V = mathutils.Vector


def piecewise(knots, x):
    """Piecewise-linear interpolation through sorted (x, y) knots, linear extrapolation outside."""
    if x <= knots[0][0]:
        (x0, y0), (x1, y1) = knots[0], knots[1]
    elif x >= knots[-1][0]:
        (x0, y0), (x1, y1) = knots[-2], knots[-1]
    else:
        k = 0
        while x > knots[k + 1][0]:
            k += 1
        (x0, y0), (x1, y1) = knots[k], knots[k + 1]
    return y0 + (y1 - y0) * (x - x0) / (x1 - x0)


class Morph:
    """The smooth map of the deformable structure."""

    def __init__(self, cfg):
        self.c = cfg
        f = cfg["fuselage_scale"]
        knots = [(0.0, 0.0), (cfg["side_of_body"], cfg["side_of_body"] * f)]
        for pre, post in cfg["nacelles"]:
            half = cfg["nacelle_half_width"]
            knots += [(pre - half, post - half), (pre + half, post + half)]
        knots.append((cfg["tip_pre"], cfg["tip_post"]))
        self.knots = knots

    def lateral(self, p):
        c = self.c
        if p.y >= c["tail_y"]:
            return p.x * c["fuselage_scale"]
        return math.copysign(piecewise(self.knots, abs(p.x)), p.x)

    def vertical(self, p):
        c = self.c
        s, zw = c["fuselage_scale"], c["wing_root_z"]
        if p.y >= c["tail_y"]:
            w = 1.0
        else:
            a, b = c["vertical_blend"]
            w = min(1.0, max(0.0, (b - abs(p.x)) / (b - a)))
        z = p.z + w * (1.0 - s) * (zw - p.z)
        fin = c["fin"]
        if fin["stretch"] and p.y >= fin["from_y"] and z > fin["root_z"]:
            z = fin["root_z"] + (z - fin["root_z"]) * fin["stretch"]
        return z

    def __call__(self, p):
        return V((self.lateral(p), p.y, self.vertical(p)))


def apply(cfg, report=print):
    """Applies the corrections in place. Returns ({prop number: (hub centre, axis, radius)}, {gear name: (min, max)})."""
    morph = Morph(cfg)
    objs = scene.mesh_objects()
    infos = {}
    for o in objs:
        mn, mx = scene.object_bounds(o)
        infos[o.name] = (o, mn, mx, (mn + mx) * 0.5)

    claimed = set()

    def take(region, test="center"):
        out = []
        for n, (o, mn, mx, c) in infos.items():
            if n in claimed:
                continue
            if test == "box":
                ok = all(region.contains((x, y, z)) for x in (mn.x, mx.x) for y in (mn.y, mx.y) for z in (mn.z, mx.z))
            else:
                ok = region.contains(c)
            if ok:
                out.append(o)
                claimed.add(n)
        return out

    def move(objs_, matrix):
        for o in objs_:
            o.data.transform(matrix)
            o.data.update()

    hubs, gear_bounds = {}, {}
    # 1. Propellers: rescale about the hub to the published diameter, then move with their nacelle.
    for prop in cfg["props"]:
        pieces = take(prop["region"], test="box")
        if not pieces:
            raise RuntimeError(f"prop {prop['number']}: nothing selected")
        mn, mx = scene.world_bounds(pieces)
        blades = [o for o in pieces if max(scene.object_bounds(o)[1] - scene.object_bounds(o)[0]) > 1.2]
        hub_y = sum(((a + b) * 0.5).y for a, b in (scene.object_bounds(o) for o in blades)) / max(1, len(blades))
        centre = V(((mn.x + mx.x) / 2, hub_y, (mn.z + mx.z) / 2))
        tip = min(scene.world_verts(pieces), key=lambda p: p.y)
        axis = (centre - tip).normalized() * -1.0  # forward (towards -Y)
        radius = max(((p - centre) - axis * (p - centre).dot(axis)).length for p in scene.world_verts(blades))
        k = cfg["prop_radius"] / radius
        target = morph(centre)
        m = mathutils.Matrix.Translation(target) @ mathutils.Matrix.Scale(k, 4) @ mathutils.Matrix.Translation(-centre)
        move(pieces, m)
        hubs[prop["number"]] = (target, axis, radius * k)
        report(f"STAGE1 prop {prop['number']}: {len(pieces)} pieces, measured D={2 * radius:.3f} -> {2 * radius * k:.3f} m, "
               f"hub {tuple(round(v, 3) for v in centre)} -> {tuple(round(v, 3) for v in target)}, "
               f"axis {tuple(round(v, 4) for v in axis)}")

    # 2. Landing gear: rigid moves (published axle stations), optional lengthening of the nose leg.
    for g in cfg["gear"]:
        pieces = take(g["region"])
        limit = g.get("max_piece_length")
        if limit:
            # Long strips along the bay edge belong to the nacelle, not to the leg.
            keep = []
            for o in pieces:
                omn, omx = scene.object_bounds(o)
                if omx.y - omn.y > limit:
                    claimed.discard(o.name)
                else:
                    keep.append(o)
            pieces = keep
        if not pieces:
            raise RuntimeError(f"gear {g['name']}: nothing selected")
        anchor = V(g["anchor"])
        d = morph(anchor) - anchor + V(g.get("extra", (0, 0, 0)))
        if g.get("lateral_to") is not None:
            d.x = g["lateral_to"] - anchor.x  # leg centre on the published track
        stretch = g.get("lengthen")
        if stretch:
            # Pieces below `split_z` translate down by `by`; pieces across it stretch between top and split.
            top, split, by = stretch["top_z"], stretch["split_z"], stretch["by"]
            for o in pieces:
                omn, omx = scene.object_bounds(o)
                if omx.y - omn.y > stretch.get("max_piece_length", 1.0):
                    continue  # bay doors keep their shape
                mw = o.matrix_world
                for v in o.data.vertices:
                    w = mw @ v.co
                    if w.z <= split:
                        w.z -= by
                    elif w.z < top:
                        w.z -= by * (top - w.z) / (top - split)
                    v.co = mw.inverted() @ w
                o.data.update()
        move(pieces, mathutils.Matrix.Translation(d))
        mn, mx = scene.world_bounds(pieces)
        gear_bounds[g["name"]] = (mn, mx)
        report(f"STAGE1 gear {g['name']}: {len(pieces)} pieces moved by {tuple(round(v, 3) for v in d)}, "
               f"now x[{mn.x:.2f},{mx.x:.2f}] y[{mn.y:.2f},{mx.y:.2f}] z[{mn.z:.2f},{mx.z:.2f}]")

    # 3. Nacelles: rigid with the nacelle band of the wing map.
    for nac in cfg["nacelle_regions"]:
        pieces = take(nac["region"])
        anchor = V(nac["anchor"])
        d = morph(anchor) - anchor
        move(pieces, mathutils.Matrix.Translation(d))
        report(f"STAGE1 nacelle {nac['name']}: {len(pieces)} pieces moved by {tuple(round(v, 3) for v in d)}")

    # 4. Everything else: the smooth map, per vertex.
    rest = [infos[n][0] for n in infos if n not in claimed]
    for o in rest:
        mw = o.matrix_world
        inv = mw.inverted()
        for v in o.data.vertices:
            v.co = inv @ morph(mw @ v.co)
        o.data.update()
    report(f"STAGE1 morphed {len(rest)} pieces; lateral knots {[(round(a, 2), round(b, 2)) for a, b in morph.knots]}")
    return hubs, gear_bounds
