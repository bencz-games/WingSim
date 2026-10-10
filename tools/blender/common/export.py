"""glTF export with the settings every WingSim model uses."""
import os

import bpy


def strip_pipeline_props(keys=("src_group", "src_mesh")):
    """Removes pipeline-internal bookkeeping properties so they do not end up as glTF extras."""
    for o in bpy.data.objects:
        for k in keys:
            if k in o:
                del o[k]


def export_glb(path, texcoords=False, tangents=False):
    """Y-up glTF binary with skins and node extras. `texcoords` must be True for textured models,
    `tangents` for normal-mapped ones (exports the MikkTSpace tangents the normal maps were baked
    against, so the runtime does not have to regenerate them). Images keep their file format
    (JPEG colour, PNG data)."""
    os.makedirs(os.path.dirname(path), exist_ok=True)
    bpy.ops.object.select_all(action='DESELECT')
    bpy.ops.export_scene.gltf(
        filepath=path,
        export_format='GLB',
        export_yup=True,
        export_apply=False,
        export_skins=True,
        export_animations=True,
        export_extras=True,
        export_texcoords=texcoords,
        export_tangents=tangents,
        export_image_format='AUTO',
        export_cameras=False,
        export_lights=False,
    )
    print(f"STAGE3 exported {path} ({os.path.getsize(path) / 1e6:.1f} MB)")
