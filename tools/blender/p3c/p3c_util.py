"""P-3C specific helpers (kept here so tools/blender/common stays untouched)."""
import bpy
import mathutils

from common import meshes, scene

V = mathutils.Vector


def remove_sloping_wires(min_length=6.0, max_radius=0.05, min_slope=0.1, end_radius=0.25, end_max_tris=80):
    """Deletes antenna wires: long, thin pieces whose axis climbs (fin-to-roof HF wires), and the small
    fittings at their ends. The source is a triangle soup in which many skin slivers are long and
    thin too, but those lie flat; requiring a slope keeps them. Returns the removed names."""
    removed, ends = [], []
    objs = scene.mesh_objects()
    for o in objs:
        mn, mx = scene.object_bounds(o)
        if (mx - mn).length < min_length:
            continue
        vs = [o.matrix_world @ v.co for v in o.data.vertices]
        length, radial = meshes.principal_extent(vs)
        area = sum(p.area for p in o.data.polygons)
        if length < min_length or (radial > max_radius and area / length > 0.03):
            continue  # a wire is thin (or, for several wires in one piece, has almost no area)
        a = min(vs, key=lambda p: p.y)
        b = max(vs, key=lambda p: p.y)
        d = (b - a).normalized()
        if abs(d.z) < min_slope or abs(d.x) > 0.2:
            continue
        ends += [a, b]
        removed.append(o.name)
    for o in objs:
        if o.name in removed or len(o.data.polygons) > end_max_tris:
            continue
        mn, mx = scene.object_bounds(o)
        c = (mn + mx) * 0.5
        if any((c - e).length < end_radius for e in ends) and (mx - mn).length < 2 * end_radius:
            removed.append(o.name)
    for n in removed:
        bpy.data.objects.remove(bpy.data.objects[n], do_unlink=True)
    return removed


def save_measurements(hubs, gear):
    """Stores the prop hubs (centre, forward axis, radius) and gear bounds on the scene for later stages."""
    sc = bpy.context.scene
    for n, (c, axis, r) in hubs.items():
        sc[f"p3c_hub_{n}"] = list(c)
        sc[f"p3c_axis_{n}"] = list(axis)
        sc[f"p3c_radius_{n}"] = r
    for name, (mn, mx) in gear.items():
        sc[f"p3c_gear_{name}"] = list(mn) + list(mx)


def hub(n):
    sc = bpy.context.scene
    return V(sc[f"p3c_hub_{n}"]), V(sc[f"p3c_axis_{n}"]), sc[f"p3c_radius_{n}"]


def tyres(objs=None):
    """Round tyre pieces (axle along X): [(centre, radius)], sorted by y then x."""
    out = []
    for o in scene.mesh_objects(objs):
        mn, mx = scene.object_bounds(o)
        s = mx - mn
        c = (mn + mx) * 0.5
        if c.z < -1.8 and s.z > 0.6 and abs(s.y - s.z) < 0.08 and s.x < 0.45 and len(o.data.polygons) >= 60:
            out.append((c, 0.5 * s.z))
    out.sort(key=lambda t: (round(t[0].y, 1), t[0].x))
    return out


def section_extent(y, max_abs_x=2.2):
    pts = scene.section_points(scene.mesh_objects(), 1, y)
    pts = [p for p in pts if abs(p.x) < max_abs_x and -2.2 < p.z < 2.2]
    return (max(p.x for p in pts) - min(p.x for p in pts), max(p.z for p in pts) - min(p.z for p in pts),
            min(p.z for p in pts), max(p.z for p in pts))


