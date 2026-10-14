"""AC3D (.ac) reader: WingSim's own importer (research 14 E1 decision 8), no external add-on.

AC3D is a plain-text format (https://www.inivis.com/ac3d/man/ac3dfileformat.html):

  AC3Db
  MATERIAL "name" rgb r g b amb r g b emis r g b spec r g b shi n trans t
  OBJECT world|poly|group|light
    name "..."  data N <N chars>  texture "file"  texrep u v  texoff u v
    rot 9 floats (row-major 3x3)  loc x y z  crease deg  url ...  hidden  locked  folded  subdiv n
    numvert N  (N lines x y z)
    numsurf N  SURF 0xFL  mat i  refs n  (n lines: vertex u v)
    kids N

An object's vertices are in its own frame; `rot` and `loc` place it in its parent's frame
(world = parent_world * [rot | loc]). AC3D is Y-up; FlightGear reads it as x aft, y right, z up with
(x_fg, y_fg, z_fg) = (x_ac, -z_ac, y_ac) (OSG's ac plugin), which `AC_TO_FG` encodes.

SURF flags: low nibble = type (0 polygon, 1 closed line, 2 line, 4 triangle strip in AC3D 'c'),
bit 0x10 = smooth shaded, bit 0x20 = two-sided. Lines carry no area and are skipped.

The parser is plain Python (`parse`), so `tools/blender/fgconvert/fg_xml.py` and tests can read a file
outside Blender; `build_objects` (inside Blender) turns parsed objects into meshes.
"""
import math
import os

# AC3D (Y-up) -> FlightGear model frame (x aft, y right, z up), row-major 3x3.
AC_TO_FG = ((1.0, 0.0, 0.0),
            (0.0, 0.0, -1.0),
            (0.0, 1.0, 0.0))


class Material:
    __slots__ = ("name", "rgb", "amb", "emis", "spec", "shi", "trans")

    def __init__(self, name, rgb, amb, emis, spec, shi, trans):
        self.name, self.rgb, self.amb, self.emis, self.spec, self.shi, self.trans = name, rgb, amb, emis, spec, shi, trans

    def to_dict(self):
        return {k: getattr(self, k) for k in self.__slots__}


class Surface:
    __slots__ = ("flags", "mat", "refs")

    def __init__(self, flags, mat, refs):
        self.flags, self.mat, self.refs = flags, mat, refs   # refs: list of (vertex index, u, v)

    @property
    def kind(self):
        return self.flags & 0x0F

    @property
    def smooth(self):
        return bool(self.flags & 0x10)

    @property
    def two_sided(self):
        return bool(self.flags & 0x20)


class AcObject:
    __slots__ = ("kind", "name", "data", "texture", "texrep", "texoff", "rot", "loc", "crease",
                 "verts", "surfs", "kids", "hidden", "index", "parent")

    def __init__(self, kind):
        self.kind = kind
        self.name = ""
        self.data = ""
        self.texture = None
        self.texrep = (1.0, 1.0)
        self.texoff = (0.0, 0.0)
        self.rot = None          # 3x3 row-major or None (identity)
        self.loc = (0.0, 0.0, 0.0)
        self.crease = None       # degrees, or None (AC3D default 61 deg)
        self.verts = []          # flat list of floats, 3 per vertex
        self.surfs = []
        self.kids = []
        self.hidden = False
        self.index = -1          # depth-first index in the file
        self.parent = None

    def walk(self):
        yield self
        for k in self.kids:
            yield from k.walk()

    @property
    def has_geometry(self):
        return bool(self.verts) and any(s.kind in (0, 4) and len(s.refs) >= 3 for s in self.surfs)


class AcFile:
    def __init__(self, path, materials, world):
        self.path = path
        self.materials = materials
        self.world = world
        self.objects = list(world.walk())

    def by_name(self):
        """Object name -> list of objects (names are not unique in AC3D files)."""
        table = {}
        for o in self.objects:
            table.setdefault(o.name, []).append(o)
        return table


