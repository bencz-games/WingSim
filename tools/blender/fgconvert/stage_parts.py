"""Stage 2 of the FlightGear converter (research 14 E1 §7): the scene tree of one part -> Blender objects.

Input: the stage-0 scene (`fg_xml.py`), the aircraft configuration (e.g. `tools/blender/a320/config.py`) and a
part name. Output: a Blender scene in WingSim model space (nose tip at the origin on the fuselage centre line,
-Y forward, +Z up, -X right wing) with

* one object per FlightGear transform animation group that holds geometry of the part (rotate, translate, spin,
  knob, slider, locked-track) and per visibility group (select), nested as FlightGear nests them, each with its
  origin on the pivot: rotate/spin/knob groups have local X along the hinge, oriented so that the WingSim angle
  equals FlightGear's (simgear's SGRotateTransform turns right-handed about the axis: local X = axis) or, for the configured
  surfaces, so that a positive angle is the natural deployment (`POSITIVE`; the binding then carries sign -1);
* the static geometry merged per part (one node, one primitive per material), split where the configuration asks
  (the wings, which the rig skins; the left and right engines);
* a JSON description of every node (FlightGear animation, sign, pivot, body-axis translation axis) for the
  assembly step that writes `animations.json`, `cockpit.json` and `model.json`.

Geometry of different AC3D objects is never welded (FlightGear does not smooth across objects either).
"""
import json
import math
import os
import re

import bpy
import mathutils

from common import ac3d, scene as lib
from common.hinges import MOTION

TRANSFORM = {"rotate", "translate", "spin", "knob", "slider", "locked-track", "locked-track-slave"}
ROTATING = {"rotate", "spin", "knob"}


def snake(name):
    s = re.sub(r"[^0-9A-Za-z]+", "_", name)
    s = re.sub(r"(?<=[a-z0-9])(?=[A-Z])", "_", s)
    return re.sub(r"_+", "_", s).strip("_").lower() or "node"


def fg_to_model(datum):
    """4x4 FlightGear model frame (x aft, y right, z up) -> WingSim model space (Blender axes)."""
    x_nose, y_c, z_c = datum
    return mathutils.Matrix(((0, -1, 0, y_c), (1, 0, 0, -x_nose), (0, 0, 1, -z_c), (0, 0, 0, 1)))


def compute_datum(scene, acfiles, cfg):
    """Nose tip (min x of DATUM_OBJECT) and fuselage centre line (centre of the barrel section), FG frame."""
    for n in scene["nodes"]:
        if n["kind"] == "ac" and n["name"] == cfg.DATUM_OBJECT and n.get("geometry"):
            acf = acfiles[n["ac"]]
            obj = acf.objects[n["object"]]
            m = object_to_fg(n, obj)
            v = obj.verts
            pts = [m @ mathutils.Vector((v[k], v[k + 1], v[k + 2])) for k in range(0, len(v), 3)]
            x_nose = min(p.x for p in pts)
            # Exact planar section of the barrel (edges crossing x = x0): a low-poly skin has no vertex near most
            # stations, so a band of vertices would sample a door outline instead of the whole circumference.
            lo, hi = cfg.DATUM_SECTION_X
            x0 = 0.5 * (lo + hi)
            sec = []
            for _, refs in ac3d.surface_polygons(obj):
                ring = [pts[r[0]] for r in refs]
                for a, b in zip(ring, ring[1:] + ring[:1]):
                    da, db = a.x - x0, b.x - x0
                    if (da < 0) != (db < 0):
                        sec.append(a + (b - a) * (da / (da - db)))
            y_c = 0.5 * (min(p.y for p in sec) + max(p.y for p in sec))
            z_c = 0.5 * (min(p.z for p in sec) + max(p.z for p in sec))
            print(f"STAGE2 datum section x={x0:.2f}: width {max(p.y for p in sec) - min(p.y for p in sec):.3f} m, "
                  f"height {max(p.z for p in sec) - min(p.z for p in sec):.3f} m ({len(sec)} edge crossings)")
            return x_nose, y_c, z_c
    raise RuntimeError(f"datum object {cfg.DATUM_OBJECT} not in the scene")


def _np(m):
    return mathutils.Matrix(m)


def _np4(m):
    return mathutils.Matrix(m)


