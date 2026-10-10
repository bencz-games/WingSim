"""Checks that a re-exported GLB keeps the animation contract of a reference GLB: the same nodes
(names, parents, rest transforms), the same skin (joint names, inverse bind matrices) and the same
geometry bounds per mesh node. Materials, textures, UVs and vertex splits may differ.

Plain Python (no Blender):  python3 glb_compare.py <reference.glb> <new.glb>
Exit status 0 when compatible; prints a summary of the new file's materials/textures/attributes.
"""
import json
import struct
import sys

import numpy as np

TOL = 1e-4


def load(path):
    data = open(path, "rb").read()
    magic, _, _ = struct.unpack("<III", data[:12])
    assert magic == 0x46546C67, "not a GLB"
    off, js, binary = 12, None, b""
    while off < len(data):
        length, kind = struct.unpack("<II", data[off:off + 8])
        chunk = data[off + 8:off + 8 + length]
        if kind == 0x4E4F534A:
            js = json.loads(chunk)
        elif kind == 0x004E4942:
            binary = chunk
        off += 8 + length
    return js, binary


def accessor(js, binary, index):
    a = js["accessors"][index]
    view = js["bufferViews"][a["bufferView"]]
    comps = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}[a["type"]]
    dtype = {5126: np.float32, 5125: np.uint32, 5123: np.uint16, 5121: np.uint8}[a["componentType"]]
    start = view.get("byteOffset", 0) + a.get("byteOffset", 0)
    stride = view.get("byteStride")
    itemsize = np.dtype(dtype).itemsize * comps
    if stride and stride != itemsize:
        raw = np.frombuffer(binary, np.uint8, a["count"] * stride, start).reshape(a["count"], stride)
        return raw[:, :itemsize].copy().view(dtype).reshape(a["count"], comps)
    return np.frombuffer(binary, dtype, a["count"] * comps, start).reshape(a["count"], comps)


def contract(path):
    js, binary = load(path)
    nodes = js["nodes"]
    parent = {}
    for i, n in enumerate(nodes):
        for c in n.get("children", []):
            parent[c] = i
    info = {}
    for i, n in enumerate(nodes):
        name = n.get("name", f"node{i}")
        trs = (tuple(np.round(n.get("translation", [0, 0, 0]), 5)), tuple(np.round(n.get("rotation", [0, 0, 0, 1]), 5)),
               tuple(np.round(n.get("scale", [1, 1, 1]), 5)), tuple(np.round(n.get("matrix", []), 5)))
        bounds = None
        if "mesh" in n:
            mn, mx = np.full(3, np.inf), np.full(3, -np.inf)
            for p in js["meshes"][n["mesh"]]["primitives"]:
                pos = accessor(js, binary, p["attributes"]["POSITION"])
                mn, mx = np.minimum(mn, pos.min(0)), np.maximum(mx, pos.max(0))
            bounds = (mn, mx)
        info[name] = dict(parent=nodes[parent[i]].get("name") if i in parent else None, trs=trs, bounds=bounds,
                          skin=n.get("skin") is not None)
    skins = []
    for s in js.get("skins", []):
        joints = [nodes[j].get("name") for j in s["joints"]]
        ibm = accessor(js, binary, s["inverseBindMatrices"]) if "inverseBindMatrices" in s else None
        skins.append((joints, ibm))
    return js, info, skins


def main(ref_path, new_path):
    _, ref, ref_skins = contract(ref_path)
    js, new, new_skins = contract(new_path)
    problems = []
    if set(ref) != set(new):
        problems.append(f"node sets differ: missing {sorted(set(ref) - set(new))}, extra {sorted(set(new) - set(ref))}")
    for name in sorted(set(ref) & set(new)):
        a, b = ref[name], new[name]
        if a["parent"] != b["parent"]:
            problems.append(f"{name}: parent {a['parent']} -> {b['parent']}")
        for ta, tb in zip(a["trs"], b["trs"]):
            if len(ta) != len(tb) or (len(ta) and np.max(np.abs(np.subtract(ta, tb))) > TOL):
                problems.append(f"{name}: rest transform changed {a['trs']} -> {b['trs']}")
                break
        if a["skin"] != b["skin"]:
            problems.append(f"{name}: skinning changed")
        if (a["bounds"] is None) != (b["bounds"] is None):
            problems.append(f"{name}: mesh added/removed")
        elif a["bounds"] is not None:
            d = max(np.max(np.abs(a["bounds"][0] - b["bounds"][0])), np.max(np.abs(a["bounds"][1] - b["bounds"][1])))
            if d > TOL:
                problems.append(f"{name}: geometry bounds moved by {d:.5f} m")
    if len(ref_skins) != len(new_skins):
        problems.append("skin count differs")
    for (ja, ia), (jb, ib) in zip(ref_skins, new_skins):
        if ja != jb:
            problems.append(f"skin joints differ: {ja} vs {jb}")
        elif ia is not None and ib is not None and np.max(np.abs(ia - ib)) > TOL:
            problems.append("inverse bind matrices differ")

    attrs = sorted({k for m in js["meshes"] for p in m["primitives"] for k in p["attributes"]})
    print(f"nodes {len(new)} (reference {len(ref)}), skins {len(new_skins)} joints "
          f"{[len(j) for j, _ in new_skins]}, materials {len(js.get('materials', []))}, "
          f"textures {len(js.get('textures', []))}, images {len(js.get('images', []))}")
    print("vertex attributes:", ", ".join(attrs))
    for img in js.get("images", []):
        view = js["bufferViews"][img["bufferView"]]
        print(f"  image {img.get('name')}: {img.get('mimeType')} {view['byteLength'] / 1e6:.2f} MB")
    if problems:
        print("INCOMPATIBLE:")
        for p in problems:
            print("  " + p)
        return 1
    print("compatible: node names, hierarchy, rest transforms, skin and geometry bounds unchanged")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2]))
