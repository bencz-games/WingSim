"""Builds a material-override test scene for the model viewer (workstream R1).

Writes assets/test/pom-demo/work/ (git-ignored):
  scene.glb            a 24 m paved square and a 3 m block, UVs but no TANGENT (tangents are generated)
  tex/pavers_*.png     loose textures resolved by suffix: _albedo, _h, _n (OpenGL), _r, _ao
  materials.json       binds the 'pavers' material to tex/pavers with parallax occlusion mapping

View it with:
  dotnet run --project src/WingSim.Game -- --model assets/test/pom-demo/work/scene.glb --orbit 200,12,14

Requires numpy and Pillow. Run with `python3 -I tools/materials/make_pom_demo.py` from the repository root.
"""
import json
import os
import struct

import numpy as np
from PIL import Image

OUT = os.path.join("assets", "test", "pom-demo", "work")
SIZE = 512
TILES = 4  # pavers per texture side


def textures():
    y, x = np.mgrid[0:SIZE, 0:SIZE].astype(np.float32) / SIZE
    # Running-bond pavers: odd rows shifted by half a paver.
    row = np.floor(y * TILES)
    xs = x * TILES + 0.5 * (row % 2)
    fx, fy = xs % 1.0, (y * TILES) % 1.0
    edge = np.minimum(np.minimum(fx, 1 - fx), np.minimum(fy, 1 - fy))  # distance to the joint, paver units
    bevel = np.clip(edge / 0.08, 0, 1)
    rng = np.random.default_rng(7)
    noise = rng.random((SIZE, SIZE)).astype(np.float32)
    noise = (noise + np.roll(noise, 1, 0) + np.roll(noise, 1, 1) + np.roll(noise, 1, (0, 1))) / 4
    height = np.clip(np.sqrt(bevel) * 0.92 + noise * 0.08, 0, 1)

    # Normal map from the height field (OpenGL convention: +Y towards the top of the image = −row).
    strength = 6.0
    dhdx = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) * 0.5 * strength
    dhdrow = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) * 0.5 * strength
    n = np.stack([-dhdx, dhdrow, np.ones_like(height)], axis=-1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)

    paver_id = np.floor(xs) + 17 * row
    tint = 0.85 + 0.15 * np.sin(paver_id * 12.9898) ** 2
    albedo = np.stack([0.55 * tint, 0.42 * tint, 0.33 * tint], axis=-1)  # linear terracotta
    albedo = np.where(bevel[..., None] < 0.15, np.array([0.18, 0.17, 0.15]), albedo)  # mortar
    srgb = np.where(albedo <= 0.0031308, albedo * 12.92, 1.055 * np.power(albedo, 1 / 2.4) - 0.055)

    rough = np.where(bevel < 0.15, 0.95, 0.6 + 0.2 * noise)
    ao = 0.35 + 0.65 * np.clip(edge / 0.12, 0, 1) ** 0.5

    def save(name, data, mode="L"):
        img = Image.fromarray((np.clip(data, 0, 1) * 255 + 0.5).astype(np.uint8), mode)
        img.save(os.path.join(OUT, "tex", name))

    os.makedirs(os.path.join(OUT, "tex"), exist_ok=True)
    save("pavers_albedo.png", srgb, "RGB")
    save("pavers_h.png", height)
    save("pavers_n.png", n * 0.5 + 0.5, "RGB")
    save("pavers_r.png", rough)
    save("pavers_ao.png", ao)


