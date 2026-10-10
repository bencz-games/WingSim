"""Lightmap-style UV atlases: every face of a group of objects gets its own, non-overlapping place in
one 0-1 square at a uniform texel density, so ambient occlusion, normal detail and grime can be baked
per texel.

Faces that are never seen (inward-facing "interior" duplicates of a SketchUp skin, the inside of
closed solids) can be excluded: they are parked as tiny, non-degenerate triangles in a reserved
corner of the atlas (`park_uv`), whose texels the bake stage fills with neutral values, so they take
no texture space, sample harmless values and still give MikkTSpace a valid tangent frame.
"""
import math

import bmesh
import bpy
from mathutils.bvhtree import BVHTree

UV_NAME = "lightmap"


def reset_uv_layers(obj):
    """Replaces every UV map by one empty lightmap layer (called once, before the atlases)."""
    me = obj.data
    while me.uv_layers:
        me.uv_layers.remove(me.uv_layers[0])
    layer = me.uv_layers.new(name=UV_NAME)
    layer.active = True
    layer.active_render = True


RESERVED_TEXELS = 8   # top-right corner kept free of islands for parked faces


def park_uv(resolution):
    """Centre of the reserved corner of an atlas of `resolution`² texels."""
    c = 1.0 - 0.5 * RESERVED_TEXELS / resolution
    return (c, c)


def enclosed_faces(objects, occluders, rays=32, offset=0.003, max_dist=500.0):
    """{object name: set of face indices} of faces that cannot be seen from outside: no ray of a
    hemisphere fan around the face normal escapes the aircraft. Catches the inner sheet of
    double-sided SketchUp skins on closed solids (tyres, struts, fairings) without touching faces
    seen through openings (inlets, nozzles, gear bays), where some rays get out."""
    verts, polys = [], []
    for o in occluders:
        base = len(verts)
        mw = o.matrix_world
        verts += [mw @ v.co for v in o.data.vertices]
        polys += [[base + i for i in p.vertices] for p in o.data.polygons]
    tree = BVHTree.FromPolygons(verts, polys)
    golden = math.pi * (3.0 - math.sqrt(5.0))
    fan = []
    for k in range(rays):  # cosine-weighted Fibonacci hemisphere, local z = normal
        r = math.sqrt((k + 0.5) / rays)
        fan.append((r * math.cos(golden * k), r * math.sin(golden * k), math.sqrt(max(0.0, 1.0 - r * r))))
    out = {}
    for o in objects:
        mw = o.matrix_world
        nm = mw.to_3x3().inverted().transposed()
        hidden = set()
        for p in o.data.polygons:
            n = (nm @ p.normal).normalized()
            if n.length < 0.5:
                continue
            t = n.orthogonal().normalized()
            b = n.cross(t)
            origin = mw @ p.center + n * offset
            for x, y, z in fan:
                if tree.ray_cast(origin, t * x + b * y + n * z, max_dist)[0] is None:
                    break
            else:
                hidden.add(p.index)
        out[o.name] = hidden
    return out


def _park(obj, faces, park, extent=2e-4):
    """Dominant-axis projection of each face, scaled to `extent` UV units and centred on `park`.
    A fixed extent (instead of a fixed scale) keeps even tiny faces well above float precision, so
    their MikkTSpace tangents stay valid."""
    me = obj.data
    uv = me.uv_layers[UV_NAME].data
    verts = me.vertices
    for p in faces:
        n = p.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        a, b = [i for i in range(3) if i != ax]
        pts = [verts[me.loops[li].vertex_index].co for li in p.loop_indices]
        ca = sum(c[a] for c in pts) / len(pts)
        cb = sum(c[b] for c in pts) / len(pts)
        span = max(max(abs(c[a] - ca), abs(c[b] - cb)) for c in pts) or 1.0
        k = 0.5 * extent / span
        for li, c in zip(p.loop_indices, pts):
            uv[li].uv = (park[0] + (c[a] - ca) * k, park[1] + (c[b] - cb) * k)


def _welded_proxy(obj, excluded, pos_tol=1e-5, normal_dot=0.3, chunk=None):
    """Copy of `obj` without its excluded faces and with coincident vertices welded, so that faces
    split only by a material boundary (SketchUp livery pieces) unwrap as one island. Vertices of
    an inward-facing duplicate skin are not welded to the outer skin (normals must agree).
    `chunk` (m): islands are additionally cut every `chunk` metres along world Y, so very long
    surfaces (a fuselage side) pack as several shorter pieces instead of one diagonal sliver.
    Each face keeps its source index in the int layer "src_face"."""
    me = obj.data.copy()
    proxy = bpy.data.objects.new(obj.name + "__uvproxy", me)
    bpy.context.scene.collection.objects.link(proxy)
    proxy.matrix_world = obj.matrix_world.copy()
    bm = bmesh.new()
    bm.from_mesh(me)
    src = bm.faces.layers.int.new("src_face")
    bm.faces.ensure_lookup_table()
    for f in bm.faces:
        f[src] = f.index
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.index in excluded], context='FACES')
    bm.normal_update()
    buckets = {}
    q = 1.0 / pos_tol
    for v in bm.verts:
        key = (round(v.co.x * q), round(v.co.y * q), round(v.co.z * q))
        buckets.setdefault(key, []).append(v)
    targetmap = {}
    for verts in buckets.values():
        reps = []
        for v in verts:
            for r in reps:
                if r.normal.dot(v.normal) > normal_dot:
                    targetmap[v] = r
                    break
            else:
                reps.append(v)
    bmesh.ops.weld_verts(bm, targetmap=targetmap)
    if chunk:
        mw = obj.matrix_world
        bin_of = lambda f: math.floor((mw @ f.calc_center_median()).y / chunk)
        cut = [e for e in bm.edges if len(e.link_faces) == 2 and bin_of(e.link_faces[0]) != bin_of(e.link_faces[1])]
        bmesh.ops.split_edges(bm, edges=cut)
    bm.to_mesh(me)
    bm.free()
    while me.uv_layers:
        me.uv_layers.remove(me.uv_layers[0])
    me.uv_layers.new(name=UV_NAME)
    return proxy


