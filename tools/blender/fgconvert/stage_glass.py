"""Window glass micro-structure of the FlightGear converter (research 14 E1 phase 2): a roughness map for the cockpit
glass, so the reflection of the sky and the sun's highlight break up where a real windshield is not clean.

The glass of a FlightGear model shares the fuselage atlas UVs, which cannot carry a per-window pattern. Each window
(a connected island of glass faces) gets a second UV set, a planar projection on its own plane normalised to the
window (u across, v up), placed in the left half of the map for the forward-facing windshields and in the right half
for the side windows. The map (procedural, deterministic) holds:

* the wiper arcs on the windshields: a band swept about a pivot below the window, with streaks along the stroke and
  the reversal edges dirtier [est: the A320 wipers pivot at the lower outboard corner of each windshield];
* a light grime over every window, denser towards the frame;
* clean glass elsewhere, roughness `base`.

Roughness only: the reflection's sharpness changes, its strength stays the dielectric Fresnel term of the shader.
The values are subtle by design (owner's reference: soft smears and streaks, never a frosted pane).
"""
import math

import bmesh
import bpy
import numpy as np


def roughness_map(size, base, wiper, grime, seed=7):
    """The map, RGBA float32 (glTF metallicRoughness: G roughness, B metallic 0), left half windshields, right half side
    windows."""
    rng = np.random.default_rng(seed)
    h = w = size
    v, u = np.mgrid[0:h, 0:w].astype(np.float32)
    u = (u + 0.5) / w
    v = 1.0 - (v + 0.5) / h                          # image rows top-down, v up

    def noise(scale, octaves=4):
        acc = np.zeros((h, w), np.float32)
        amp, total = 1.0, 0.0
        for o in range(octaves):
            n = max(2, int(scale * 2 ** o))
            g = rng.random((n + 1, n + 1)).astype(np.float32)
            x = u * n
            y = v * n
            x0 = np.clip(x.astype(int), 0, n - 1)
            y0 = np.clip(y.astype(int), 0, n - 1)
            fx, fy = x - x0, y - y0
            fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
            a = g[y0, x0] * (1 - fx) + g[y0, x0 + 1] * fx
            b = g[y0 + 1, x0] * (1 - fx) + g[y0 + 1, x0 + 1] * fx
            acc += amp * (a * (1 - fy) + b * fy)
            total += amp
            amp *= 0.5
        return acc / total

    rough = np.full((h, w), base, np.float32)
    left = u < 0.5
    lu = np.where(left, u * 2.0, (u - 0.5) * 2.0)     # window coordinates in each half
    # Grime: low-frequency, denser near the frame.
    edge = np.minimum(np.minimum(lu, 1 - lu), np.minimum(v, 1 - v))
    frame = np.clip(1.0 - edge / 0.12, 0, 1) ** 2
    rough += grime * (0.35 * noise(3) + 0.65 * frame * noise(6))
    # Wiper arcs (windshields): pivot below the lower outboard corner, sweep radius 0.55 .. 1.05 of the window.
    px, py = 0.85, -0.12
    r = np.sqrt((lu - px) ** 2 + (v - py) ** 2)
    ang = np.arctan2(v - py, lu - px)
    band = np.clip((r - 0.55) / 0.08, 0, 1) * np.clip((1.05 - r) / 0.08, 0, 1)
    streaks = 0.5 + 0.5 * np.sin(r * 180.0 + 4.0 * noise(8)) * noise(12)
    swept = (ang > math.radians(95)) & (ang < math.radians(170))
    reversal = np.exp(-((ang - math.radians(95)) / 0.05) ** 2) + np.exp(-((ang - math.radians(170)) / 0.05) ** 2)
    arcs = band * (0.55 * swept * streaks + 0.9 * reversal)
    rough += np.where(left, wiper * arcs, 0)
    rgba = np.zeros((h, w, 4), np.float32)
    rgba[..., 0] = 1.0
    rgba[..., 1] = np.clip(rough, 0, 1)
    rgba[..., 3] = 1.0
    return rgba[::-1].copy()                          # Blender images start at the bottom row


