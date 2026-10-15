"""Stage 0 of the FlightGear converter (research 14 E1 §7): FlightGear model XML -> scene tree + animations.

Plain Python (no bpy): reads a model XML the way FlightGear does and writes an intermediate JSON that the
Blender stages consume:

* PropertyList files with `include=` attributes, `<model>` sub-models with `<offsets>` (x/y/z-m, roll/pitch/
  heading-deg) and `<overlay>`, `<path>` to an .ac file or another model XML;
* the scene tree: for each model file an align group (its offsets), the AC3D objects of its `<path>` (by
  name, with their hierarchy) and its sub-models (named by `<name>`);
* animations installed exactly like simgear's `SGAnimation::apply`/`installInGroup`: for every group of the
  tree (children first), the direct children whose name is listed in `<object-name>` (or every child when there
  is none) are moved into one new animation group created in that parent. A later animation of an object that
  is already inside an earlier animation's group therefore wraps it from *inside* (it is applied first, in the
  object's frame); naming an animation (`<name>`) lets a later one wrap the whole group from outside;
* every animation's parameters normalised (property, factor, offset, clamp, interpolation table, centre and
  axis in the model frame, conditions, pick bindings, light parameters).

Frames: FlightGear model axes are x aft, y right, z up (metres); everything in the output is in the frame of the
top-level model file (`frame: "fg-model"`). Rotations follow simgear's SGRotateTransform: right-handed about the
axis (its `set_rotation` negates the angle and writes the transposed matrix for OSG's row vectors; the converted
spoilers, whose angle is never negative, confirm it: they rise). `stage_parts.py` re-bases each rotate group on a
hinge with local X = axis so the WingSim angle equals FlightGear's. An axis given by a line object (`<axis><object-name>`)
keeps the ordering rule simgear applies to its two ends (`axis_order`: "x" by default, FlightGear 2020.3 and prior; "xyz"
from a file's `<defaults><axis-animation-vertex-order-xyz/>` or the axis's `<order-by-xyz/>`; `axis_swap` from
`<swap-axis-direction/>`); `stage_parts.axis_line_ends` turns it into the axis.

Usage: python3 -I fg_xml.py <aircraft-dir> <model.xml> <out.json> [--alias-from <set-or-main.xml> ...]
"""
import json
import math
import os
import re
import sys
import xml.etree.ElementTree as ET

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from common import ac3d  # noqa: E402

GROUP_TYPES = {"group", "rotate", "translate", "spin", "scale", "knob", "slider", "select", "locked-track",
               "range", "billboard", "textranslate", "texrotate", "timed", "flash", "dist-scale",
               "pick", "touch", "noshadow", "interaction", "light", "spot"}
# Types whose group carries a transform (the rest only change state or visibility).
TRANSFORM_TYPES = {"rotate", "translate", "spin", "scale", "knob", "slider", "locked-track"}


# ---- Property lists ---------------------------------------------------------------------------------

class Props:
    """A FlightGear property node: name, attributes, text and ordered children."""
    __slots__ = ("tag", "attrs", "text", "children")

    def __init__(self, tag, attrs=None, text="", children=None):
        self.tag, self.attrs, self.text = tag, attrs or {}, text
        self.children = children if children is not None else []

    def all(self, tag):
        return [c for c in self.children if c.tag == tag]

    def first(self, tag):
        for c in self.children:
            if c.tag == tag:
                return c
        return None

    def get(self, tag, default=None):
        c = self.first(tag)
        if c is None:
            return default
        return c.text.strip()

    def num(self, *tags, default=None):
        for t in tags:
            c = self.first(t)
            if c is not None and c.text.strip():
                try:
                    return float(c.text.strip())
                except ValueError:
                    return default
        return default

    def to_json(self):
        """Generic structure (conditions, bindings): {"tag": ..., "text": ..., "children": [...]}."""
        out = {"tag": self.tag}
        if self.text.strip():
            out["text"] = self.text.strip()
        if self.attrs:
            out["attrs"] = dict(self.attrs)
        if self.children:
            out["children"] = [c.to_json() for c in self.children]
        return out


