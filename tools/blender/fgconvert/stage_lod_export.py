"""Stage 5 of the FlightGear converter (research 14 E1 §7): glTF export of one part and its node description.

The part is exported as a Y-up glTF binary with node extras, texture coordinates, MikkTSpace tangents when a normal
map is present and the custom vertex attributes whose name starts with "_" (`_LIGHTID` on the flight deck), then
post-processed by `common/glb_post.py` (alpha modes, JPEG colour images). The node description written next to it
(`<part>.part.json`) is what `assemble.py` turns into `animations.json`, `cockpit.json` and `model.json`.

LODs (research 14 E1 §3.1) are phase 2: the parts are exported at full detail.
"""
import os

import bpy

from common import export, glb_post


def export_part(path_raw, path_final, normal_maps, attributes=False):
    os.makedirs(os.path.dirname(path_raw), exist_ok=True)
    bpy.ops.object.select_all(action='DESELECT')
    kwargs = dict(
        filepath=path_raw,
        export_format='GLB',
        export_yup=True,
        export_apply=False,
        export_skins=True,
        export_animations=False,
        export_extras=True,
        export_texcoords=True,
        export_normals=True,
        export_tangents=normal_maps,
        export_image_format='AUTO',
        export_cameras=False,
        export_lights=False,
    )
    if attributes:
        kwargs["export_attributes"] = True
    bpy.ops.export_scene.gltf(**kwargs)
    result = glb_post.post_process(path_raw, path_final)
    size = os.path.getsize(path_final)
    print(f"STAGE5 exported {path_final} ({size / 1e6:.1f} MB) {result}")
    return size, result


def strip(keys=("src_group", "src_mesh")):
    export.strip_pipeline_props(keys)