def _unquote(s):
    s = s.strip()
    if len(s) >= 2 and s[0] == '"' and s[-1] == '"':
        return s[1:-1]
    return s


def parse(path):
    """Parses an AC3D file. Raises ValueError with the line number on malformed input."""
    with open(path, "r", encoding="latin-1") as f:
        text = f.read()
    lines = text.split("\n")
    n = len(lines)
    if not lines or not lines[0].startswith("AC3D"):
        raise ValueError(f"{path}: not an AC3D file")
    i = 1
    materials = []
    counter = [0]

    def read_object(i, kind, parent):
        obj = AcObject(kind)
        obj.parent = parent
        obj.index = counter[0]
        counter[0] += 1
        while i < n:
            line = lines[i].strip()
            i += 1
            if not line:
                continue
            key, _, rest = line.partition(" ")
            if key == "name":
                obj.name = _unquote(rest)
            elif key == "data":
                length = int(rest)
                # data may span lines; consume characters
                buf = []
                got = 0
                while got < length and i < n:
                    seg = lines[i]
                    i += 1
                    buf.append(seg)
                    got += len(seg) + 1
                obj.data = "\n".join(buf)[:length]
            elif key == "texture":
                obj.texture = _unquote(rest)
            elif key == "texrep":
                a = rest.split()
                obj.texrep = (float(a[0]), float(a[1]))
            elif key == "texoff":
                a = rest.split()
                obj.texoff = (float(a[0]), float(a[1]))
            elif key == "rot":
                a = [float(x) for x in rest.split()]
                obj.rot = ((a[0], a[1], a[2]), (a[3], a[4], a[5]), (a[6], a[7], a[8]))
            elif key == "loc":
                a = rest.split()
                obj.loc = (float(a[0]), float(a[1]), float(a[2]))
            elif key == "crease":
                obj.crease = float(rest)
            elif key in ("url", "subdiv", "locked", "folded"):
                pass
            elif key == "hidden":
                obj.hidden = True
            elif key == "numvert":
                count = int(rest)
                verts = obj.verts
                for k in range(count):
                    a = lines[i + k].split()
                    verts.append(float(a[0]))
                    verts.append(float(a[1]))
                    verts.append(float(a[2]))
                i += count
            elif key == "numsurf":
                count = int(rest)
                for _ in range(count):
                    flags, mat, refs = 0, 0, []
                    while i < n:
                        l2 = lines[i].strip()
                        i += 1
                        if not l2:
                            continue
                        k2, _, r2 = l2.partition(" ")
                        if k2 == "SURF":
                            flags = int(r2, 16) if r2.startswith("0x") else int(r2, 0)
                        elif k2 == "mat":
                            mat = int(r2)
                        elif k2 == "refs":
                            rc = int(r2)
                            for k in range(rc):
                                a = lines[i + k].split()
                                refs.append((int(a[0]), float(a[1]) if len(a) > 1 else 0.0,
                                             float(a[2]) if len(a) > 2 else 0.0))
                            i += rc
                            break
                        else:
                            raise ValueError(f"{path}:{i}: unexpected '{k2}' in a surface")
                    obj.surfs.append(Surface(flags, mat, refs))
            elif key == "kids":
                count = int(rest)
                for _ in range(count):
                    while i < n and not lines[i].strip():
                        i += 1
                    head = lines[i].strip().split()
                    if not head or head[0] != "OBJECT":
                        raise ValueError(f"{path}:{i + 1}: expected OBJECT, got '{lines[i].strip()}'")
                    i, kid = read_object(i + 1, head[1] if len(head) > 1 else "group", obj)
                    obj.kids.append(kid)
                return i, obj
            else:
                raise ValueError(f"{path}:{i}: unknown AC3D token '{key}'")
        return i, obj

    world = None
    while i < n:
        line = lines[i].strip()
        if line.startswith("MATERIAL"):
            parts = line.split()
            # MATERIAL "name" rgb r g b amb r g b emis r g b spec r g b shi s trans t
            name_end = line.index('"', line.index('"') + 1)
            name = line[line.index('"') + 1:name_end]
            toks = line[name_end + 1:].split()
            vals = {}
            k = 0
            while k < len(toks):
                key = toks[k]
                if key in ("rgb", "amb", "emis", "spec"):
                    vals[key] = (float(toks[k + 1]), float(toks[k + 2]), float(toks[k + 3]))
                    k += 4
                else:
                    vals[key] = float(toks[k + 1])
                    k += 2
            materials.append(Material(name, vals.get("rgb", (1, 1, 1)), vals.get("amb", (0.2,) * 3),
                                      vals.get("emis", (0, 0, 0)), vals.get("spec", (0, 0, 0)),
                                      vals.get("shi", 0.0), vals.get("trans", 0.0)))
            del parts
            i += 1
        elif line.startswith("OBJECT"):
            i, world = read_object(i + 1, line.split()[1], None)
            break
        else:
            i += 1
    if world is None:
        raise ValueError(f"{path}: no OBJECT")
    return AcFile(path, materials, world)