class Resolver:
    """Maps FlightGear paths ("Aircraft/<dir>/...", relative paths) to files of the aircraft directory."""

    def __init__(self, aircraft_dir):
        self.aircraft_dir = os.path.abspath(aircraft_dir)
        self.name = os.path.basename(self.aircraft_dir.rstrip("/"))
        self.missing = set()

    def resolve(self, path, base_dir):
        path = path.strip()
        if path.startswith("Aircraft/"):
            rest = path[len("Aircraft/"):]
            head, _, tail = rest.partition("/")
            if head == self.name:
                return os.path.join(self.aircraft_dir, tail)
            self.missing.add(path)
            return None
        p = os.path.normpath(os.path.join(base_dir, path))
        return p


def read_props(path, resolver, depth=0):
    """Reads a PropertyList file with its `include=` attributes resolved (included children first)."""
    if depth > 16:
        raise ValueError(f"{path}: include depth")
    tree = ET.parse(path)
    base = os.path.dirname(path)

    def convert(el):
        node = Props(el.tag, {k: v for k, v in el.attrib.items()}, el.text or "")
        inc = el.attrib.get("include")
        if inc:
            ipath = resolver.resolve(inc, base)
            if ipath and os.path.exists(ipath):
                included = read_props(ipath, resolver, depth + 1)
                node.children.extend(included.children)
            else:
                resolver.missing.add(inc)
        for child in el:
            if not isinstance(child.tag, str):
                continue   # comments, processing instructions
            node.children.append(convert(child))
        return node

    return convert(tree.getroot())


# ---- Matrices (column-vector convention, 4x4 lists) ---------------------------------------------

def mat_mul(a, b):
    return [[sum(a[r][k] * b[k][c] for k in range(4)) for c in range(4)] for r in range(4)]


def mat_identity():
    return [[1.0 if r == c else 0.0 for c in range(4)] for r in range(4)]


def mat_translate(x, y, z):
    m = mat_identity()
    m[0][3], m[1][3], m[2][3] = x, y, z
    return m


def mat_rotate(axis, deg):
    a = math.radians(deg)
    x, y, z = axis
    c, s, t = math.cos(a), math.sin(a), 1 - math.cos(a)
    return [[t * x * x + c, t * x * y - s * z, t * x * z + s * y, 0],
            [t * x * y + s * z, t * y * y + c, t * y * z - s * x, 0],
            [t * x * z - s * y, t * y * z + s * x, t * z * z + c, 0],
            [0, 0, 0, 1.0]]


def offsets_matrix(off):
    """simgear: align = makeRotate(pitch about Y, roll about X, heading about Z) * translate (OSG row
    vectors: pitch first, then roll, then heading, then the translation)."""
    if off is None:
        return mat_identity()
    pitch = off.num("pitch-deg", default=0.0)
    roll = off.num("roll-deg", default=0.0)
    heading = off.num("heading-deg", default=0.0)
    r = mat_mul(mat_rotate((0, 0, 1), heading), mat_mul(mat_rotate((1, 0, 0), roll), mat_rotate((0, 1, 0), pitch)))
    t = mat_translate(off.num("x-m", default=0.0), off.num("y-m", default=0.0), off.num("z-m", default=0.0))
    return mat_mul(t, r)


def apply_point(m, p):
    return [m[r][0] * p[0] + m[r][1] * p[1] + m[r][2] * p[2] + m[r][3] for r in range(3)]


def apply_vector(m, v):
    return [m[r][0] * v[0] + m[r][1] * v[1] + m[r][2] * v[2] for r in range(3)]


# ---- Scene tree -------------------------------------------------------------------------------------

