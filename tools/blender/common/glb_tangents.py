"""Reports (and optionally repairs) malformed TANGENT accessors in a GLB: glTF requires unit-length
xyz and w = +-1. The Blender exporter emits zero tangents for faces whose UVs are degenerate and
writes rounded components (|xyz| off by up to ~1e-4), both rejected by strict loaders (SharpGLTF).

Plain Python:  python3 glb_tangents.py <file.glb> [--fix]
--fix renormalises every tangent to float precision and replaces zero/NaN ones by a unit vector
orthogonal to the vertex normal (w = 1); such faces have no texture detail, so any orthogonal
tangent is correct for them.
"""
import json
import struct
import sys

import numpy as np

sys.path.insert(0, __file__.rsplit("/", 1)[0])
from glb_compare import load  # noqa: E402


def check(path, fix=False):
    js, binary = load(path)
    binary = bytearray(binary)
    total_bad = 0
    for mesh in js["meshes"]:
        for prim in mesh["primitives"]:
            if "TANGENT" not in prim["attributes"]:
                continue
            ta = js["accessors"][prim["attributes"]["TANGENT"]]
            na = js["accessors"][prim["attributes"]["NORMAL"]]
            tv, nv = js["bufferViews"][ta["bufferView"]], js["bufferViews"][na["bufferView"]]
            t_off = tv.get("byteOffset", 0) + ta.get("byteOffset", 0)
            n_off = nv.get("byteOffset", 0) + na.get("byteOffset", 0)
            assert tv.get("byteStride", 16) == 16 and nv.get("byteStride", 12) == 12
            t = np.frombuffer(binary, np.float32, ta["count"] * 4, t_off).reshape(-1, 4).copy()
            n = np.frombuffer(binary, np.float32, na["count"] * 3, n_off).reshape(-1, 3)
            length = np.linalg.norm(t[:, :3], axis=1)
            bad = ~np.isfinite(t).all(axis=1) | (np.abs(length - 1) > 0.01) | (np.abs(np.abs(t[:, 3]) - 1) > 0.01)
            loose = np.abs(length - 1) > 1e-6
            if not bad.any() and not loose.any():
                continue
            total_bad += int(bad.sum())
            if fix:
                ok = ~bad
                t[ok, :3] /= length[ok, None]
                t[ok, 3] = np.sign(t[ok, 3])
                nn = n[bad]
                a = np.where(np.abs(nn[:, 0:1]) < 0.9, np.array([[1.0, 0, 0]]), np.array([[0, 1.0, 0]]))
                tt = a - nn * np.sum(a * nn, axis=1, keepdims=True)
                tt /= np.linalg.norm(tt, axis=1, keepdims=True)
                t[bad, :3] = tt
                t[bad, 3] = 1.0
                binary[t_off:t_off + t.nbytes] = t.astype(np.float32).tobytes()
                if "min" in ta:
                    ta["min"] = t.min(0).tolist()
                    ta["max"] = t.max(0).tolist()
    if fix:
        jbytes = json.dumps(js, separators=(",", ":")).encode()
        jbytes += b" " * (-len(jbytes) % 4)
        binary += b"\0" * (-len(binary) % 4)
        out = struct.pack("<III", 0x46546C67, 2, 12 + 8 + len(jbytes) + 8 + len(binary))
        out += struct.pack("<II", len(jbytes), 0x4E4F534A) + jbytes
        out += struct.pack("<II", len(binary), 0x004E4942) + bytes(binary)
        open(path, "wb").write(out)
    return total_bad



if __name__ == "__main__":
    n = check(sys.argv[1], fix="--fix" in sys.argv)
    print(f"malformed tangents: {n}" + (" (fixed)" if n and "--fix" in sys.argv else ""))
