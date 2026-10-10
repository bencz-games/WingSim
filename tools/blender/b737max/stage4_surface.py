"""Stage 4: physical material roles per face and lightmap UV atlases.

Usage: blender -b stage3.blend --python stage4_surface.py -- <out.blend>

Every face gets a role from `surface_b737max.face_role` (glossy livery paint, Boeing grey, bare
aluminium leading edges, inlet lip, exhaust metal, chrome, rubber, glass, lenses...). Materials are
rebuilt per (atlas, role, colour): the livery stays in the material base colour factors, so the
textures only carry what varies across a surface (occlusion, roughness, grime, panel detail) and
every livery edge stays as crisp as the geometry. Geometry, node names, pivots and the wing rig are
not touched. The role index is stored in the face attribute `wingsim_role` for the bake stage.
"""
import collections
import os
import sys

import bpy
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import surface_b737max as S  # noqa: E402
from common import materials, meshes, scene as lib, uvs  # noqa: E402

out_blend = sys.argv[sys.argv.index("--") + 1]


def source_values(mat):
    b = materials.principled(mat)
    return tuple(b.inputs["Base Color"].default_value[:3]), b.inputs["Alpha"].default_value


_made = {}


def role_material(atlas, role, color, alpha, culled):
    spec = S.ROLES[role]
    textured = spec.get("textured", True)
    color = spec.get("color", color)
    alpha = alpha if spec.get("blend") else 1.0
    q = tuple(round(c / 0.01) * 0.01 for c in color)
    key = (atlas if textured else None, role, q, round(alpha, 2), culled)
    if key in _made:
        return _made[key]
    hexc = "".join(f"{min(255, int(round(c * 255))):02x}" for c in q)
    name = f"{role}_{hexc}" + (f"_a{int(round(alpha * 100))}" if alpha < 1.0 else "") + (f"@{atlas}" if textured else "")
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = materials.principled(m)
    b.inputs["Base Color"].default_value = (*color, 1.0)
    b.inputs["Metallic"].default_value = spec["metallic"]
    b.inputs["Roughness"].default_value = spec["roughness"]
    b.inputs["Alpha"].default_value = alpha
    if "emissive" in spec:
        b.inputs["Emission Color"].default_value = (*spec["emissive"], 1.0)
        b.inputs["Emission Strength"].default_value = 1.0
        m["wingsim_light"] = spec["light"]
    m.use_backface_culling = culled
    if alpha < 1.0:
        m.blend_method = 'BLEND'
        if hasattr(m, "surface_render_method"):
            m.surface_render_method = 'BLENDED'
    m["wingsim_role"] = role
    m["wingsim_family"] = role  # kept for tools that read the stage 3 family property
    if textured:
        m["wingsim_atlas"] = atlas
    _made[key] = m
    return m


# ----------------------------------------------------------------------------------------------
# 1. Roles and per-(atlas, role, colour) materials.
# ----------------------------------------------------------------------------------------------
role_area = collections.Counter()
objects = sorted(lib.mesh_objects(), key=lambda o: o.name)
fixed = {o.name: meshes.fix_flipped_custom_normals(o) for o in objects}
print("STAGE4 inside-out custom normals fixed: " + ", ".join(f"{k} {v}" for k, v in fixed.items() if v))
for o in objects:
    atlas = S.atlas_of(o.name)
    if atlas is None:
        raise RuntimeError(f"{o.name}: no atlas")
    o["wingsim_atlas"] = atlas
    me = o.data
    mw = o.matrix_world
    nm = mw.to_3x3().inverted().transposed()
    slots = [s.material for s in o.material_slots]
    new_slots, slot_of = [], {}
    roles = np.zeros(len(me.polygons), dtype=np.int32)
    atlases = np.zeros(len(me.polygons), dtype=np.int32)
    indices = np.zeros(len(me.polygons), dtype=np.int32)
    for p in me.polygons:
        src = slots[p.material_index]
        color, alpha = source_values(src)
        c = mw @ p.center
        n = (nm @ p.normal).normalized()
        ymax = max((mw @ me.vertices[v].co).y for v in p.vertices)
        role = S.face_role(o, src.name, src.get("wingsim_family", "paint"), c, n, ymax)
        f_atlas = S.face_atlas(atlas, role)
        m = role_material(f_atlas, role, color, alpha, src.use_backface_culling)
        if m.name not in slot_of:
            slot_of[m.name] = len(new_slots)
            new_slots.append(m)
        indices[p.index] = slot_of[m.name]
        roles[p.index] = S.ROLE_INDEX[role]
        atlases[p.index] = S.ATLAS_INDEX[f_atlas]
        role_area[role] += p.area
    me.materials.clear()
    for m in new_slots:
        me.materials.append(m)
    me.polygons.foreach_set("material_index", indices)
    attr = me.attributes.get("wingsim_role") or me.attributes.new("wingsim_role", 'INT', 'FACE')
    attr.data.foreach_set("value", roles)
    attr = me.attributes.get("wingsim_atlas") or me.attributes.new("wingsim_atlas", 'INT', 'FACE')
    attr.data.foreach_set("value", atlases)
    me.update()

for m in list(bpy.data.materials):
    if m.users == 0:
        bpy.data.materials.remove(m)
print(f"STAGE4 materials: {len(_made)}")
for role, a in sorted(role_area.items(), key=lambda kv: -kv[1]):
    print(f"STAGE4 role {role:20s} {a:8.2f} m2")

# ----------------------------------------------------------------------------------------------
# 2. Lightmap atlases (one UV layer; each face belongs to one atlas). Faces that are never seen get
#    no texture space: the inner sheet of double-sided closed solids (no ray escapes the aircraft).
#    The hull interior is the cabin atlas, which is all "enclosed" by construction.
# ----------------------------------------------------------------------------------------------
hidden = uvs.enclosed_faces(objects, objects)
face_atlas = {o.name: o.data.attributes["wingsim_atlas"].data for o in objects}
cabin = S.ATLAS_INDEX["cabin"]
hidden_area = sum(o.data.polygons[i].area for o in objects for i in hidden[o.name]
                  if face_atlas[o.name][i].value != cabin)
print(f"STAGE4 enclosed (never visible) faces outside the cabin: {hidden_area:.1f} m2")
for o in objects:
    uvs.reset_uv_layers(o)

for atlas, spec in S.ATLASES.items():
    index = S.ATLAS_INDEX[atlas]
    objs = [o for o in objects if any(a.value == index for a in face_atlas[o.name])]
    a3, a2 = uvs.build_atlas(
        objs, include=lambda o, p, index=index: face_atlas[o.name][p.index].value == index,
        hidden=None if "roles" in spec else (lambda o, p: p.index in hidden[o.name]),
        margin=6.0 / spec["size"], resolution=spec["size"], chunk=spec.get("chunk"))
    print(f"STAGE4 atlas {atlas:9s} {len(objs):3d} parts {a3:7.1f} m2  fill {a2:.2f}  "
          f"{uvs.texel_size_cm(a3, a2, spec['size']):.2f} cm/texel at {spec['size']}")

bpy.ops.wm.save_as_mainfile(filepath=out_blend, compress=True)