class Node:
    """A node of the FlightGear scene graph as built from the XML: an align group of a model file, an AC3D
    object, or an animation group."""
    _ids = 0

    def __init__(self, kind, name, parent=None):
        Node._ids += 1
        self.id = Node._ids
        self.kind = kind          # "model" | "ac" | "anim"
        self.name = name or ""
        self.children = []
        self.parent = parent
        self.data = {}

    def add(self, child):
        child.parent = self
        self.children.append(child)

    def walk(self):
        yield self
        for c in self.children:
            yield from c.walk()


class Converter:
    def __init__(self, aircraft_dir, aliases=None, skip_paths=()):
        self.resolver = Resolver(aircraft_dir)
        self.aliases = aliases or {}
        self.skip_paths = [re.compile(p) for p in skip_paths]
        self.acfiles = {}          # path -> parsed AcFile (geometry is read again in Blender; here names/bounds)
        self.animations = []       # normalised, in install order
        self.effects = []
        self.warnings = []
        self.unsupported = {}

    # -- loading ---------------------------------------------------------------------------------
    def load_model(self, path, parent, frame, name="", overlay=None, condition=None, usage=None, chain=(), vertex_order="x"):
        """Loads one model file under `parent`; `frame` = this file's frame -> top model frame. `vertex_order` is how
        simgear orders the two ends of an axis line object for this file's animations ("x": FlightGear 2020.3 and prior,
        the default; "xyz"), set by a file's `<defaults>` and inherited by its sub-models (SGReaderWriterXML)."""
        rel = os.path.relpath(path, self.resolver.aircraft_dir)
        if any(p.search(rel) for p in self.skip_paths):
            self.warnings.append(f"skipped model {rel} (configuration)")
            return None
        group = Node("model", name, parent)
        parent.add(group)
        group.data.update({"file": rel, "frame": frame, "condition": condition, "usage": usage})
        if path.endswith(".ac"):
            self._add_ac(group, path, frame)
            return group
        props = read_props(path, self.resolver)
        if overlay is not None:
            props.children.extend(overlay.children)
        defaults = props.first("defaults")
        if defaults is not None:
            if defaults.first("axis-animation-vertex-order-xyz") is not None:
                vertex_order = "xyz"
            if defaults.first("axis-animation-vertex-order-x") is not None:
                vertex_order = "x"
        self._vertex_order = vertex_order
        off = props.first("offsets")
        fmat = mat_mul(frame, offsets_matrix(off)) if off is not None else frame
        group.data["frame"] = fmat
        model_path = props.get("path")
        if model_path:
            p = self.resolver.resolve(model_path, os.path.dirname(path))
            if p and os.path.exists(p) and p.endswith(".ac"):
                self._add_ac(group, p, fmat)
            elif p and os.path.exists(p) and p.endswith(".xml"):
                self.load_model(p, group, fmat, chain=chain + (rel,), vertex_order=vertex_order)
            elif not (model_path.endswith("empty.ac")):
                self.warnings.append(f"{rel}: model path '{model_path}' not found")
        for sub in props.all("model"):
            spath = sub.get("path")
            if not spath:
                continue
            p = self.resolver.resolve(spath, os.path.dirname(path))
            if p is None or not os.path.exists(p):
                self.warnings.append(f"{rel}: sub-model '{spath}' not available")
                continue
            soff = sub.first("offsets")
            smat = mat_mul(fmat, offsets_matrix(soff))
            cond = sub.first("condition")
            self.load_model(p, group, smat, name=sub.get("name", ""), overlay=sub.first("overlay"),
                            condition=cond.to_json() if cond is not None else None, usage=sub.get("usage"),
                            chain=chain + (rel,), vertex_order=vertex_order)
        for eff in props.all("effect"):
            self.effects.append({"file": rel, "inherits": eff.get("inherits-from"),
                                 "objects": [o.text.strip() for o in eff.all("object-name")],
                                 "params": eff.first("parameters").to_json() if eff.first("parameters") is not None else None})
        # animations of this file, in order, on this file's subtree (a sub-model may have changed the vertex order)
        self._vertex_order = vertex_order
        for anim in props.all("animation"):
            self._install(group, anim, fmat, rel)
        return group

    def _add_ac(self, group, path, frame):
        if path not in self.acfiles:
            self.acfiles[path] = ac3d.parse(path)
        acf = self.acfiles[path]
        rel = os.path.relpath(path, self.resolver.aircraft_dir)

        def add(obj, parent):
            n = Node("ac", obj.name, parent)
            parent.add(n)
            n.data.update({"ac": rel, "object": obj.index, "frame": frame,
                           "geometry": obj.has_geometry, "texture": obj.texture})
            for k in obj.kids:
                add(k, n)

        for k in acf.world.kids:
            add(k, group)

    # -- animations (simgear SGAnimation::apply / installInGroup) ----------------------------------
    def _install(self, root, anim, frame, rel):
        a = self._normalise(anim, frame, rel)
        if a is None:
            return
        names = a["objects"]
        installed = set()
        groups = []

        def install_in_group(group, targets):
            anim_group = None
            for nm in targets:
                i = len(group.children) - 1
                while i >= 0:
                    child = group.children[i]
                    if child.id not in installed and child is not anim_group and (nm == "" or child.name == nm):
                        installed.add(child.id)
                        if anim_group is None:
                            anim_group = Node("anim", a.get("name") or "", None)
                            anim_group.data["anim"] = len(self.animations)
                            groups.append(anim_group)
                            installed.add(anim_group.id)
                            # simgear appends the new group at the end of the parent's children
                            group.children.append(anim_group)
                            anim_group.parent = group
                        group.children.pop(i)
                        anim_group.children.insert(0, child)
                        child.parent = anim_group
                    i -= 1

        def visit(group):
            # osg::NodeVisitor: children first, then splice the animation group into this group
            for c in list(group.children):
                visit(c)
            install_in_group(group, names)

        # The animation belongs to the file's root group. Without object names simgear wraps the root's direct
        # children only (SGAnimation::apply special case); with names it searches the whole subtree.
        if names:
            visit(root)
        else:
            install_in_group(root, [""])
        a["groups"] = [g.id for g in groups]
        a["found"] = len(installed)
        if names and not installed:
            self.warnings.append(f"{rel}: animation '{a['type']}' {a.get('name') or ''} found none of {names[:6]}")
        index = len(self.animations)
        self.animations.append(a)
        if a["type"] == "locked-track" and a.get("slave_name") and groups:
            self._install_slave(root, groups[0], a, index, rel)

    def _install_slave(self, root, group, a, master, rel):
        """The second link of a two-link locked-track: its own rotation group at the slave centre, about the same
        lock axis, below the first link's group (SGTrackToAnimation rotates both)."""
        def find(n):
            if n.kind == "ac" and n.name == a["slave_name"]:
                return n
            for c in n.children:
                hit = find(c)
                if hit is not None:
                    return hit
            return None
        slave = find(group) or find(root)
        if slave is None:
            self.warnings.append(f"{rel}: locked-track slave '{a['slave_name']}' not found")
            return
        s = {"type": "locked-track-slave", "file": rel, "objects": [slave.name], "name": None, "master": master,
             "center": a.get("slave_center"), "lock_axis": a.get("lock_axis"), "axis": a.get("lock_axis")}
        g = Node("anim", "", None)
        g.data["anim"] = len(self.animations)
        old_parent = slave.parent
        old_parent.children.remove(slave)
        group.children.append(g)
        g.parent = group
        g.children.append(slave)
        slave.parent = g
        s["groups"] = [g.id]
        s["found"] = 1
        self.animations.append(s)

    def _prop(self, p):
        if p is None:
            return None
        p = p.strip()
        key = p.lstrip("/")
        if key in self.aliases:
            return self.aliases[key]
        return p

    def _value_source(self, anim):
        """property or expression of an animation (FlightGear: <property> or <expression>)."""
        prop = anim.get("property")
        expr = anim.first("expression")
        out = {}
        if prop:
            out["property"] = self._prop(prop)
        if expr is not None:
            out["expression"] = self._expr_json(expr)
        return out

    def _expr_json(self, node):
        j = node.to_json()

        def fix(n):
            if n.get("tag") == "property" and "text" in n:
                n["text"] = self._prop(n["text"])
            for c in n.get("children", []):
                fix(c)
        fix(j)
        return j

    def _normalise(self, anim, frame, rel):
        # simgear: an animation without a type (or "none"/"null") is a plain named group (SGGroupAnimation)
        t = anim.get("type") or "group"
        if t in ("none", "null"):
            t = "group"
        objects = [o.text.strip() for o in anim.all("object-name")]
        a = {"type": t, "file": rel, "objects": objects, "name": anim.get("name")}
        a.update(self._value_source(anim))
        for key in ("factor", "offset", "offset-deg", "offset-m", "min", "max", "min-deg", "max-deg",
                    "min-m", "max-m", "step", "scroll", "starting-position-deg", "default", "x-factor", "y-factor",
                    "z-factor", "x-offset", "y-offset", "z-offset", "min-factor", "max-factor"):
            v = anim.num(key)
            if v is not None:
                a[key.replace("-", "_")] = v
        if anim.first("factor") is not None and anim.first("factor").first("property") is not None:
            a["factor_property"] = self._prop(anim.first("factor").get("property"))
        interp = anim.first("interpolation")
        if interp is not None:
            a["interpolation"] = [[e.num("ind", default=0.0), e.num("dep", default=0.0)] for e in interp.all("entry")]
        cond = anim.first("condition")
        if cond is not None:
            a["condition"] = self._cond_json(cond)
        center = anim.first("center")
        if center is not None:
            c = [center.num("x-m", default=0.0), center.num("y-m", default=0.0), center.num("z-m", default=0.0)]
            a["center"] = apply_point(frame, c)
        axis = anim.first("axis")
        if axis is not None:
            if axis.first("x1-m") is not None:
                p1 = [axis.num("x1-m", default=0.0), axis.num("y1-m", default=0.0), axis.num("z1-m", default=0.0)]
                p2 = [axis.num("x2-m", default=0.0), axis.num("y2-m", default=0.0), axis.num("z2-m", default=0.0)]
                p1w, p2w = apply_point(frame, p1), apply_point(frame, p2)
                d = [p2w[i] - p1w[i] for i in range(3)]
                a["axis"] = _normalise3(d)
                a["axis_length"] = _len3(d)
                if center is None and t in ("rotate", "knob", "spin"):
                    a["center"] = [(p1w[i] + p2w[i]) / 2 for i in range(3)]
            elif axis.first("object-name") is not None:
                a["axis_object"] = axis.get("object-name")
                # simgear's ordering of the line's two ends (SGAnimation::setCenterAndAxisFromObject, LineCollector)
                order = getattr(self, "_vertex_order", "x")
                if axis.first("order-by-xyz") is not None:
                    order = "xyz"
                elif axis.first("order-by-x") is not None:
                    order = "x"
                a["axis_order"] = order
                if axis.first("swap-axis-direction") is not None:
                    a["axis_swap"] = True
            else:
                # Last value wins when an element repeats (the A320 flight deck has <x> twice in places).
                v = [_last_num(axis, "x"), _last_num(axis, "y"), _last_num(axis, "z")]
                a["axis"] = _normalise3(apply_vector(frame, v))
        if t in ("locked-track",):
            for key in ("target-name", "slave-name"):
                v = anim.first(key)
                if v is not None:
                    a[key.replace("-", "_")] = v.text.strip()
            for key in ("slave-center", "target-center"):
                c = anim.first(key)
                if c is not None:
                    a[key.replace("-", "_")] = apply_point(frame, [c.num("x-m", default=0.0), c.num("y-m", default=0.0),
                                                                    c.num("z-m", default=0.0)])
            for key in ("track-axis", "up-axis", "lock-axis"):
                c = anim.first(key)
                if c is not None and c.children:
                    a[key.replace("-", "_")] = _normalise3(apply_vector(frame, [c.num("x", default=0.0), c.num("y", default=0.0),
                                                                                  c.num("z", default=0.0)]))
        if t in ("pick", "knob", "slider", "touch"):
            a["actions"] = [self._action_json(x) for x in anim.all("action")]
            for key in ("increase", "decrease", "release"):
                x = anim.first(key)
                if x is not None:
                    a[key] = self._action_json(x)
            for key in ("drag-direction", "drag-scale-px", "shift-repeat", "visible"):
                x = anim.first(key)
                if x is not None:
                    a[key.replace("-", "_")] = x.text.strip()
            hov = anim.first("hovered")
            if hov is not None:
                a["hovered"] = [self._binding_json(b) for b in hov.all("binding")]
        if t in ("material",):
            for key in ("emission", "diffuse", "ambient", "specular", "transparency"):
                x = anim.first(key)
                if x is not None:
                    a[key] = x.to_json()
                    for sub in ("factor-prop",):
                        if x.first(sub) is not None:
                            a[key + "_property"] = self._prop(x.get(sub))
            for key in ("property-base", "texture-prop", "texture", "global"):
                x = anim.first(key)
                if x is not None:
                    a[key.replace("-", "_")] = x.text.strip()
        if t in ("spot", "light"):
            a["light"] = anim.to_json()
            pos = anim.first("position")
            if pos is not None:
                a["position"] = apply_point(frame, [pos.num("x", "x-m", default=0.0), pos.num("y", "y-m", default=0.0),
                                                    pos.num("z", "z-m", default=0.0)])
            d = anim.first("direction")
            if d is not None:
                a["direction"] = _normalise3(apply_vector(frame, [d.num("x", default=0.0), d.num("y", default=0.0),
                                                                     d.num("z", default=0.0)]))
        if t in ("textranslate", "texrotate"):
            ax = anim.first("axis")
            if ax is not None:
                a["tex_axis"] = [ax.num("x", default=0.0), ax.num("y", default=0.0), ax.num("z", default=0.0)]
        if t not in GROUP_TYPES and t not in ("material", "shader", "flash", "enable-hot"):
            self.unsupported[t] = self.unsupported.get(t, 0) + 1
        return a

    def _cond_json(self, node):
        j = node.to_json()

        def fix(n):
            if n.get("tag") == "property" and "text" in n:
                n["text"] = self._prop(n["text"])
            for c in n.get("children", []):
                fix(c)
        fix(j)
        return j

    def _binding_json(self, b):
        out = {"command": b.get("command")}
        for key in ("property", "value", "step", "min", "max", "wrap", "factor", "offset", "script", "dialog-name",
                    "property-name", "condition"):
            x = b.first(key)
            if x is None:
                continue
            if key == "condition":
                out[key] = self._cond_json(x)
            elif key == "property":
                out[key] = self._prop(x.text)
            else:
                out[key.replace("-", "_")] = x.text.strip()
        props = [self._prop(p.text) for p in b.all("property")]
        if len(props) > 1:
            out["properties"] = props
        values = [v.text.strip() for v in b.all("value")]
        if len(values) > 1:
            out["values"] = values
        return out

    def _action_json(self, x):
        out = {"buttons": [int(b.text.strip()) for b in x.all("button") if b.text.strip().lstrip("-").isdigit()],
               "repeatable": x.get("repeatable") == "true",
               "bindings": [self._binding_json(b) for b in x.all("binding")]}
        mod = x.first("mod-up")
        if mod is not None:
            out["mod_up"] = [self._binding_json(b) for b in mod.all("binding")]
        if x.get("interval-sec"):
            out["interval_sec"] = float(x.get("interval-sec"))
        return out

    # -- output ---------------------------------------------------------------------------------
    def to_json(self, root):
        nodes = []
        for n in root.walk():
            d = {"id": n.id, "kind": n.kind, "name": n.name, "parent": n.parent.id if n.parent else None,
                 "children": [c.id for c in n.children]}
            for k, v in n.data.items():
                if v is not None:
                    d[k] = v
            nodes.append(d)
        return {
            "schema": "wingsim.fgconvert-scene/1",
            "frame": "fg-model: x aft, y right, z up (m); rotations right-handed about the axis (simgear)",
            "aircraft": self.resolver.aircraft_dir,
            "nodes": nodes,
            "animations": self.animations,
            "effects": self.effects,
            "acfiles": {os.path.relpath(p, self.resolver.aircraft_dir): {
                "materials": [m.to_dict() for m in f.materials],
                "objects": [{"index": o.index, "name": o.name, "kind": o.kind, "texture": o.texture,
                             "verts": len(o.verts) // 3, "surfs": len(o.surfs), "crease": o.crease,
                             "data": o.data or None}
                            for o in f.objects]} for p, f in self.acfiles.items()},
            "warnings": self.warnings,
            "unsupported": self.unsupported,
            "missing": sorted(self.resolver.missing),
        }