def mesh():
    """Ground square (24 m, 6 UV repeats) and a 3 m block, glTF axes (Y up)."""
    pos, nrm, uv, idx = [], [], [], []

    def quad(p0, p1, p2, p3, normal, uv_scale):
        base = len(pos)
        pos.extend([p0, p1, p2, p3])
        nrm.extend([normal] * 4)
        uv.extend([(0, uv_scale), (uv_scale, uv_scale), (uv_scale, 0), (0, 0)])
        idx.extend([base, base + 1, base + 2, base, base + 2, base + 3])  # counter-clockwise from the normal side

    def block(s, y0, y1, uv_top, uv_side):
        """Box of half-width s from y0 to y1 (sides and top)."""
        sides = [
            ((-s, y0, s), (s, y0, s), (s, y1, s), (-s, y1, s), (0, 0, 1)),
            ((s, y0, -s), (-s, y0, -s), (-s, y1, -s), (s, y1, -s), (0, 0, -1)),
            ((s, y0, s), (s, y0, -s), (s, y1, -s), (s, y1, s), (1, 0, 0)),
            ((-s, y0, -s), (-s, y0, s), (-s, y1, s), (-s, y1, -s), (-1, 0, 0)),
        ]
        for p0, p1, p2, p3, normal in sides:
            quad(p0, p1, p2, p3, normal, uv_side)
        quad((-s, y1, s), (s, y1, s), (s, y1, -s), (-s, y1, -s), (0, 1, 0), uv_top)

    # A raised slab, not a ground-level sheet: the planar shadow lies on the ground plane and would
    # darken a surface lying on it.
    block(12.0, 0.0, 0.3, 6.0, 0.15)
    block(1.5, 0.3, 3.3, 0.75, 0.75)
    return (np.array(pos, np.float32), np.array(nrm, np.float32), np.array(uv, np.float32), np.array(idx, np.uint16))


def write_glb(path):
    pos, nrm, uv, idx = mesh()
    blobs, views, accessors = [], [], []

    def add(array, target, component, kind, minmax=False):
        data = array.tobytes()
        offset = sum(len(b) for b in blobs)
        blobs.append(data + b"\0" * ((4 - len(data) % 4) % 4))
        views.append({"buffer": 0, "byteOffset": offset, "byteLength": len(data), "target": target})
        acc = {"bufferView": len(views) - 1, "componentType": component, "count": len(array), "type": kind}
        if minmax:
            acc["min"] = array.min(axis=0).tolist()
            acc["max"] = array.max(axis=0).tolist()
        accessors.append(acc)
        return len(accessors) - 1

    a_pos = add(pos, 34962, 5126, "VEC3", True)
    a_nrm = add(nrm, 34962, 5126, "VEC3")
    a_uv = add(uv, 34962, 5126, "VEC2")
    a_idx = add(idx, 34963, 5123, "SCALAR")
    binary = b"".join(blobs)
    doc = {
        "asset": {"version": "2.0", "generator": "WingSim make_pom_demo.py"},
        "scene": 0,
        "scenes": [{"nodes": [0]}],
        "nodes": [{"name": "pavers", "mesh": 0}],
        "meshes": [{"name": "pavers", "primitives": [{
            "attributes": {"POSITION": a_pos, "NORMAL": a_nrm, "TEXCOORD_0": a_uv},
            "indices": a_idx, "material": 0}]}],
        "materials": [{"name": "pavers", "pbrMetallicRoughness": {"metallicFactor": 0.0, "roughnessFactor": 0.5}}],
        "buffers": [{"byteLength": len(binary)}],
        "bufferViews": views,
        "accessors": accessors,
    }
    js = json.dumps(doc).encode()
    js += b" " * ((4 - len(js) % 4) % 4)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, 12 + 8 + len(js) + 8 + len(binary)))
        f.write(struct.pack("<II", len(js), 0x4E4F534A) + js)
        f.write(struct.pack("<II", len(binary), 0x004E4942) + binary)


def main():
    os.makedirs(OUT, exist_ok=True)
    textures()
    write_glb(os.path.join(OUT, "scene.glb"))
    with open(os.path.join(OUT, "materials.json"), "w") as f:
        json.dump({"materials": {"pavers": {
            "textures": "tex/pavers",
            "parallax": {"scale": 0.04, "steps": 16},
        }}}, f, indent=2)
    print("wrote", OUT)


if __name__ == "__main__":
    main()