def axis_line_ends(obj, local_to_fg, order="x", swap=False):
    """(start, end) of an axis line object in the FlightGear model frame, as simgear orders them; the axis is end − start
    and the centre their midpoint (SGAnimation::setCenterAndAxisFromObject, its LineCollector). OSG's AC3D reader keeps a
    line's vertices in the order its surface references them; simgear then puts first the end with the greater X (the
    transformed x, FlightGear 2020.3 and prior, the default; strict comparison, so on a tie the second referenced vertex
    starts) or, with `order-by-xyz`, the lexicographically greater (x, y, z) of the untransformed vertices (to 0.01 mm);
    `swap-axis-direction` swaps them. The vertex list order alone is not the axis: it moved the A320's sidesticks left
    on a right roll and its thrust levers aft on thrust up (research 14 P1 §5.2,
    tests/WingSim.Tests/CockpitControlDirectionTests.cs)."""
    a, b = 0, 1
    for s in obj.surfs:
        if s.kind in (1, 2) and len(s.refs) >= 2 and s.refs[0][0] != s.refs[1][0]:
            a, b = s.refs[0][0], s.refs[1][0]
            break
    v = obj.verts
    va, vb = mathutils.Vector(v[3 * a:3 * a + 3]), mathutils.Vector(v[3 * b:3 * b + 3])
    ta, tb = local_to_fg @ va, local_to_fg @ vb
    if order == "xyz":
        first_a = False
        for k in range(3):
            if abs(va[k] - vb[k]) > 1e-5:
                first_a = vb[k] < va[k]
                break
    else:
        first_a = ta.x - tb.x > 1e-6
    start, end = (ta, tb) if first_a else (tb, ta)
    if swap:
        start, end = end, start
    return start, end


def object_to_fg(n, obj):
    """An AC object's vertices -> FlightGear model frame: the node's frame, AC3D -> FlightGear axes, and the object's own
    `loc`/`rot` chain in its file (the display screens of the A320 sit at their place only through `loc`)."""
    return _np(n["frame"]) @ _np4(ac3d.ac_to_fg4()) @ _np4(ac3d.object_world(obj))