def dimension_report(C):
    """Published vs model dimensions (all in metres). Returns printable lines."""
    objs = scene.mesh_objects()
    verts = scene.world_verts(objs)
    mn = V((min(v.x for v in verts), min(v.y for v in verts), min(v.z for v in verts)))
    mx = V((max(v.x for v in verts), max(v.y for v in verts), max(v.z for v in verts)))
    wing = [v for v in verts if v.y < 20]
    span = max(v.x for v in wing) - min(v.x for v in wing)
    tail = [v for v in verts if v.y > 24 and v.z < 1.6]
    tail_span = max(v.x for v in tail) - min(v.x for v in tail)
    widths = [section_extent(y) for y in (4.0, 5.0, 6.0, 7.0, 8.0)]
    fus_w = max(w[0] for w in widths)
    heights = [section_extent(y, max_abs_x=0.3) for y in (10.0, 12.0, 16.0, 18.0)]
    fus_h = max(h[1] for h in heights)
    fus_top = max(h[3] for h in heights)
    ty = tyres()
    mains = [t for t in ty if t[0].y > 8]
    noses = [t for t in ty if t[0].y < 8]
    lines = []

    def row(name, pub, model):
        err = 100.0 * (model - pub) / pub if pub else 0.0
        lines.append(f"DIM {name:34s} published {pub:7.3f}  model {model:7.3f}  ({err:+5.1f} %)")

    row("length", C.OVERALL_LENGTH, mx.y - mn.y)
    row("wing span", C.WING_SPAN, span)
    row("height (tyre bottom to fin tip)", C.OVERALL_HEIGHT, mx.z - mn.z)
    row("fuselage max width", C.FUSELAGE_DIAMETER, fus_w)
    row("fuselage max height", C.FUSELAGE_DIAMETER, fus_h)
    row("horizontal tail span", 13.06, tail_span)
    for n in (1, 2, 3, 4):
        if f"p3c_hub_{n}" in bpy.context.scene:
            c, axis, r = hub(n)
            row(f"prop {n} diameter", C.PROP_DIAMETER, 2 * r)
            lines.append(f"DIM prop {n} hub (model) {tuple(round(v, 3) for v in c)} axis {tuple(round(v, 4) for v in axis)}")
    if "p3c_hub_3" in bpy.context.scene:
        c3, _, r3 = hub(3)
        c4, _, r4 = hub(4)
        w = section_extent(c3.y)[0]
        row("inboard prop axis |x|", C.INBOARD_PROP_Y, abs(c3.x))
        row("outboard prop axis |x|", C.OUTBOARD_PROP_Y, abs(c4.x))
        row("inboard prop tip to fuselage", 0.999, abs(c3.x) - r3 - w / 2)
        row("prop tip to prop tip", 0.224, abs(c4.x) - abs(c3.x) - r3 - r4)
        row("inboard prop ground clearance", 0.555, (c3.z - r3) - mn.z)
        row("outboard prop ground clearance", 0.927, (c4.z - r4) - mn.z)
    if len(mains) >= 2 and noses:
        lx = [t[0].x for t in mains if t[0].x > 0]
        rx = [t[0].x for t in mains if t[0].x < 0]
        track = sum(lx) / len(lx) - sum(rx) / len(rx)
        row("main gear track", C.GEAR_TRACK, track)
        main_y = sum(t[0].y for t in mains) / len(mains)
        nose_y = sum(t[0].y for t in noses) / len(noses)
        row("wheelbase", (621 - 265) * 0.0254, main_y - nose_y)
        row("main axle station", C.MAIN_AXLE_STATION, main_y)
        row("nose axle station", C.NOSE_AXLE_STATION, nose_y)
        main_z = sum(t[0].z for t in mains) / len(mains)
        nose_z = sum(t[0].z for t in noses) / len(noses)
        row("nose axle above main axle", C.NOSE_AXLE_ABOVE_MAIN, nose_z - main_z)
        row("main tyre radius (40x14)", 0.508, sum(t[1] for t in mains) / len(mains))
        row("nose tyre radius (28x7.7)", 0.356, sum(t[1] for t in noses) / len(noses))
        lines.append(f"DIM tyres {[(tuple(round(v, 3) for v in c), round(r, 3)) for c, r in ty]}")
    row("fuselage top above tyre bottom", 16.8 * 0.3048, fus_top - mn.z)
    lines.append(f"DIM bounds min {tuple(round(v, 3) for v in mn)} max {tuple(round(v, 3) for v in mx)}")
    return lines