# ---- Transforms (plain Python, row-major 4x4 as tuples of rows) ---------------------------------

def mat4_identity():
    return [[1.0, 0, 0, 0], [0, 1.0, 0, 0], [0, 0, 1.0, 0], [0, 0, 0, 1.0]]


def mat4_mul(a, b):
    return [[sum(a[r][k] * b[k][c] for k in range(4)) for c in range(4)] for r in range(4)]


def object_local(obj):
    """4x4 (column-vector convention) of an object in its parent's frame: [rot | loc]."""
    m = mat4_identity()
    if obj.rot is not None:
        # AC3D writes the matrix row by row and applies it as v' = R v (column vectors).
        for r in range(3):
            for c in range(3):
                m[r][c] = obj.rot[r][c]
    m[0][3], m[1][3], m[2][3] = obj.loc
    return m


def object_world(obj):
    """Object frame -> AC file frame."""
    chain = []
    o = obj
    while o is not None:
        chain.append(o)
        o = o.parent
    m = mat4_identity()
    for o in reversed(chain):
        m = mat4_mul(m, object_local(o))
    return m


def ac_to_fg4():
    m = mat4_identity()
    for r in range(3):
        for c in range(3):
            m[r][c] = AC_TO_FG[r][c]
    return m


def transform_point(m, p):
    return (m[0][0] * p[0] + m[0][1] * p[1] + m[0][2] * p[2] + m[0][3],
            m[1][0] * p[0] + m[1][1] * p[1] + m[1][2] * p[2] + m[1][3],
            m[2][0] * p[0] + m[2][1] * p[1] + m[2][2] * p[2] + m[2][3])


def bounds(acfile, obj, frame=None):
    """Axis-aligned bounds of one object in `frame` (4x4, AC file frame -> target), default the FG frame."""
    m = mat4_mul(frame if frame is not None else ac_to_fg4(), object_world(obj))
    v = obj.verts
    if not v:
        return None
    lo = [math.inf] * 3
    hi = [-math.inf] * 3
    for k in range(0, len(v), 3):
        p = transform_point(m, (v[k], v[k + 1], v[k + 2]))
        for a in range(3):
            lo[a] = min(lo[a], p[a])
            hi[a] = max(hi[a], p[a])
    return lo, hi


# ---- Blender builder ------------------------------------------------------------------------------

def surface_polygons(obj):
    """(surface, refs) for every polygon of an object: triangle strips split, degenerate polygons and
    repeated consecutive vertices dropped, line surfaces skipped."""
    for s in obj.surfs:
        if s.kind not in (0, 4) or len(s.refs) < 3:
            continue
        if s.kind == 4:
            refs = s.refs
            polys = [(refs[k], refs[k + 1], refs[k + 2]) if k % 2 == 0 else (refs[k + 1], refs[k], refs[k + 2])
                     for k in range(len(refs) - 2)]
        else:
            polys = [s.refs]
        for refs in polys:
            clean = []
            for r in refs:
                if not clean or clean[-1][0] != r[0]:
                    clean.append(r)
            if len(clean) > 1 and clean[0][0] == clean[-1][0]:
                clean.pop()
            if len(clean) < 3 or len(set(r[0] for r in clean)) != len(clean):
                continue
            yield s, clean


