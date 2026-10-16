"""Compares the shaders of two builds of the same effects (MonoGame .xnb with an MGFX 11 or 12 effect inside).

    python3 -I mgfx_compare.py DIR_A DIR_B
For every Shaders/*.xnb in both: the shader count, and for each shader its stage, entry point, ShaderCode (the
runtime's binding header + SPIR-V) byte for byte, samplers, constant buffers, attributes and (MGFX 12) storage, thread
group and requirements; the parameters; the techniques and passes with
their shader indices. Prints the differences and a summary.
"""
import os
import struct
import sys


class Reader:
    def __init__(self, data, pos):
        self.d = data
        self.p = pos

    def u8(self):
        v = self.d[self.p]
        self.p += 1
        return v

    def i16(self):
        v = struct.unpack_from("<h", self.d, self.p)[0]
        self.p += 2
        return v

    def u16(self):
        v = struct.unpack_from("<H", self.d, self.p)[0]
        self.p += 2
        return v

    def i32(self):
        v = struct.unpack_from("<i", self.d, self.p)[0]
        self.p += 4
        return v

    def u32(self):
        v = struct.unpack_from("<I", self.d, self.p)[0]
        self.p += 4
        return v

    def f32(self):
        v = struct.unpack_from("<f", self.d, self.p)[0]
        self.p += 4
        return v

    def bytes(self, n):
        v = self.d[self.p:self.p + n]
        self.p += n
        return v

    def string(self):
        n = 0
        shift = 0
        while True:
            b = self.u8()
            n |= (b & 0x7F) << shift
            shift += 7
            if not b & 0x80:
                break
        return self.bytes(n).decode("utf-8")


def annotations(r):
    count = r.i32()
    assert count == 0, "annotations are not written by MonoGame"


def parameters(r, out, depth=0):
    count = r.i32()
    for _ in range(count):
        cls = r.u8()
        typ = r.u8()
        name = r.string()
        semantic = r.string()
        annotations(r)
        rows = r.u8()
        cols = r.u8()
        n_el = parameters(r, [], depth + 1)
        n_mem = parameters(r, [], depth + 1)
        if n_el == 0 and n_mem == 0 and typ in (1, 2, 3):
            r.bytes(4 * rows * cols)
        out.append((cls, typ, name, semantic, rows, cols))
    return count


def parse(data):
    start = data.index(b"MGFX")
    r = Reader(data, start + 4)
    version = r.u8()
    profile = r.u8()
    r.i32()  # effect key
    cbs = []
    for _ in range(r.i32()):
        name = r.string()
        size = r.i16()
        params = [(r.i32(), r.u16()) for _ in range(r.i32())]
        cbs.append((name, size, params))
    shaders = []
    for _ in range(r.i32()):
        if version >= 12:
            stage = r.u8()
        else:
            stage = 0 if r.u8() else 1
        source = r.string()
        entry = r.string()
        code = r.bytes(r.i32())
        samplers = []
        for _ in range(r.u8()):
            st, ts, ss = r.u8(), r.u8(), r.u8()
            state = None
            if r.u8():
                state = (r.u8(), r.u8(), r.u8(), r.bytes(4), r.u8(), r.i32(), r.i32(), r.f32())
            samplers.append((st, ts, ss, state, r.string(), r.u8()))
        cbufs = [r.u8() for _ in range(r.u8())]
        attrs = [(r.string(), r.u8(), r.u8(), r.i16()) for _ in range(r.u8())]
        storage = []
        groups = (0, 0, 0)
        requirements = 0
        if version >= 12:
            for _ in range(r.u8()):
                storage.append((r.u8(), r.u8(), r.i32(), r.i32(), r.string(), r.i32()))
            groups = (r.i32(), r.i32(), r.i32())
            requirements = r.u32()
        shaders.append(dict(stage=stage, source=source, entry=entry, code=code, samplers=samplers, cbufs=cbufs,
                            attrs=attrs, storage=storage, groups=groups, requirements=requirements))
    params = []
    parameters(r, params)
    techniques = []
    for _ in range(r.i32()):
        tname = r.string()
        annotations(r)
        passes = []
        for _ in range(r.i32()):
            pname = r.string()
            annotations(r)
            vs = r.i32()
            ps = r.i32()
            cs = r.i32() if version >= 12 else -1
            blend = r.bytes(23) if r.u8() else None
            depth = r.bytes(27) if r.u8() else None
            raster = r.bytes(12) if r.u8() else None
            passes.append((pname, vs, ps, cs, blend, depth, raster))
        techniques.append((tname, passes))
    assert r.bytes(4) == b"MGFX", "tail"
    return dict(version=version, profile=profile, cbs=cbs, shaders=shaders, params=params, techniques=techniques)


def main(a_dir, b_dir):
    names = sorted(n for n in os.listdir(a_dir) if n.endswith(".xnb") and os.path.exists(os.path.join(b_dir, n)))
    total_shaders = 0
    differences = 0
    for name in names:
        a = parse(open(os.path.join(a_dir, name), "rb").read())
        b = parse(open(os.path.join(b_dir, name), "rb").read())
        problems = []
        if len(a["shaders"]) != len(b["shaders"]):
            problems.append(f"shader count {len(a['shaders'])} vs {len(b['shaders'])}")
        else:
            for i, (sa, sb) in enumerate(zip(a["shaders"], b["shaders"])):
                for key in ("stage", "entry", "code", "samplers", "cbufs", "attrs", "storage", "groups", "requirements"):
                    if sa[key] != sb[key]:
                        problems.append(f"shader {i} ({sa['entry']}): {key} differs")
                total_shaders += 1
        if a["cbs"] != b["cbs"]:
            problems.append("constant buffers differ")
        if a["params"] != b["params"]:
            problems.append("parameters differ")
        ta = [(t, [(p[0], p[1], p[2], p[3], p[4], p[5], p[6]) for p in ps]) for t, ps in a["techniques"]]
        tb = [(t, [(p[0], p[1], p[2], p[3], p[4], p[5], p[6]) for p in ps]) for t, ps in b["techniques"]]
        if ta != tb:
            problems.append("techniques differ")
        status = "identical" if not problems else "; ".join(problems)
        differences += len(problems)
        print(f"{name:22s} MGFX {a['version']} -> {b['version']}, {len(a['shaders'])} shaders: {status}")
    print(f"{len(names)} effects, {total_shaders} shaders compared, {differences} differences")
    return 1 if differences else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], sys.argv[2]))
