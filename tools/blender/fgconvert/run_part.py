"""Converts one part of one variant (stages 2-5) inside Blender.

Usage: blender -b -t 4 --python run_part.py -- <config.py> <part> <variant> <scene.json> <out.glb> <out.part.json>

Stages: 2 parts and pivots (`stage_parts.py`), 3 PBR materials (`stage_materials.py`), 4 wing rig on the airframe
(`stage_rig.py`), 5 glTF export (`stage_lod_export.py`). The work .blend is saved next to the scene JSON.
"""
import importlib.util
import json
import os
import re
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import bpy  # noqa: E402

from common import ac3d  # noqa: E402
from fgconvert import stage_glass, stage_lod_export, stage_materials, stage_parts, stage_rig  # noqa: E402


def load_config(path):
    spec = importlib.util.spec_from_file_location("aircraft_config", path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def livery_rules(cfg, variant):
    """Texture replacements of the variant's default livery: FlightGear's livery canvas targets (the object lists
    of `createTarget` in the variant's model XML) get the livery texture instead of the base one."""
    v = cfg.VARIANTS[variant]
    liv = v.get("livery") or {}
    if not liv:
        return {}
    text = open(os.path.join(cfg.FG_DIR, v["xml"]), encoding="utf-8").read()
    lists = re.findall(r"elements\s*=\s*\[([^\]]*)\]", text)
    targets = [re.findall(r'"([^"]+)"', lst) for lst in lists]
    rules = {}
    if "fuselage" in liv and targets:
        rules["fuselage"] = {"replaces": ["Fuse-Main.png"], "texture": liv["fuselage"], "objects": targets[0]}
    if "engine" in liv:
        rules["engine"] = {"replaces": [os.path.basename(p) for p in getattr(cfg, "ENGINE_TEXTURES", [])],
                           "texture": liv["engine"], "objects": targets[1] if len(targets) > 1 else []}
    return rules


def main():
    args = sys.argv[sys.argv.index("--") + 1:]
    cfg_path, part, variant, scene_path, out_glb, out_json = args[:6]
    t0 = time.time()
    cfg = load_config(cfg_path)
    scene = json.load(open(scene_path, encoding="utf-8"))
    bpy.ops.wm.read_factory_settings(use_empty=True)

    acfiles = {}
    for n in scene["nodes"]:
        if n["kind"] == "ac" and n["ac"] not in acfiles:
            acfiles[n["ac"]] = ac3d.parse(os.path.join(cfg.FG_DIR, n["ac"]))
    datum = stage_parts.compute_datum(scene, acfiles, cfg)
    print(f"STAGE2 datum (FG frame): nose x {datum[0]:.4f}, centre line y {datum[1]:.4f} z {datum[2]:.4f}")

    extra_attributes = None
    light_ids = {}
    if part in getattr(cfg, "LIGHT_ID_PARTS", ()):
        from fgconvert import cockpit
        light_ids = cockpit.light_id_table(scene, cfg)
        extra_attributes = {"_LIGHTID": lambda node_id: float(light_ids["by_node"].get(node_id, 0))}

    builder = stage_parts.PartBuilder(scene, cfg, part, acfiles, datum, livery=livery_rules(cfg, variant),
                                      extra_attributes=extra_attributes, light_ids=light_ids)
    builder.build()
    print(f"STAGE2 {part}/{variant}: {builder.report['objects']} AC objects, {builder.report['nodes']} nodes, "
          f"dropped {len(builder.report['dropped'])}, moved {len(set(builder.report['moved']))}")

    rig_info = None
    if part == "airframe":
        rig_info = stage_rig.rig_airframe(cfg, builder)
    if part == "engines":
        # One root per engine: the static nacelle and pylon of each side, with its fan and reversers below it, so
        # the runtime can attach each engine to its wing bone.
        sides = stage_parts.split_by_side(builder.statics.pop("engine"), "engine_L", "engine_R")
        for o in sides.values():
            stage_parts.lib.parent_keep_transform(o, builder.root)
        for rec in builder.info:
            if rec["node"] == "engine" and rec["kind"] == "static":
                rec["node"] = "engine_L"
                builder.info.append({"node": "engine_R", "kind": "static", "objects": rec["objects"]})
                break
        for k in list(builder.root.children):
            if k.name in ("engine_L", "engine_R"):
                continue
            side = "L" if k.matrix_world.translation.x > 0 else "R"
            stage_parts.lib.parent_keep_transform(k, sides[side])
            for rec in builder.info:
                if rec["node"] == k.name:
                    rec["parent"] = f"engine_{side}"

    stage_materials.finalize(cfg)
    if part == "airframe":
        stage_glass.apply(cfg)
    shell = getattr(cfg, "INTERIOR_SHELL", {}).get(part)
    if shell:
        builder.interior_shell(shell["objects"], shell["name"], shell["albedo"], shell["roughness"])
    stage_lod_export.strip()
    work_blend = os.path.join(os.path.dirname(scene_path), f"{part}_{variant}.blend")
    bpy.ops.wm.save_as_mainfile(filepath=work_blend, compress=True)
    raw = os.path.join(os.path.dirname(scene_path), f"{part}_{variant}.raw.glb")
    size, post = stage_lod_export.export_part(raw, out_glb, stage_materials.any_normal_maps(),
                                              attributes=extra_attributes is not None)
    out = {"schema": "wingsim.fgconvert-part/1", "part": part, "variant": variant, "datum_fg": list(datum),
           "glb": os.path.relpath(out_glb, cfg.ROOT), "bytes": size, "post": post, "nodes": builder.info,
           "report": builder.report, "rig": rig_info, "light_ids": {"ids": light_ids.get("ids", {}), "lamp_selects": light_ids.get("lamp_selects", [])},
           "controls": getattr(builder, "controls", []), "far": None,
           "materials": sorted({m.name for m in bpy.data.materials if "wingsim_role" in m})}
    far = getattr(cfg, "FAR_LOD", {}).get(part)
    if far:
        far_raw = os.path.join(os.path.dirname(scene_path), f"{part}_{variant}_far.raw.glb")
        far_glb = os.path.join(os.path.dirname(out_glb), f"{part}_far.glb")
        info = stage_lod_export.export_far_lod(far_raw, far_glb, far["triangles"])
        out["far"] = {"glb": os.path.basename(far_glb), "bytes": info["bytes"], "triangles": info["triangles"]}
    stage_parts.write_json(out_json, out)
    print(f"STAGE5 {part}/{variant} done in {time.time() - t0:.0f} s")


main()