def _last_num(node, tag):
    vals = [c for c in node.children if c.tag == tag and c.text.strip()]
    if not vals:
        return 0.0
    try:
        return float(vals[-1].text.strip())
    except ValueError:
        return 0.0


def _len3(v):
    return math.sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2])


def _normalise3(v):
    n = _len3(v)
    return [v[0] / n, v[1] / n, v[2] / n] if n > 1e-12 else [1.0, 0.0, 0.0]


def read_aliases(paths, resolver):
    """`alias=` attributes of a -set.xml / main XML: property path -> aliased path (multiplayer generics)."""
    aliases = {}

    def walk(node, prefix):
        for c in node.children:
            idx = c.attrs.get("n")
            seg = c.tag + (f"[{idx}]" if idx not in (None, "0") else "")
            path = f"{prefix}/{seg}" if prefix else seg
            if "alias" in c.attrs:
                aliases[path] = c.attrs["alias"]
                if idx == "0":
                    aliases[f"{prefix}/{c.tag}[0]" if prefix else f"{c.tag}[0]"] = c.attrs["alias"]
            walk(c, path)

    for p in paths:
        walk(read_props(p, resolver), "")
    return aliases


def convert(aircraft_dir, model_xml, alias_files=(), skip_paths=()):
    resolver = Resolver(aircraft_dir)
    aliases = read_aliases([os.path.join(aircraft_dir, a) for a in alias_files], resolver)
    conv = Converter(aircraft_dir, aliases, skip_paths)
    root = Node("model", "__root__")
    root.data["frame"] = mat_identity()
    conv.load_model(os.path.join(aircraft_dir, model_xml), root, mat_identity())
    out = conv.to_json(root)
    out["aliases"] = aliases
    return out


def main(argv):
    args = argv[1:]
    alias_files = []
    skip = []
    while "--alias-from" in args:
        k = args.index("--alias-from")
        alias_files.append(args[k + 1])
        del args[k:k + 2]
    while "--skip" in args:
        k = args.index("--skip")
        skip.append(args[k + 1])
        del args[k:k + 2]
    aircraft_dir, model_xml, out = args[:3]
    data = convert(aircraft_dir, model_xml, alias_files, skip)
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    with open(out, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=1)
    kinds = {}
    for a in data["animations"]:
        kinds[a["type"]] = kinds.get(a["type"], 0) + 1
    print(f"STAGE0 {model_xml}: {len(data['nodes'])} nodes, {len(data['animations'])} animations "
          f"{dict(sorted(kinds.items(), key=lambda kv: -kv[1]))}, {len(data['warnings'])} warnings, "
          f"missing {len(data['missing'])}")


if __name__ == "__main__":
    main(sys.argv)