class PartBuilder:
    def __init__(self, scene, cfg, part, acfiles, datum, livery=None, extra_attributes=None, light_ids=None):
        self.scene, self.cfg, self.part = scene, cfg, part
        self.acfiles = acfiles
        self.nodes = {n["id"]: n for n in scene["nodes"]}
        self.anims = scene["animations"]
        self.D = fg_to_model(datum)
        self.datum = datum
        self.livery = livery or {}
        self.materials = {}
        self.objects = {}           # node id -> bpy object (kept groups)
        self.info = []              # per kept node, for the assembly step
        self.names = set()
        self.extra_attributes = extra_attributes
        self.light_ids = light_ids or {}
        self.effects = self._effects_by_object()
        self.moves = [(re.compile(m["objects"]), mathutils.Vector(m["translate"])) for m in getattr(cfg, "RIGID_MOVES", [])]
        self.drop = [re.compile(p) for p in getattr(cfg, "DROP_OBJECTS", [])]
        self.report = {"part": part, "objects": 0, "polygons": 0, "dropped": [], "moved": [], "nodes": 0}

    # ---- selection -----------------------------------------------------------------------------
    def _effects_by_object(self):
        table = {}
        for e in self.scene["effects"]:
            for o in e["objects"]:
                table.setdefault(o, e["inherits"])
        return table

    def included_ac_nodes(self):
        spec = self.cfg.PARTS[self.part]
        inc = [re.compile(p) for p in spec["include"]]
        exc = [re.compile(p) for p in spec.get("exclude", [])]
        out = []

        def walk(n, inside):
            if n["kind"] == "model" and n.get("file"):
                if any(p.search(n["file"]) for p in inc):
                    inside = True
                elif any(p.search(n["file"]) for p in exc):
                    inside = False
                elif inside and not any(p.search(n["file"]) for p in inc):
                    # a sub-model of another kind (lights, particles) inside an included file
                    inside = False
            if n["kind"] == "ac" and inside and n.get("geometry"):
                if any(p.search(n["name"]) for p in self.drop):
                    self.report["dropped"].append(n["name"])
                else:
                    out.append(n["id"])
            for c in n["children"]:
                walk(self.nodes[c], inside)

        walk(self.scene["nodes"][0], False)
        return out

    # ---- frames ----------------------------------------------------------------------------------
    def move_of(self, name):
        for rx, t in self.moves:
            if rx.search(name):
                return t
        return None

    def ac_matrix(self, n):
        m = object_to_fg(n, self.acfiles[n["ac"]].objects[n["object"]])
        t = self.move_of(n["name"])
        if t is not None:
            m = mathutils.Matrix.Translation(t) @ m
        return self.D @ m

    def anim_frame(self, node_id, anim, owned_bounds):
        """World matrix (model space) of a kept group's node, and the FlightGear axis in model space."""
        t = anim["type"]
        D3 = self.D.to_3x3()
        move = self._group_move(node_id)
        center = anim.get("center")
        axis = anim.get("axis")
        if anim.get("axis_object"):
            axis, center = self._axis_from_object(anim["axis_object"], center, anim.get("axis_order", "x"),
                                                  anim.get("axis_swap", False))
        if t in ROTATING or t in ("locked-track", "locked-track-slave"):
            c = mathutils.Vector(center or (0.0, 0.0, 0.0))
            if move is not None:
                c = c + move
            origin = self.D @ c
            if t in ("locked-track", "locked-track-slave"):
                a = mathutils.Vector(anim.get("lock_axis") or axis or (0, 1, 0))
                x = (D3 @ a).normalized()
            else:
                x = (D3 @ mathutils.Vector(axis or (0.0, 1.0, 0.0))).normalized()
            up = mathutils.Vector((0, 0, 1)) if abs(x.z) < 0.95 else mathutils.Vector((0, -1, 0))
            return lib.frame_matrix(origin, x, up), (D3 @ mathutils.Vector(axis or (0, 1, 0))).normalized()
        lo, hi = owned_bounds
        origin = (lo + hi) * 0.5 if lo is not None else mathutils.Vector()
        world_axis = (D3 @ mathutils.Vector(axis)).normalized() if axis else None
        return mathutils.Matrix.Translation(origin), world_axis

    def _axis_from_object(self, name, center, order="x", swap=False):
        """FlightGear's axis and centre from a line object (`<axis><object-name>`): see `axis_line_ends`."""
        for n in self.scene["nodes"]:
            if n["kind"] == "ac" and n["name"] == name:
                obj = self.acfiles[n["ac"]].objects[n["object"]]
                m = object_to_fg(n, obj)
                v = obj.verts
                if len(v) >= 6:
                    start, end = axis_line_ends(obj, m, order, swap)
                    return list((end - start).normalized()), list((start + end) * 0.5)
        return [0.0, 1.0, 0.0], center

    def _group_move(self, node_id):
        """Rigid correction shared by every geometry object under a group (its pivot moves with them)."""
        names = [self.nodes[i]["name"] for i in self._descendant_ac(node_id)]
        moves = [self.move_of(nm) for nm in names]
        if names and all(m is not None for m in moves) and all((m - moves[0]).length < 1e-9 for m in moves):
            return moves[0]
        return None

    def _descendant_ac(self, node_id):
        out = []
        stack = [node_id]
        while stack:
            n = self.nodes[stack.pop()]
            if n["kind"] == "ac" and n.get("geometry") and n["id"] in self.included:
                out.append(n["id"])
            stack.extend(n["children"])
        return out

    # ---- materials -------------------------------------------------------------------------------
    def material_for(self, acfile, obj, surf):
        rel = os.path.relpath(acfile.path, self.cfg.FG_DIR)
        mat = acfile.materials[surf.mat] if surf.mat < len(acfile.materials) else acfile.materials[0]
        tex = ac3d.texture_path(acfile, obj)
        livery_key = None
        if tex is not None:
            base = os.path.basename(tex)
            for key, rule in self.livery.items():
                if base in rule["replaces"] and (not rule.get("objects") or obj.name in rule["objects"]):
                    tex = os.path.join(self.cfg.FG_DIR, rule["texture"])
                    livery_key = key
        effect = self.effects.get(obj.name)
        display = self.display_of(obj.name)
        key = (rel, mat.name, tex, surf.two_sided, effect, display)
        m = self.materials.get(key)
        if m is not None:
            return m
        name = mat.name if display is None else f"display_{display}"
        if tex and display is None:
            name += "|" + os.path.splitext(os.path.basename(tex))[0]
        if surf.two_sided:
            name += "|2s"
        base_name, k = name, 1
        while name in bpy.data.materials:
            k += 1
            name = f"{base_name}#{k}"
        m = bpy.data.materials.new(name)
        m.use_nodes = True
        b = m.node_tree.nodes.get("Principled BSDF")
        rgb = [max(0.0, min(1.0, c)) ** 2.2 for c in mat.rgb]
        b.inputs["Base Color"].default_value = (*rgb, 1.0)
        if tex and os.path.exists(tex):
            img = bpy.data.images.load(tex, check_existing=True)
            node = m.node_tree.nodes.new("ShaderNodeTexImage")
            node.image = img
            node.location = (-500, 250)
            if any(c < 0.999 for c in mat.rgb):
                mix = m.node_tree.nodes.new("ShaderNodeMix")
                mix.data_type = 'RGBA'
                mix.blend_type = 'MULTIPLY'
                mix.inputs["Factor"].default_value = 1.0
                m.node_tree.links.new(node.outputs["Color"], mix.inputs[6])
                mix.inputs[7].default_value = (*rgb, 1.0)
                m.node_tree.links.new(mix.outputs[2], b.inputs["Base Color"])
            else:
                m.node_tree.links.new(node.outputs["Color"], b.inputs["Base Color"])
        m.use_backface_culling = not surf.two_sided
        m["ac_material"] = mat.name
        m["ac_rgb"] = list(mat.rgb)
        m["ac_spec"] = list(mat.spec)
        m["ac_emis"] = list(mat.emis)
        m["ac_shi"] = mat.shi
        m["ac_trans"] = mat.trans
        m["fg_effect"] = effect or ""
        m["fg_texture"] = os.path.relpath(tex, self.cfg.FG_DIR) if tex else ""
        m["livery"] = livery_key or ""
        if display is not None:
            m["wingsim_display"] = display
        self.materials[key] = m
        return m

    def display_of(self, object_name):
        for rx, surface in getattr(self.cfg, "DISPLAY_OBJECTS", {}).items():
            if re.search(rx, object_name):
                return surface
        return None

    # ---- build -----------------------------------------------------------------------------------
    def unique(self, name):
        base, k = name, 1
        while name in self.names:
            k += 1
            name = f"{base}_{k}"
        self.names.add(name)
        return name

    def node_name(self, node, anim):
        t = anim["type"]
        label = anim.get("name") or (anim["objects"][0] if anim["objects"] else node["name"]) or "group"
        first = anim["objects"][0] if anim["objects"] else label
        for key in ((t, anim.get("name") or ""), (t, first)):
            if key in self.cfg.NAME_MAP:
                return self.cfg.NAME_MAP[key]
        for rx, tt, template in getattr(self.cfg, "ENGINE_NAME_RULES", []):
            mm = re.match(rx, first)
            if mm and tt == t:
                return template.format(s=mm.group(1), n=mm.group(2) if mm.lastindex and mm.lastindex > 1 else "")
        return snake(label if t in ("group", "select") or anim.get("name") else first) + ("" if t in ("rotate", "group") else f"_{t.replace('-', '_')}")

    def build(self):
        self.included = set(self.included_ac_nodes())
        cfg = self.cfg
        # Kept groups: transform animations and visibility groups that hold included geometry.
        # Lamp selects become light IDs (fgconvert/cockpit.py), not node visibility.
        lamp_selects = set(self.light_ids.get("lamp_selects", []))
        keep = {}
        for n in self.scene["nodes"]:
            if n["kind"] != "anim":
                continue
            a = self.anims[n["anim"]]
            if a["type"] in TRANSFORM or (a["type"] == "select" and n["anim"] not in lamp_selects):
                if self._descendant_ac(n["id"]):
                    keep[n["id"]] = a
        self.keep = keep

        def owner(node_id):
            p = self.nodes[node_id]["parent"]
            while p is not None:
                if p in keep:
                    return p
                p = self.nodes[p]["parent"]
            return None

        owned = {}
        displays = []          # (owner, display surface, ac node ids): each screen is its own named node
        by_display = {}
        for i in sorted(self.included):
            o = owner(i)
            d = self.display_of(self.nodes[i]["name"])
            if d is not None:
                by_display.setdefault((o, d), []).append(i)
                continue
            owned.setdefault(o, []).append(i)
        displays = [(o, d, ids) for (o, d), ids in by_display.items()]
        self.owner_of = owner

        # Static geometry, split by configuration.
        split = getattr(cfg, "STATIC_SPLIT", {}).get(self.part, {})
        split_rx = {k: [re.compile(p) for p in v] for k, v in split.items()}
        static_name = getattr(cfg, "STATIC_NAME", {}).get(self.part, self.part)
        groups = {}
        for i in owned.get(None, []):
            nm = self.nodes[i]["name"]
            target = static_name
            for k, rxs in split_rx.items():
                if any(r.search(nm) for r in rxs):
                    target = k
                    break
            groups.setdefault(target, []).append(i)
        root = lib.new_empty(self.unique(f"{self.part}_root"))
        self.root = root
        statics = {}
        for target, ids in groups.items():
            me = self._mesh(target, ids)
            if me is None:
                continue
            o = bpy.data.objects.new(self.unique(target), me)
            bpy.context.scene.collection.objects.link(o)
            lib.parent_keep_transform(o, root)
            statics[target] = o
            self.info.append({"node": o.name, "kind": "static", "objects": [self.nodes[i]["name"] for i in ids]})
        self.statics = statics
        # Faces of one static mesh that belong to another by position (e.g. the wing details of a single
        # "Static-Elements" object outboard of the fuselage must bend with the wing).
        for source, target, abs_x in getattr(cfg, "STATIC_FACE_MOVES", {}).get(self.part, []):
            if source in statics and target in statics:
                moved = move_faces(statics[source], statics[target], lambda c, t=abs_x: abs(c.x) > t)
                print(f"STAGE2 moved {moved} faces from {source} to {target} (|x| > {abs_x} m)")

        # Kept groups, parents first.
        order = []

        def depth(nid):
            d, p = 0, self.nodes[nid]["parent"]
            while p is not None:
                if p in keep:
                    d += 1
                p = self.nodes[p]["parent"]
            return d
        order = sorted(keep, key=lambda k: (depth(k), k))
        for nid in order:
            a = keep[nid]
            node = self.nodes[nid]
            ids = owned.get(nid, [])
            all_ids = self._descendant_ac(nid)
            lo, hi = self._bounds(all_ids)
            frame, fg_axis_model = self.anim_frame(nid, a, (lo, hi))
            name = self.unique(self.node_name(node, a))
            me = self._mesh(name, ids, frame.inverted()) if ids else None
            o = bpy.data.objects.new(name, me)
            bpy.context.scene.collection.objects.link(o)
            o.matrix_world = frame
            par = owner(nid)
            lib.parent_keep_transform(o, self.objects[par] if par is not None else root)
            self.objects[nid] = o
            rec = {"node": name, "kind": a["type"], "anim": node["anim"], "sign": 1,
                   "parent": self.objects[par].name if par is not None else None,
                   "objects": [self.nodes[i]["name"] for i in all_ids], "owned": [self.nodes[i]["name"] for i in ids],
                   "pivot": list(frame.translation)}
            if a["type"] in ("translate", "slider") and fg_axis_model is not None:
                rec["axis_model"] = list(fg_axis_model)
            if a["type"] == "locked-track":
                rec["track_axis_model"] = list((self.D.to_3x3() @ mathutils.Vector(a.get("track_axis") or (0, 0, 1))).normalized())
                # the elbow moves with this group, the target point with the target object
                moves = {"slave_center": self._group_move(nid), "target_center": self.move_of(a.get("target_name") or "")}
                for key in ("target_center", "slave_center"):
                    if a.get(key):
                        move = moves[key]
                        c = mathutils.Vector(a[key]) + (move if move is not None else mathutils.Vector())
                        rec[key + "_model"] = list(self.D @ c)
            if a["type"] == "locked-track-slave":
                rec["master"] = a["master"]
            self.info.append(rec)
        for own, surface, ids in displays:
            lo, hi = self._bounds(ids)
            frame = mathutils.Matrix.Translation((lo + hi) * 0.5)
            name = self.unique(f"display_{surface}")
            o = bpy.data.objects.new(name, self._mesh(name, ids, frame.inverted()))
            bpy.context.scene.collection.objects.link(o)
            o.matrix_world = frame
            lib.parent_keep_transform(o, self.objects[own] if own is not None else root)
            self.info.append({"node": name, "kind": "display", "surface": surface,
                              "objects": [self.nodes[i]["name"] for i in ids], "owned": [self.nodes[i]["name"] for i in ids],
                              "size_model": list(hi - lo), "center_model": list((lo + hi) * 0.5)})
        self._orient_positive()
        self.controls = self._controls()
        self.report["nodes"] = len(self.info)
        return root

    def interior_shell(self, patterns, name, albedo, roughness):
        """A dark inner surface of the skin (research 14 E1 phase 2): the objects matching `patterns` copied with their
        faces turned inward and one matt material. From outside, the far wall seen through a window is this shell, not
        the sky behind the airplane; the outer skin culls its own back faces, the shell culls its own from outside, so
        the two never fight. Window openings of the skin stay open."""
        import bmesh
        rx = [re.compile(p) for p in patterns]
        ids = [i for i, n in self.nodes.items() if n["kind"] == "ac" and n.get("geometry") and any(r.search(n["name"]) for r in rx)]
        counted = (self.report["objects"], self.report["polygons"])
        me = self._mesh(name, ids)
        self.report["objects"], self.report["polygons"] = counted
        if me is None:
            raise RuntimeError(f"interior shell: no geometry for {patterns}")
        bm = bmesh.new()
        bm.from_mesh(me)
        bmesh.ops.reverse_faces(bm, faces=bm.faces[:])
        bm.to_mesh(me)
        bm.free()
        me.materials.clear()
        me.materials.append(_interior_material(f"{name}_interior", albedo, roughness))
        for poly in me.polygons:
            poly.material_index = 0
        o = bpy.data.objects.new(self.unique(name), me)
        bpy.context.scene.collection.objects.link(o)
        lib.parent_keep_transform(o, self.root)
        self.info.append({"node": o.name, "kind": "static", "objects": [self.nodes[i]["name"] for i in ids]})
        print(f"STAGE3 interior shell {o.name}: {len(me.polygons)} faces from {len(ids)} objects")
        return o

    def _controls(self):
        """Pick volumes of the part's pick, knob and slider animations (research 14 E1 §3.2): an oriented box around
        the clicked objects, in the frame of the node that moves them (so it follows the switch), 3 mm larger than the
        geometry. Each record keeps the FlightGear animation for assemble.py, which writes cockpit.json."""
        out = []
        for idx, a in enumerate(self.anims):
            if a["type"] not in ("pick", "knob", "slider"):
                continue
            ids = []
            for g in a.get("groups", []):
                ids += self._descendant_ac(g)
            if not ids:
                continue
            # Geometry that lies apart (FlightGear lets one pick cover the captain's and the first officer's tillers, and
            # one object hold both glareshield ATC MSG lights) becomes one volume per cluster: a single box around both
            # would cover the pedestal or the glareshield between them.
            own = None
            for g in a.get("groups", []):
                if g in self.objects:
                    own = g          # a knob's or slider's own moving node
                    break
            if own is None:
                own = self.owner_of(ids[0])
            frame = self.objects[own].matrix_world if own is not None else mathutils.Matrix.Identity(4)
            inv = frame.inverted()
            rot = frame.to_3x3().normalized()
            for points in self._point_clusters(ids):
                local = [inv @ p for p in points]
                lo = mathutils.Vector((min(p.x for p in local), min(p.y for p in local), min(p.z for p in local)))
                hi = mathutils.Vector((max(p.x for p in local), max(p.y for p in local), max(p.z for p in local)))
                margin = 0.003
                out.append({"anim": idx, "type": a["type"], "objects": [self.nodes[i]["name"] for i in ids],
                            "node": self.objects[own].name if own is not None else None,
                            "center_model": list(frame @ ((lo + hi) * 0.5)),
                            "axes_model": [list(rot.col[0]), list(rot.col[1]), list(rot.col[2])],
                            "half": list((hi - lo) * 0.5 + mathutils.Vector((margin,) * 3))})
        return out

    def _point_clusters(self, ids, cell=0.12):
        """The objects' vertices (model space) grouped into connected clusters on a voxel grid (26-neighbourhood)."""
        points = []
        for i in ids:
            n = self.nodes[i]
            obj = self.acfiles[n["ac"]].objects[n["object"]]
            m = self.ac_matrix(n)
            v = obj.verts
            points += [m @ mathutils.Vector((v[k], v[k + 1], v[k + 2])) for k in range(0, len(v), 3)]
        cells = {}
        for p in points:
            cells.setdefault((math.floor(p.x / cell), math.floor(p.y / cell), math.floor(p.z / cell)), []).append(p)
        seen, clusters = set(), []
        for start in cells:
            if start in seen:
                continue
            stack, members = [start], []
            seen.add(start)
            while stack:
                c = stack.pop()
                members += cells[c]
                for dx in (-1, 0, 1):
                    for dy in (-1, 0, 1):
                        for dz in (-1, 0, 1):
                            nb = (c[0] + dx, c[1] + dy, c[2] + dz)
                            if nb in cells and nb not in seen:
                                seen.add(nb)
                                stack.append(nb)
            clusters.append(members)
        return clusters

    def _bounds_in(self, ids, inv):
        lo = mathutils.Vector((math.inf,) * 3)
        hi = mathutils.Vector((-math.inf,) * 3)
        for i in ids:
            n = self.nodes[i]
            obj = self.acfiles[n["ac"]].objects[n["object"]]
            m = inv @ self.ac_matrix(n)
            v = obj.verts
            for k in range(0, len(v), 3):
                p = m @ mathutils.Vector((v[k], v[k + 1], v[k + 2]))
                lo = mathutils.Vector(map(min, lo, p))
                hi = mathutils.Vector(map(max, hi, p))
        return lo, hi

    def _clusters(self, ids, gap=0.25):
        """Objects grouped by proximity: two objects whose model-space boxes are within `gap` metres join a cluster."""
        boxes = {i: self._bounds_in([i], mathutils.Matrix.Identity(4)) for i in ids}
        clusters = []
        for i in ids:
            lo, hi = boxes[i]
            joined = None
            for c in clusters:
                clo, chi = c["lo"], c["hi"]
                apart = max(max(clo[k] - hi[k], lo[k] - chi[k]) for k in range(3))
                if apart < gap:
                    joined = c
                    break
            if joined is None:
                clusters.append({"ids": [i], "lo": lo.copy(), "hi": hi.copy()})
            else:
                joined["ids"].append(i)
                joined["lo"] = mathutils.Vector(map(min, joined["lo"], lo))
                joined["hi"] = mathutils.Vector(map(max, joined["hi"], hi))
        return [c["ids"] for c in clusters]

    def _bounds(self, ids):
        lo = mathutils.Vector((math.inf,) * 3)
        hi = mathutils.Vector((-math.inf,) * 3)
        found = False
        for i in ids:
            n = self.nodes[i]
            obj = self.acfiles[n["ac"]].objects[n["object"]]
            m = self.ac_matrix(n)
            v = obj.verts
            for k in range(0, len(v), 3):
                p = m @ mathutils.Vector((v[k], v[k + 1], v[k + 2]))
                lo = mathutils.Vector(map(min, lo, p))
                hi = mathutils.Vector(map(max, hi, p))
                found = True
        return (lo, hi) if found else (None, None)

    def _mesh(self, name, ids, post=None):
        items = []
        for i in ids:
            n = self.nodes[i]
            acf = self.acfiles[n["ac"]]
            obj = acf.objects[n["object"]]
            m = self.ac_matrix(n)
            if post is not None:
                m = post @ m
            if self.move_of(n["name"]) is not None:
                self.report["moved"].append(n["name"])
            items.append((acf, obj, m, n["id"]))
            self.report["objects"] += 1
            self.report["polygons"] += len(obj.surfs)
        return ac3d.build_mesh(name, items, self.material_for, extra_attributes=self.extra_attributes)

    def _orient_positive(self):
        rules = [(re.compile(k), v) for k, v in getattr(self.cfg, "POSITIVE", {}).items()]
        by_name = {r["node"]: r for r in self.info}
        for nid, o in self.objects.items():
            positive = next((v for rx, v in rules if rx.search(o.name)), None)
            if positive is None or self.keep[nid]["type"] not in ROTATING:
                continue
            rec = by_name[o.name]
            # "label:motion" (e.g. "retract:forward") names the convention and gives the test motion separately.
            label, _, motion = positive.partition(":")
            rec["positive"] = label
            pts = lib.world_verts([c for c in [o] + list(o.children_recursive) if c.type == 'MESH'])
            if not pts:
                continue
            # Reference point: the trailing edge (aftmost tenth of the chord) for te_*, the leading edge for le_*,
            # else the centroid. A Fowler flap's FlightGear hinge often lies mid-chord, where the centroid is ambiguous.
            ys = [p.y for p in pts]
            lo_y, hi_y = min(ys), max(ys)
            if label.startswith("te_"):
                pts = [p for p in pts if p.y >= hi_y - 0.1 * (hi_y - lo_y)]
            elif label.startswith("le_"):
                pts = [p for p in pts if p.y <= lo_y + 0.1 * (hi_y - lo_y)]
            centroid = sum(pts, mathutils.Vector()) / len(pts)
            origin = o.matrix_world.translation
            x = o.matrix_world.to_3x3().col[0].normalized()
            want = mathutils.Vector(MOTION[motion or label])
            r = centroid - origin
            r -= x * r.dot(x)
            if x.cross(r).dot(want) < 0:
                flip_x(o)
                rec["sign"] = -1


