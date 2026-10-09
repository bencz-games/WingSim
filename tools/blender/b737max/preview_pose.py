"""Renders a test pose (surfaces deflected) to verify hinges, pivots and sign conventions.

Usage: blender -b stage2.blend --python preview_pose.py -- <out_prefix> [neutral]
"""
import math
import os
import sys

import bpy
import mathutils

args = sys.argv[sys.argv.index("--") + 1:]
out = args[0]
neutral = len(args) > 1 and args[1] == "neutral"

POSE_DEG = {
    "aileron_L": 20, "aileron_R": -15,            # positive = trailing edge down
    "spoiler_L1": 40, "spoiler_L2": 40, "spoiler_L3": 40, "spoiler_L4": 40,
    "spoiler_R1": 40, "spoiler_R2": 40, "spoiler_R3": 40, "spoiler_R4": 40,
    "spoiler_L5": 40, "spoiler_R5": 40, "spoiler_L6": 50, "spoiler_R6": 50,
    "flap_L_in": 30, "flap_L_out": 30, "flap_R_in": 30, "flap_R_out": 30,
    "slat_L1": 20, "slat_L2": 20, "slat_L3": 20, "slat_L4": 20,
    "slat_R1": 20, "slat_R2": 20, "slat_R3": 20, "slat_R4": 20,
    "krueger_L1": 80, "krueger_L2": 80, "krueger_R1": 80, "krueger_R2": 80,
    "elevator_L": -20, "elevator_R": -20,
    "rudder": 25,
}
if not neutral:
    for name, deg in POSE_DEG.items():
        o = bpy.data.objects.get(name)
        if o is not None:
            o.rotation_mode = 'XYZ'
            o.rotation_euler.x = math.radians(deg)
    for name in ("reverser_L", "reverser_R"):
        o = bpy.data.objects[name]
        o.location += o.matrix_basis.to_3x3() @ mathutils.Vector((-0.6, 0, 0))  # sleeve translates aft

sc = bpy.context.scene
sc.render.engine = 'BLENDER_WORKBENCH'
sc.display.shading.light = 'STUDIO'
sc.display.shading.color_type = 'MATERIAL'
sc.display.shading.show_backface_culling = True
sc.display.shading.show_cavity = True
sc.render.resolution_x, sc.render.resolution_y = 1600, 1000
cam_data = bpy.data.cameras.new("cam")
cam = bpy.data.objects.new("cam", cam_data)
sc.collection.objects.link(cam)
sc.camera = cam
cam_data.type = 'ORTHO'
cam_data.clip_end = 500

views = {
    "rear_left": ((14, 45, 9), (2, 19, 0), 26),
    "front_right": ((-16, -8, 6), (-4, 18, -1), 26),
    "tail": ((10, 46, 7), (0, 37, 3), 12),
    "wing_below": ((12, 22, -9), (6, 19, -1), 16),
}
for name, (pos, target, scale) in views.items():
    p, t = mathutils.Vector(pos), mathutils.Vector(target)
    cam.location = p
    cam.rotation_euler = (t - p).to_track_quat('-Z', 'Y').to_euler()
    cam_data.ortho_scale = scale
    sc.render.filepath = f"{out}_{name}.png"
    bpy.ops.render.render(write_still=True)