def _transfer_from_proxy(obj, proxy):
    """Copies the proxy's UVs back onto `obj`, loop by loop (matched on vertex position)."""
    me, pm = obj.data, proxy.data
    uv = me.uv_layers[UV_NAME].data
    puv = pm.uv_layers[UV_NAME].data
    src = pm.attributes["src_face"].data
    done = set()
    for pp in pm.polygons:
        fi = src[pp.index].value
        p = me.polygons[fi]
        pco = [(pm.vertices[pm.loops[li].vertex_index].co, li) for li in pp.loop_indices]
        for li in p.loop_indices:
            co = me.vertices[me.loops[li].vertex_index].co
            best = min(pco, key=lambda e: (e[0] - co).length_squared)
            uv[li].uv = puv[best[1]].uv
        done.add(fi)
    return done


def build_atlas(objects, include=None, hidden=None, angle_limit_deg=45.0, margin=0.0015, resolution=4096,
                chunk=None):
    """Unwraps the faces of `objects` that belong to this atlas (Smart UV Project on welded
    proxies), equalises texel density and packs every island into one 0-1 square.

    `include(obj, poly)`: the face belongs to this atlas (default: all). Several atlases may share
    one UV layer; their faces overlap in UV space but sample different images. `hidden(obj, poly)`:
    an included face that is never seen; it is parked in the reserved corner. `chunk` maps object
    names to an island length limit along Y (m). The UV layer must exist (`reset_uv_layers`).

    Returns (3D area packed in m², fraction of the unit square covered)."""
    objects = [o for o in objects if o.type == 'MESH']
    included, parked, proxies = {}, {}, {}
    for o in objects:
        if UV_NAME not in o.data.uv_layers:
            reset_uv_layers(o)
        included[o.name] = {p.index for p in o.data.polygons if include is None or include(o, p)}
        parked[o.name] = {i for i in included[o.name] if hidden is not None and hidden(o, o.data.polygons[i])}
        skip = {p.index for p in o.data.polygons} - (included[o.name] - parked[o.name])
        if len(skip) < len(o.data.polygons):
            proxies[o.name] = _welded_proxy(o, skip, chunk=(chunk or {}).get(o.name))

    ts = bpy.context.scene.tool_settings
    ts.use_uv_select_sync = True
    if bpy.context.object is not None and bpy.context.object.mode != 'OBJECT':
        bpy.ops.object.mode_set(mode='OBJECT')
    bpy.ops.object.select_all(action='DESELECT')
    for p in proxies.values():
        p.select_set(True)
    bpy.context.view_layer.objects.active = next(iter(proxies.values()))
    bpy.ops.object.mode_set(mode='EDIT')
    bpy.ops.mesh.select_all(action='SELECT')
    bpy.ops.uv.smart_project(angle_limit=math.radians(angle_limit_deg), island_margin=0.0, area_weight=0.0,
                             correct_aspect=True, scale_to_bounds=False)
    bpy.ops.uv.select_all(action='SELECT')
    bpy.ops.uv.average_islands_scale()
    bpy.ops.uv.pack_islands(udim_source='CLOSEST_UDIM', rotate=True, scale=True, margin_method='FRACTION',
                            margin=margin, shape_method='CONCAVE')
    bpy.ops.object.mode_set(mode='OBJECT')
    bpy.ops.object.select_all(action='DESELECT')

    park = park_uv(resolution)
    shrink = 1.0 - RESERVED_TEXELS / resolution
    area3 = area2 = 0.0
    for o in objects:
        done = set()
        if o.name in proxies:
            proxy = proxies[o.name]
            done = _transfer_from_proxy(o, proxy)
            pme = proxy.data
            bpy.data.objects.remove(proxy, do_unlink=True)
            bpy.data.meshes.remove(pme)
        me = o.data
        uv = me.uv_layers[UV_NAME].data
        for i in done:
            for li in me.polygons[i].loop_indices:
                uv[li].uv = uv[li].uv * shrink
        # parked: hidden faces, and faces lost in the weld (already degenerate in 3D)
        _park(o, [me.polygons[i] for i in included[o.name] - done], park)
        for i in done:
            p = me.polygons[i]
            area3 += p.area
            pts = [uv[k].uv for k in p.loop_indices]
            for k in range(1, len(pts) - 1):
                area2 += abs((pts[k] - pts[0]).cross(pts[k + 1] - pts[0])) * 0.5
    return area3, area2


def texel_size_cm(area3, area2, resolution):
    """Average texel edge length on the surface (cm) for an atlas of `resolution`² texels."""
    if area2 <= 0:
        return float('inf')
    return 100.0 * math.sqrt(area3 / (area2 * resolution * resolution))
