"""Stage 5: bake and synthesise the PBR textures of every atlas.

Usage: blender -b stage4.blend --python stage5_bake.py -- <texture dir> [atlas,atlas...]

Per atlas (all Cycles, headless; GPU when it works, else CPU):
  1. data bakes: world position, smooth world normal, role/part ids (float images, 16 px margin);
  2. numpy synthesis (detail_b737max): structure height field -> perturbed world normals, and
     weathering -> base-colour and roughness multipliers;
  3. Cycles converts the world normals to a tangent-space normal map (MikkTSpace of the UV map, the
     same tangents the glTF exporter writes);
  4. ambient occlusion with every part of the aircraft as occluder.
Outputs (<atlas>_basecolor.jpg, <atlas>_normal.png, <atlas>_orm.png with R = occlusion,
G = roughness / factor, B = 1) go to the texture dir. The .blend is not saved (the bake copy has its
vertices nudged apart, see bake.offset_along_normals).
"""
import os
import sys
import time

import bpy
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import detail_b737max as D  # noqa: E402
import surface_b737max as S  # noqa: E402
from common import bake, procedural as pr, scene as lib, uvs  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
out_dir = args[0]
only = set(args[1].split(",")) if len(args) > 1 else None
AO_SAMPLES = int(os.environ.get("WINGSIM_AO_SAMPLES", "128"))
AO_DISTANCE = 1.5       # m: contact occlusion scale (fairings, pylons, gear bays), not whole-body shadowing
# (the cabin atlas overrides it with a long distance: sky visibility through the windows)
EPS = {"fuselage": 0.0044, "wing": 0.0039, "engine": 0.0028, "gear": 0.003}
CHUNK = 1 << 20

t_start = time.time()
device = bake.setup()
print(f"STAGE5 Cycles device: {device}, AO samples {AO_SAMPLES}")

objects = sorted(lib.mesh_objects(), key=lambda o: o.name)
names = [None] + [o.name for o in objects]
for i, o in enumerate(objects, start=1):
    o.pass_index = i
geo = D.Geometry(objects)
# One joined world-space bake mesh per atlas holding exactly that atlas's faces; the originals leave
# the (never saved) bake scene.
bake_objs = {}
for atlas, index in S.ATLAS_INDEX.items():
    members = [o for o in objects if index in {a.value for a in o.data.attributes["wingsim_atlas"].data}]
    bake_objs[atlas] = bake.join_for_bake(members, f"bake_{atlas}")
    bake.keep_faces(bake_objs[atlas], "wingsim_atlas", index)
for o in objects:
    bpy.data.objects.remove(o, do_unlink=True)
print(f"STAGE5 bake meshes ready {time.time() - t_start:.0f}s")
role_rough = np.array([S.ROLES[r]["roughness"] / S.roughness_factor(r) for r in S.ROLES], dtype=np.float32)