def build_mesh(mesh_name, items, material_for, crease_default=61.0, extra_attributes=None):
    """Builds one Blender mesh from several AC objects. `items` = [(acfile, obj, frame, tag)], `frame` a
    4x4 (column vectors, nested lists or mathutils) taking the object's vertices to Blender model space.
    `material_for(acfile, obj, surface)` returns a bpy material (cached by the caller). Polygons stay
    n-gons (the glTF exporter triangulates); the AC3D smooth flag and crease angle become sharp edges
    (edges between faces of different objects never smooth together, as in FlightGear).
    `extra_attributes` = {name: f(tag) -> float}: per-vertex float attributes (e.g. `_LIGHTID`), constant per
    source object. Returns the mesh or None when nothing has area."""
    import bpy
    import mathutils

    coords, faces, uvs, mats, smooth, owners = [], [], [], [], [], []
    material_slots, slot_index = [], {}
    sharp_edges = []
    attrs = {k: [] for k in (extra_attributes or {})}
    for acfile, obj, frame, tag in items:
        polys = list(surface_polygons(obj))
        if not polys:
            continue
        v = obj.verts
        base = len(coords)
        m = mathutils.Matrix(frame)
        flip = m.to_3x3().determinant() < 0
        used = sorted({r[0] for _, refs in polys for r in refs})
        remap = {}
        for k in used:
            remap[k] = len(coords)
            coords.append(tuple(m @ mathutils.Vector((v[3 * k], v[3 * k + 1], v[3 * k + 2]))))
            for name, f in (extra_attributes or {}).items():
                attrs[name].append(f(tag))
        del base
        ru, rv = obj.texrep
        ou, ov = obj.texoff
        for s, refs in polys:
            mat = material_for(acfile, obj, s)
            key = mat.name if mat is not None else None
            if key not in slot_index:
                slot_index[key] = len(material_slots)
                material_slots.append(mat)
            if flip:
                refs = list(reversed(refs))
            faces.append([remap[r[0]] for r in refs])
            uvs.append([(r[1] * ru + ou, r[2] * rv + ov) for r in refs])
            mats.append(slot_index[key])
            smooth.append(s.smooth)
            owners.append(obj.crease if obj.crease is not None else crease_default)
    if not faces:
        return None

    me = bpy.data.meshes.new(mesh_name)
    me.from_pydata(coords, [], faces)
    for mat in material_slots:
        me.materials.append(mat)
    uv_layer = me.uv_layers.new(name="UVMap")
    if len(me.polygons) == len(faces):
        flat = [c for f in uvs for uv in f for c in uv]
        uv_layer.data.foreach_set("uv", flat)
        me.polygons.foreach_set("material_index", mats)
        me.polygons.foreach_set("use_smooth", smooth)
    else:
        raise RuntimeError(f"{mesh_name}: Blender kept {len(me.polygons)} of {len(faces)} polygons")
    for name, values in attrs.items():
        a = me.attributes.new(name=name, type='FLOAT', domain='POINT')
        a.data.foreach_set("value", values)
    if any(smooth):
        # One crease angle per mesh: the most common one among its objects (AC3D default 61 deg).
        crease = max(set(owners), key=owners.count)
        try:
            me.set_sharp_from_angle(angle=math.radians(min(max(crease, 0.0), 180.0)))
        except (AttributeError, TypeError):
            pass
    me.validate(clean_customdata=False)
    me.update()
    del sharp_edges
    return me


def texture_path(acfile, obj):
    """Absolute path of the object's texture (relative to the .ac file), or None."""
    if not obj.texture:
        return None
    return os.path.normpath(os.path.join(os.path.dirname(acfile.path), obj.texture))