def apply(cfg):
    """Second UV set and roughness map on the glass of `cfg.GLASS_MAP["materials"]`. Returns the windows mapped."""
    spec = getattr(cfg, "GLASS_MAP", None)
    if not spec:
        return 0
    import re
    rx = re.compile(spec["materials"])
    mats = [m for m in bpy.data.materials if "ac_material" in m and rx.search(m["ac_material"]) and m.get("wingsim_role") == "glass"]
    if not mats:
        return 0
    size = spec.get("size", 512)
    img = bpy.data.images.new("glass_roughness", size, size, alpha=True, float_buffer=False)
    img.colorspace_settings.name = 'Non-Color'
    img.pixels.foreach_set(roughness_map(size, spec["base"], spec["wiper"], spec["grime"]).ravel())
    img.pack()
    for m in mats:
        nt = m.node_tree
        b = nt.nodes.get("Principled BSDF")
        uvmap = nt.nodes.new("ShaderNodeUVMap")
        uvmap.uv_map = "UV1"
        tex = nt.nodes.new("ShaderNodeTexImage")
        tex.image = img
        tex.interpolation = 'Linear'
        sep = nt.nodes.new("ShaderNodeSeparateColor")
        nt.links.new(uvmap.outputs["UV"], tex.inputs["Vector"])
        nt.links.new(tex.outputs["Color"], sep.inputs["Color"])
        nt.links.new(sep.outputs["Green"], b.inputs["Roughness"])
        nt.links.new(sep.outputs["Blue"], b.inputs["Metallic"])
    windows = 0
    for o in bpy.context.scene.objects:
        if o.type != 'MESH':
            continue
        slots = {i for i, m in enumerate(o.data.materials) if m in mats}
        if not slots:
            continue
        me = o.data
        if "UV1" not in me.uv_layers:
            me.uv_layers.new(name="UV1")
        bm = bmesh.new()
        bm.from_mesh(me)
        uv1 = bm.loops.layers.uv["UV1"]
        glass = {f for f in bm.faces if f.material_index in slots}
        mw = o.matrix_world
        rot = mw.to_3x3()
        seen = set()
        for f in glass:
            if f in seen:
                continue
            island, stack = [], [f]
            seen.add(f)
            while stack:
                g = stack.pop()
                island.append(g)
                for e in g.edges:
                    for h in e.link_faces:
                        if h in glass and h not in seen:
                            seen.add(h)
                            stack.append(h)
            n = sum(((rot @ g.normal) * g.calc_area() for g in island), start=island[0].normal * 0).normalized()
            up = np.array([0.0, 0.0, 1.0])
            nv = np.array(n)
            across = np.cross(up, nv)
            if np.linalg.norm(across) < 1e-6:
                across = np.array([1.0, 0.0, 0.0])
            across /= np.linalg.norm(across)
            vert = np.cross(nv, across)
            pts = {lp.vert: np.array(mw @ lp.vert.co) for g in island for lp in g.loops}
            us = {k: float(p @ across) for k, p in pts.items()}
            vs = {k: float(p @ vert) for k, p in pts.items()}
            u0, u1, v0, v1 = min(us.values()), max(us.values()), min(vs.values()), max(vs.values())
            # Blender model space: -Y forward. A windshield faces forward (normal -Y), a side window sideways (±X).
            front = -n.y > 0.6
            offset = 0.0 if front else 0.5
            right = sum(p[0] for p in pts.values()) < 0  # +X is the left wing
            for g in island:
                for lp in g.loops:
                    uu = (us[lp.vert] - u0) / max(u1 - u0, 1e-6)
                    if right:
                        uu = 1 - uu                   # mirrored: the wiper pivots outboard on both windshields
                    lp[uv1].uv = (offset + 0.5 * uu, (vs[lp.vert] - v0) / max(v1 - v0, 1e-6))
            windows += 1
        bm.to_mesh(me)
        bm.free()
    print(f"STAGE3 glass roughness map: {len(mats)} materials, {windows} windows")
    return windows
