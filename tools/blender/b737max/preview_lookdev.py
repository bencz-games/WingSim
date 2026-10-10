"""Photographic verification renders of the exported GLB (what the runtime gets): Cycles, physical
midday sky + sun, concrete apron, fixed cameras (front 3/4, rear 3/4, wing, nacelle, gear, tail).

Usage: blender -b --python preview_lookdev.py -- <model.glb> <out_prefix> [width] [samples] [view,view...]
Writes <out_prefix>_<view>.png. GPU when it works (WINGSIM_CYCLES_DEVICE=CPU forces the CPU).
"""
import os
import sys

import bpy

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from common import bake, lookdev  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
glb, out = args[0], args[1]
width = int(args[2]) if len(args) > 2 else 1600
samples = int(args[3]) if len(args) > 3 else 128
only = set(args[4].split(",")) if len(args) > 4 else None

VIEWS = {  # name: camera position, target (model space, m), focal length (mm, 36 mm sensor)
    "front34": ((24.0, -17.0, 3.0), (0.8, 16.5, -0.8), 42),
    "rear34": ((-27.0, 58.0, 6.5), (0.0, 20.0, -0.3), 45),
    "wing": ((1.2, 13.5, 3.4), (9.5, 20.5, -0.6), 28),
    "nacelle": ((9.6, 8.6, -1.6), (5.1, 15.2, -2.2), 38),
    "gear": ((6.8, 25.0, -2.7), (2.6, 19.7, -2.7), 32),
    "doors": ((7.5, 10.5, 0.2), (1.9, 16.8, -0.3), 50),
    "belly": ((-7.0, 32.0, -3.3), (0.0, 22.0, -2.2), 35),
    "tail": ((11.0, 50.0, 5.0), (0.0, 36.0, 3.0), 45),
}

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=glb)
meshes = [o for o in bpy.data.objects if o.type == 'MESH']
# Coincident double-sided skins: nudge the sheets apart so camera rays see the outward one, and let
# rays pass through culled back faces (Cycles ignores the backface-culling flag the runtime uses).
bake.offset_along_normals(meshes, 0.0015)
lookdev.emulate_backface_culling()

sc = bpy.context.scene
print("LOOKDEV device", lookdev.use_gpu())
sc.cycles.samples = samples
sc.cycles.use_denoising = True
sc.cycles.max_bounces = 6
sc.render.resolution_x, sc.render.resolution_y = width, width * 10 // 16
lowest = min((o.matrix_world @ v.co).z for o in meshes if o.name.startswith("wheel_") for v in o.data.vertices)
lookdev.sky(sun_elevation_deg=62.0, sun_azimuth_deg=-125.0, sun_strength=4.0, sky_strength=0.08)
lookdev.ground(lowest)
cam = lookdev.camera()
for name, (pos, target, lens) in VIEWS.items():
    if only and name not in only:
        continue
    lookdev.shoot(cam, f"{out}_{name}.png", pos, target, lens_mm=lens, exposure=0.85)