def flip_x(o):
    """Turns an object's frame 180 deg about its local Z (local X and Y reversed), keeping its geometry and its
    children where they are."""
    kids = [(c, c.matrix_world.copy()) for c in o.children]
    world = o.matrix_world.copy()
    new = world @ mathutils.Matrix.Rotation(math.pi, 4, 'Z')
    if o.type == 'MESH':
        o.data.transform(new.inverted() @ world)
    o.matrix_world = new
    bpy.context.view_layer.update()
    for c, w in kids:
        c.matrix_parent_inverse = mathutils.Matrix.Identity(4)
        c.matrix_world = w


def move_faces(source, target, predicate):
    """Moves the faces of `source` whose world centre satisfies `predicate` into `target` (materials kept)."""
    import bmesh
    dup = source.copy()
    dup.data = source.data.copy()
    bpy.context.scene.collection.objects.link(dup)
    mw = source.matrix_world
    for obj, keep in ((source, False), (dup, True)):
        bm = bmesh.new()
        bm.from_mesh(obj.data)
        doomed = [f for f in bm.faces if predicate(mw @ f.calc_center_median()) != keep]
        bmesh.ops.delete(bm, geom=doomed, context='FACES')
        bm.to_mesh(obj.data)
        bm.free()
    count = len(dup.data.polygons)
    bpy.ops.object.select_all(action='DESELECT')
    target.select_set(True)
    dup.select_set(True)
    bpy.context.view_layer.objects.active = target
    bpy.ops.object.join()
    return count


