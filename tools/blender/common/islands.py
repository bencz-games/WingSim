"""Part selection on a model split into loose parts ("islands").

Every island is indexed with its bounds, centre, triangle count and source mesh (= source material for
Sketchfab exports merged by material). Parts are claimed in order with *regions* — simple convex
volumes measured on the normalised model — and joined into one object each. Whatever is left over
(panel decals, rivets, small fittings) is absorbed by the nearest claimed part.

Regions (all in model space, metres):
  Box(min, max)                       axis-aligned box
  Slab(quad, below, above)            prism around a planar quadrilateral (hinge line first: p0, p1 =
                                      inboard/outboard hinge, p2, p3 = outboard/inboard far edge),
                                      thickness `below`/`above` along the quad normal (normal has +z,
                                      or +x for vertical quads)
  Capsule(p0, p1, radius)             distance to a segment
  Halfspaces([(point, normal), ...])  convex volume
  All(r1, r2, ...), Any(...), Not(r)  combinations
Every region has `.mirror()` (x -> -x) so only one side needs to be measured.
"""
import mathutils
from mathutils.bvhtree import BVHTree

from . import scene

V = mathutils.Vector


# ----------------------------------------------------------------------------------------------
# Regions
# ----------------------------------------------------------------------------------------------
def _mx(p):
    return (-p[0], p[1], p[2])


class Region:
    def contains(self, p):
        raise NotImplementedError

    def mirror(self):
        raise NotImplementedError


class Box(Region):
    def __init__(self, mn, mx):
        self.mn, self.mx = V(mn), V(mx)

    def contains(self, p):
        return all(self.mn[i] <= p[i] <= self.mx[i] for i in range(3))

    def mirror(self):
        return Box((-self.mx.x, self.mn.y, self.mn.z), (-self.mn.x, self.mx.y, self.mx.z))


class Slab(Region):
    def __init__(self, quad, below=0.3, above=0.3):
        self.quad = [V(p) for p in quad]
        self.below, self.above = below, above
        p0, p1, p2, p3 = self.quad
        n = (p1 - p0).cross(p3 - p0)
        if n.length < 1e-9:
            n = (p2 - p1).cross(p0 - p1)
        n.normalize()
        if (abs(n.z) > 0.3 and n.z < 0) or (abs(n.z) <= 0.3 and n.x < 0):
            n = -n
        self.n = n

    def contains(self, p):
        p = V(p)
        d = (p - self.quad[0]).dot(self.n)
        if d < -self.below or d > self.above:
            return False
        q = p - self.n * d
        # Inside the (convex) quad: same side of every edge.
        sign = 0
        for k in range(4):
            a, b = self.quad[k], self.quad[(k + 1) % 4]
            s = (b - a).cross(q - a).dot(self.n)
            if abs(s) < 1e-12:
                continue
            if sign == 0:
                sign = 1 if s > 0 else -1
            elif (s > 0) != (sign > 0):
                return False
        return True

    def mirror(self):
        return Slab([_mx(p) for p in self.quad], self.below, self.above)

    @property
    def hinge(self):
        return self.quad[0], self.quad[1]


class Capsule(Region):
    def __init__(self, p0, p1, radius):
        self.p0, self.p1, self.r = V(p0), V(p1), radius

    def contains(self, p):
        p = V(p)
        d = self.p1 - self.p0
        t = max(0.0, min(1.0, (p - self.p0).dot(d) / d.length_squared))
        return (p - (self.p0 + d * t)).length <= self.r

    def mirror(self):
        return Capsule(_mx(self.p0), _mx(self.p1), self.r)


class Halfspaces(Region):
    def __init__(self, planes):
        self.planes = [(V(c), V(n)) for c, n in planes]

    def contains(self, p):
        p = V(p)
        return all((p - c).dot(n) >= 0 for c, n in self.planes)

    def mirror(self):
        return Halfspaces([(_mx(c), _mx(n)) for c, n in self.planes])


class All(Region):
    def __init__(self, *rs):
        self.rs = rs

    def contains(self, p):
        return all(r.contains(p) for r in self.rs)

    def mirror(self):
        return All(*[r.mirror() for r in self.rs])


class Any(Region):
    def __init__(self, *rs):
        self.rs = rs

    def contains(self, p):
        return any(r.contains(p) for r in self.rs)

    def mirror(self):
        return Any(*[r.mirror() for r in self.rs])


class Not(Region):
    def __init__(self, r):
        self.r = r

    def contains(self, p):
        return not self.r.contains(p)

    def mirror(self):
        return Not(self.r.mirror())


