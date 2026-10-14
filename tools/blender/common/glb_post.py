"""Plain-Python post-processing of an exported .glb (no bpy): what Blender's glTF exporter cannot write.

* Material alpha modes from the `wingsim_alpha_mode` / `wingsim_alpha_cutoff` extras (Blender only writes MASK
  for a specific node pattern; the converter decides the mode per material role).
* Colour images without alpha re-encoded as JPEG (quality 92): the package keeps PNG only where it matters (normal
  maps, alpha). GPU block compression (BC1/BC3) happens at load time in the engine, so the repository stores the
  small encoded images and the VRAM holds compressed textures.
* Pipeline-only extras removed (`ac_*`, `fg_*`) so the runtime sees only what it uses.

Usage: python3 -I glb_post.py <in.glb> <out.glb>
"""
import io
import json
import struct
import sys

PIPELINE_EXTRAS = ("ac_material", "ac_rgb", "ac_spec", "ac_emis", "ac_shi", "ac_trans", "fg_effect", "fg_texture",
                   "livery", "wingsim_alpha_mode", "wingsim_alpha_cutoff", "wingsim_normal_map")


def read_glb(path):
    with open(path, "rb") as f:
        data = f.read()
    magic, version, length = struct.unpack_from("<III", data, 0)
    if magic != 0x46546C67 or version != 2:
        raise ValueError(f"{path}: not a glTF 2 binary")
    offset = 12
    doc, binary = None, b""
    while offset < length:
        clen, ctype = struct.unpack_from("<II", data, offset)
        chunk = data[offset + 8: offset + 8 + clen]
        if ctype == 0x4E4F534A:
            doc = json.loads(chunk.decode("utf-8"))
        elif ctype == 0x004E4942:
            binary = chunk
        offset += 8 + clen
    return doc, bytearray(binary)


def write_glb(path, doc, binary):
    js = json.dumps(doc, separators=(",", ":")).encode("utf-8")
    js += b" " * ((4 - len(js) % 4) % 4)
    binary = bytes(binary) + b"\0" * ((4 - len(binary) % 4) % 4)
    total = 12 + 8 + len(js) + 8 + len(binary)
    import os
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, "wb") as f:
        f.write(struct.pack("<III", 0x46546C67, 2, total))
        f.write(struct.pack("<II", len(js), 0x4E4F534A))
        f.write(js)
        f.write(struct.pack("<II", len(binary), 0x004E4942))
        f.write(binary)


def rebuild_buffer(doc, binary, replacements):
    """Rewrites the single buffer with some bufferViews' bytes replaced ({view index: bytes})."""
    out = bytearray()
    for i, view in enumerate(doc["bufferViews"]):
        start = view.get("byteOffset", 0)
        payload = replacements.get(i, binary[start:start + view["byteLength"]])
        while len(out) % 4:
            out.append(0)
        view["byteOffset"] = len(out)
        view["byteLength"] = len(payload)
        out += payload
    doc["buffers"][0]["byteLength"] = len(out)
    return out


def patch_materials(doc):
    counts = {}
    for m in doc.get("materials", []):
        extras = m.get("extras", {})
        mode = extras.get("wingsim_alpha_mode")
        if mode in ("MASK", "BLEND", "OPAQUE"):
            if mode == "OPAQUE":
                m.pop("alphaMode", None)
                m.pop("alphaCutoff", None)
            else:
                m["alphaMode"] = mode
                if mode == "MASK":
                    m["alphaCutoff"] = float(extras.get("wingsim_alpha_cutoff", 0.5))
                else:
                    m.pop("alphaCutoff", None)
            counts[mode] = counts.get(mode, 0) + 1
        for k in PIPELINE_EXTRAS:
            extras.pop(k, None)
        if extras:
            m["extras"] = extras
        else:
            m.pop("extras", None)
    return counts


def image_roles(doc):
    """image index -> set of slots using it ("base", "normal", "mr", "occlusion", "emissive")."""
    roles = {}

    def mark(tex_info, role):
        if tex_info is None:
            return
        tex = doc["textures"][tex_info["index"]]
        src = tex.get("source")
        if src is not None:
            roles.setdefault(src, set()).add(role)

    for m in doc.get("materials", []):
        pbr = m.get("pbrMetallicRoughness", {})
        mark(pbr.get("baseColorTexture"), "base")
        mark(pbr.get("metallicRoughnessTexture"), "mr")
        mark(m.get("normalTexture"), "normal")
        mark(m.get("occlusionTexture"), "occlusion")
        mark(m.get("emissiveTexture"), "emissive")
    return roles


def jpeg_colour_images(doc, binary, quality=92):
    """Re-encodes base-colour/emissive images that have no alpha as JPEG. Returns (new binary, bytes saved)."""
    from PIL import Image
    roles = image_roles(doc)
    replacements = {}
    saved = 0
    for i, img in enumerate(doc.get("images", [])):
        r = roles.get(i, set())
        if not r or not r <= {"base", "emissive"} or img.get("mimeType") != "image/png":
            continue
        view = doc["bufferViews"][img["bufferView"]]
        start = view.get("byteOffset", 0)
        raw = bytes(binary[start:start + view["byteLength"]])
        im = Image.open(io.BytesIO(raw))
        if im.mode in ("RGBA", "LA", "P"):
            rgba = im.convert("RGBA")
            if rgba.getextrema()[3][0] < 255:
                continue
            im = rgba.convert("RGB")
        elif im.mode != "RGB":
            im = im.convert("RGB")
        out = io.BytesIO()
        im.save(out, "JPEG", quality=quality, subsampling=0, optimize=True)
        data = out.getvalue()
        if len(data) < len(raw):
            replacements[img["bufferView"]] = data
            img["mimeType"] = "image/jpeg"
            saved += len(raw) - len(data)
    if replacements:
        binary = rebuild_buffer(doc, binary, replacements)
    return binary, saved


def post_process(src, dst, jpeg=True):
    doc, binary = read_glb(src)
    counts = patch_materials(doc)
    saved = 0
    if jpeg:
        binary, saved = jpeg_colour_images(doc, binary)
    write_glb(dst, doc, binary)
    return {"alpha": counts, "jpeg_saved_bytes": saved}


if __name__ == "__main__":
    print(post_process(sys.argv[1], sys.argv[2]))