def _interior_material(name, albedo, roughness):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    b = mat.node_tree.nodes.get("Principled BSDF")
    b.inputs["Base Color"].default_value = (albedo, albedo, albedo, 1.0)
    b.inputs["Roughness"].default_value = roughness
    b.inputs["Metallic"].default_value = 0.0
    mat.use_backface_culling = True
    mat["wingsim_role"] = "interior"
    mat["wingsim_alpha_mode"] = "OPAQUE"
    return mat


def split_by_side(obj, left_name, right_name):
    """Splits a mesh object into its +X (left wing) and -X (right wing) faces by face centre."""
    import bmesh
    objs = {}
    for side, name, keep_left in (("L", left_name, True), ("R", right_name, False)):
        dup = obj.copy()
        dup.data = obj.data.copy()
        bpy.context.scene.collection.objects.link(dup)
        bm = bmesh.new()
        bm.from_mesh(dup.data)
        mw = dup.matrix_world
        doomed = [f for f in bm.faces if ((mw @ f.calc_center_median()).x > 0) != keep_left]
        bmesh.ops.delete(bm, geom=doomed, context='FACES')
        bm.to_mesh(dup.data)
        bm.free()
        dup.name = name
        dup.data.name = name
        objs[side] = dup
    bpy.data.objects.remove(obj, do_unlink=True)
    return objs


def write_json(path, data):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=1)