def mirror_name(name):
    """Right-hand part name -> left-hand name (`_R` -> `_L` as a suffix or infix)."""
    if name.endswith("_R"):
        return name[:-2] + "_L"
    return name.replace("_R_", "_L_").replace("_R", "_L", 1) if "_R" in name else name


# ----------------------------------------------------------------------------------------------
# Index
# ----------------------------------------------------------------------------------------------
class Info:
    __slots__ = ("obj", "mn", "mx", "tris", "src")

    def __init__(self, obj):
        self.obj = obj
        self.mn, self.mx = scene.object_bounds(obj)
        obj.data.calc_loop_triangles()
        self.tris = len(obj.data.loop_triangles)
        self.src = obj.get("src_mesh", "")

    @property
    def center(self):
        return (self.mn + self.mx) * 0.5

    @property
    def size(self):
        return self.mx - self.mn


class Index:
    def __init__(self, objs=None):
        self.infos = {o.name: Info(o) for o in scene.mesh_objects(objs)}
        self.assigned = {}   # island name -> part name
        self.parts = {}      # part name -> object
        self.log = []

    # -- queries ---------------------------------------------------------------------------------
    def free(self):
        return [n for n in self.infos if n not in self.assigned]

    def select(self, region, src=None, min_tris=0, max_size=None, min_size=None, test="center"):
        """Free islands whose centre lies in `region`; test="box" also requires every bounding-box
        corner inside, test="verts" every vertex (for long slanted pieces such as tubes)."""
        out = []
        for n, i in self.infos.items():
            if n in self.assigned or i.tris < min_tris:
                continue
            if src is not None and i.src not in src:
                continue
            if max_size is not None and max(i.size) > max_size:
                continue
            if min_size is not None and max(i.size) < min_size:
                continue
            ok = region.contains(i.center)
            if ok and test == "box":
                ok = all(region.contains((x, y, z)) for x in (i.mn.x, i.mx.x)
                         for y in (i.mn.y, i.mx.y) for z in (i.mn.z, i.mx.z))
            elif ok and test == "verts":
                mw = i.obj.matrix_world
                ok = all(region.contains(mw @ v.co) for v in i.obj.data.vertices)
            if ok:
                out.append(n)
        return out

    # -- claiming --------------------------------------------------------------------------------
    def claim(self, names, part):
        for n in names:
            if n in self.assigned:
                raise RuntimeError(f"{n} already assigned to {self.assigned[n]} (wanted {part})")
            self.assigned[n] = part

    def build(self, part, names, extra_objs=()):
        """Joins islands (and optional generated objects) into the part object named `part`."""
        if not names and not extra_objs:
            raise RuntimeError(f"part {part}: no geometry selected")
        self.claim(names, part)
        objs = [self.infos[n].obj for n in names] + list(extra_objs)
        if part in self.parts:
            objs = [self.parts[part]] + objs
        obj = scene.join(objs, part)
        self.parts[part] = obj
        for n in names:
            self.infos.pop(n, None)
        return obj

    def add(self, obj):
        """Indexes a new free island (e.g. a piece produced by a cut)."""
        self.infos[obj.name] = Info(obj)

    def refresh(self, names):
        for n in names:
            if n in self.infos:
                self.infos[n] = Info(self.infos[n].obj)

    # -- leftovers -------------------------------------------------------------------------------
    def absorb_leftovers(self, max_dist=0.25, fallback=None, only=None):
        """Gives every free island to the part whose surface is nearest to the island's centre
        (within `max_dist`). Islands farther than that go to `fallback(info) -> part name` (or stay
        free when it returns None). `only` restricts candidate parts."""
        cands = [(name, obj) for name, obj in self.parts.items() if only is None or name in only]
        trees = {}
        boxes = {}
        for name, obj in cands:
            verts = scene.world_verts([obj])
            polys = [list(p.vertices) for p in obj.data.polygons]
            trees[name] = BVHTree.FromPolygons(verts, polys)
            mn, mx = scene.object_bounds(obj)
            boxes[name] = (mn - V((max_dist,) * 3), mx + V((max_dist,) * 3))
        groups = {}
        for n in self.free():
            i = self.infos[n]
            c = i.center
            best, best_d = None, max_dist
            for name, (mn, mx) in boxes.items():
                if not all(mn[k] <= c[k] <= mx[k] for k in range(3)):
                    continue
                hit = trees[name].find_nearest(c, best_d)
                if hit[0] is not None and hit[3] < best_d:
                    best, best_d = name, hit[3]
            if best is None and fallback is not None:
                best = fallback(i)
            if best is not None:
                groups.setdefault(best, []).append(n)
        for part, names in groups.items():
            self.build(part, names)
        return {k: len(v) for k, v in groups.items()}
