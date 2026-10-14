"""Poses an imported WingSim glTF in Blender exactly as the runtime's PackageAnimator does (Engine/Animation), for the
verification renders of converted models: `rotate`, `spin` (an angle), `translate`, `keyframes`, `visible` and
`lookAt` bindings of an `animations.json`, evaluated on a dictionary of bus values.

Frames: node local transforms are posed as  local = T(translation in the parent's rest space) . rest . Rx(angle),
which is the column-vector form of the runtime's row-vector  Rx * rest * T. Body-axis vectors (X fwd, Y right, Z down)
map to Blender model space as (-Y, -X, -Z).
"""
import json
import math
import re

import bpy
import mathutils


def read_jsonc(path):
    text = open(path, encoding="utf-8").read()
    text = re.sub(r"^\s*//.*$", "", text, flags=re.M)
    return json.loads(text)


def body_to_model(v):
    return mathutils.Vector((-v[1], -v[0], -v[2]))


class Poser:
    def __init__(self, bindings):
        self.bindings = bindings
        self.rest = {}
        for o in bpy.data.objects:
            self.rest[o.name] = (o.matrix_basis.copy(), o.matrix_world.copy())

    def node(self, name):
        o = bpy.data.objects.get(name)
        if o is None:
            # Blender appends .001 to names that collide with data (e.g. a mesh named like its node)
            for cand in bpy.data.objects:
                if cand.name.split(".")[0] == name:
                    return cand
        return o

    def parent_rest_world(self, o):
        p = o.parent
        return self.rest[p.name][1] if p is not None else mathutils.Matrix.Identity(4)

    def apply(self, values, spin_angle_deg=30.0):
        rot = {}
        trans = {}
        looks = []
        for b in self.bindings:
            names = [b["node"]] if "node" in b else b.get("nodes", [])
            for name in names:
                o = self.node(name)
                if o is None:
                    continue
                if "rotate" in b:
                    r = b["rotate"]
                    rot[o.name] = rot.get(o.name, 0.0) + values.get(r["var"], 0.0) * r.get("scale", 1.0) + r.get("offset", 0.0)
                elif "spin" in b:
                    if values.get(b["spin"]["var"], 0.0) != 0.0:
                        rot[o.name] = rot.get(o.name, 0.0) + spin_angle_deg
                elif "translate" in b:
                    t = b["translate"]
                    d = body_to_model(t["axis"]) * (values.get(t["var"], 0.0) * t.get("scale", 1.0))
                    trans[o.name] = trans.get(o.name, mathutils.Vector()) + d
                elif "keyframes" in b:
                    k = b["keyframes"]
                    a, tr = evaluate_keys(k["keys"], values.get(k["var"], 0.0))
                    rot[o.name] = rot.get(o.name, 0.0) + a
                    trans[o.name] = trans.get(o.name, mathutils.Vector()) + body_to_model(tr)
                elif "visible" in b:
                    v = b["visible"]
                    x = values.get(v["var"], 0.0)
                    shown = (v.get("min") is None or x >= v["min"]) and (v.get("max") is None or x <= v["max"])
                    for c in [o] + list(o.children_recursive):
                        c.hide_render = not shown
                elif "lookAt" in b:
                    looks.append((o, b["lookAt"]))
        for name, (basis, _) in self.rest.items():
            o = bpy.data.objects[name]
            if o.type == 'ARMATURE':
                continue
            a = rot.get(name, 0.0)
            t = trans.get(name)
            m = basis
            if a:
                m = m @ mathutils.Matrix.Rotation(math.radians(a), 4, 'X')
            if t is not None:
                tp = self.parent_rest_world(o).to_3x3().inverted() @ t
                m = mathutils.Matrix.Translation(tp) @ m
            o.matrix_basis = m
        bpy.context.view_layer.update()
        for o, look in looks:
            self.look_at(o, look)
            bpy.context.view_layer.update()

    def look_at(self, o, look):
        """Rotates `o` about its local X so its track axis (or its link to the elbow) points at the target point,
        which moves with the target node; a slave node closes the two-link chain (FlightGear locked-track)."""
        target = self.node(look["target"])
        if target is None:
            return
        p_rest = body_to_model(look["targetPoint"])
        p_now = target.matrix_world @ self.rest[target.name][1].inverted() @ p_rest
        basis_rest, world_rest = self.rest[o.name]
        parent_now = o.parent.matrix_world if o.parent is not None else mathutils.Matrix.Identity(4)
        frame = parent_now @ basis_rest              # o's frame at angle 0, current parent
        q = frame.inverted() @ p_now                 # target in that frame
        inv_rest = world_rest.inverted()
        if "elbow" in look:
            e = inv_rest @ body_to_model(look["elbow"])
            p0 = inv_rest @ p_rest
            l1 = math.hypot(e.y, e.z)
            l2 = math.hypot(p0.y - e.y, p0.z - e.z)
            d = max(1e-6, math.hypot(q.y, q.z))
            c = max(-1.0, min(1.0, (l1 * l1 + d * d - l2 * l2) / (2 * l1 * d)))
            alpha = math.acos(c)
            bend0 = signed(p0.y, p0.z, e.y, e.z)          # rest angle from the target ray to the first link
            ray = math.atan2(q.z, q.y)
            link = ray + (alpha if bend0 >= 0 else -alpha)
            theta = link - math.atan2(e.z, e.y)
        else:
            t = inv_rest.to_3x3() @ body_to_model(look["trackAxis"])
            theta = signed(t.y, t.z, q.y, q.z)
        o.matrix_basis = basis_rest @ mathutils.Matrix.Rotation(theta, 4, 'X')
        bpy.context.view_layer.update()
        slave = self.node(look["slave"]) if look.get("slave") else None
        if slave is not None:
            s_basis, s_world = self.rest[slave.name]
            s_frame = o.matrix_world @ s_basis
            qs = s_frame.inverted() @ p_now
            u = s_world.inverted() @ p_rest
            phi = signed(u.y, u.z, qs.y, qs.z)
            slave.matrix_basis = s_basis @ mathutils.Matrix.Rotation(phi, 4, 'X')


def signed(ay, az, by, bz):
    """Angle about +X taking the (y, z) direction a to b."""
    return math.atan2(ay * bz - az * by, ay * by + az * bz)


def evaluate_keys(keys, x):
    if x <= keys[0]["at"]:
        k = keys[0]
        return k.get("rotate", 0.0), k.get("translate", [0, 0, 0])
    if x >= keys[-1]["at"]:
        k = keys[-1]
        return k.get("rotate", 0.0), k.get("translate", [0, 0, 0])
    for a, b in zip(keys, keys[1:]):
        if x <= b["at"]:
            t = (x - a["at"]) / (b["at"] - a["at"])
            ra, rb = a.get("rotate", 0.0), b.get("rotate", 0.0)
            ta, tb = a.get("translate", [0, 0, 0]), b.get("translate", [0, 0, 0])
            return ra + (rb - ra) * t, [ta[i] + (tb[i] - ta[i]) * t for i in range(3)]
    return 0.0, [0, 0, 0]