orm_rough = {}
for atlas, spec in S.ATLASES.items():
    if only and atlas not in only:
        continue
    t0 = time.time()
    objs = [bake_objs[atlas]]
    size = spec["size"]
    if spec.get("maps") == ("orm",):  # occlusion-only atlas: nominal roughness, no colour/normal maps
        role = S.ROLES[spec["roles"][0]]
        orm_rough[atlas] = np.full((spec["orm"], spec["orm"]), role["roughness"] / S.roughness_factor(spec["roles"][0]),
                                   dtype=np.float32)
        continue
    imgs = {}
    for key, sock in (("pos", bake.position_socket), ("nrm", bake.normal_socket),
                      ("ids", bake.ids_socket("wingsim_role"))):
        imgs[key] = bake.new_image(f"{atlas}_{key}", size)
        bake.bake(objs, imgs[key], bake.emission_of(sock))
    pos, nrm, ids = (bake.pixels(imgs[k]) for k in ("pos", "nrm", "ids"))
    valid = pos[..., 3] > 0.5
    flat = np.flatnonzero(valid.ravel())
    P = pos[..., :3].reshape(-1, 3)[flat] * bake.POS_SCALE - bake.POS_OFFSET
    N = nrm[..., :3].reshape(-1, 3)[flat] * 2.0 - 1.0
    N /= np.linalg.norm(N, axis=1, keepdims=True) + 1e-12
    role = np.round(ids[..., 0].ravel()[flat] * 255).astype(np.int32)
    part = np.round(ids[..., 1].ravel()[flat] * 255).astype(np.int32)
    del pos, nrm, ids
    print(f"STAGE5 {atlas}: data bakes {time.time() - t0:.0f}s, {len(flat)} texels")

    n_out = np.empty_like(N)
    mult = np.empty((len(flat), 3), dtype=np.float32)
    rough = np.empty(len(flat), dtype=np.float32)
    hfn = D.HEIGHT.get(atlas)
    for a in range(0, len(flat), CHUNK):
        b = min(a + CHUNK, len(flat))
        p, n, r, pt = P[a:b], N[a:b], role[a:b], part[a:b]
        ctx = D.context(atlas, p, n, r, pt, names)
        if hfn is not None:
            h = hfn(p, ctx, geo)
            n_out[a:b] = pr.perturb_normals(lambda q: hfn(q, ctx, geo), p, n, EPS[atlas])
        else:
            h = np.zeros(b - a, dtype=np.float32)
            n_out[a:b] = n
        mult[a:b], rough[a:b] = D.weathering(atlas, p, n, r, pt, names, h, geo)
    print(f"STAGE5 {atlas}: synthesis {time.time() - t0:.0f}s")

    # World normals -> tangent space.
    wn = np.zeros((size * size, 4), dtype=np.float32)
    wn[:, 2] = 1.0
    wn[flat, :3] = n_out * 0.5 + 0.5
    wn[:, 3] = 1.0
    imgs["wn"] = bake.new_image(f"{atlas}_wn", size)
    bake.set_pixels(imgs["wn"], wn)
    del wn
    imgs["tan"] = bake.new_image(f"{atlas}_tan", size, color=(0.5, 0.5, 1.0, 1.0))
    bake.world_normal_to_tangent(objs, imgs["wn"], imgs["tan"])
    tan = bake.pixels(imgs["tan"])
    tan[-uvs.RESERVED_TEXELS:, -uvs.RESERVED_TEXELS:, :3] = (0.5, 0.5, 1.0)   # parked faces: flat
    kb = bake.save(tan, os.path.join(out_dir, f"{atlas}_normal.png"), 'PNG') / 1e6
    del tan

    base = np.ones((size * size, 3), dtype=np.float32)
    base[flat] = mult
    base = base.reshape(size, size, 3)
    base[-uvs.RESERVED_TEXELS:, -uvs.RESERVED_TEXELS:] = 1.0
    mb = bake.save(base, os.path.join(out_dir, f"{atlas}_basecolor.jpg"), 'JPEG',
                   srgb_encode=True) / 1e6
    del base

    g = np.full(size * size, 1.0 / S.ROUGHNESS_HEADROOM, dtype=np.float32)
    g[flat] = np.clip(rough * role_rough[role], 0.0, 1.0)
    k = size // spec["orm"]
    orm_rough[atlas] = g.reshape(spec["orm"], k, spec["orm"], k).mean(axis=(1, 3))
    for img in imgs.values():
        bpy.data.images.remove(img)
    print(f"STAGE5 {atlas}: normal {kb:.1f} MB, basecolor {mb:.1f} MB, {time.time() - t0:.0f}s")

# Ambient occlusion: every part occludes except glass and lenses (light reaches the flight deck
# through the windscreen); coincident duplicate skins are nudged apart first.
transparent = [S.ROLE_INDEX[r] for r, v in S.ROLES.items() if v.get("blend")]
for ob in bake_objs.values():
    bake.drop_faces(ob, "wingsim_role", transparent)
bake.offset_along_normals(list(bake_objs.values()), 0.002)
for atlas, spec in S.ATLASES.items():
    if atlas not in orm_rough:
        continue
    t0 = time.time()
    objs = [bake_objs[atlas]]
    ao_img = bake.new_image(f"{atlas}_ao", spec["orm"], color=(1.0, 1.0, 1.0, 1.0))
    long_range = "ao_distance" in spec   # sky visibility through windows: noisy, low frequency
    bake.ambient_occlusion(objs, ao_img, spec.get("ao_distance", AO_DISTANCE),
                           AO_SAMPLES * (4 if long_range else 1), margin=8)
    ao = bake.pixels(ao_img)[..., 0]
    if long_range:
        ao = pr.box_blur(ao, 3)
    bpy.data.images.remove(ao_img)
    orm = np.stack([ao, orm_rough[atlas], np.ones_like(ao)], axis=-1)
    r = max(1, uvs.RESERVED_TEXELS * spec["orm"] // spec["size"])
    orm[-r:, -r:] = (1.0, 1.0 / S.ROUGHNESS_HEADROOM, 1.0)
    mb = bake.save(orm, os.path.join(out_dir, f"{atlas}_orm.png"), 'PNG') / 1e6
    print(f"STAGE5 {atlas}: AO + ORM {mb:.1f} MB, {time.time() - t0:.0f}s (mean AO {ao.mean():.2f})")
print(f"STAGE5 done in {time.time() - t_start:.0f}s")
