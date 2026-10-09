"""Renders test poses to verify hinges, pivots and sign conventions of the KC-135R parts.

Usage: blender -b stage2.blend --python preview_pose.py -- <out_prefix> [pose] [colour]
  pose   : deflected (default) | neutral | gear (gear half retracted, doors open) | bend (stage3.blend: wing rig bent)
  colour : texture (default) | parts (debug colour per part)

Every rotation is about the node's local X (positive = natural deployment), translations along
local axes, exactly as animations.json drives them at runtime.
"""
import math
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from common import render  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
out = args[0]
pose = args[1] if len(args) > 1 else "deflected"
colour = args[2] if len(args) > 2 else "texture"

DEFLECTED = {
    "aileron_L_out": 20, "aileron_R_out": -15, "aileron_L_in": 20, "aileron_R_in": -15,  # + = TE down
    "spoiler_L1": 40, "spoiler_L2": 40, "spoiler_L3": 40, "spoiler_L4": 40,              # + = TE up
    "spoiler_R1": 40, "spoiler_R2": 40, "spoiler_R3": 40, "spoiler_R4": 40,
    "flap_L_in": 30, "flap_L_out": 30, "flap_R_in": 30, "flap_R_out": 30,                # + = TE down
    "elevator_L": -20, "elevator_R": -20,                                                # - = TE up
    "rudder": 25,                                                                        # + = TE right
    "stabilizer": 3,                                                                     # + = TE down
    "boom_pitch": 30, "boom_roll": 12,                                                   # + = down / right
    "ruddevator_L": 20, "ruddevator_R": -20,
    "fan_1": 10, "fan_2": 10, "fan_3": 10, "fan_4": 10,
}
TRANSLATE = {"boom_tube": (4.0, 0.0, 0.0)}   # local X = along the boom, + = extend
GEAR = {
    "gear_nose": 45, "gear_main_L": 45, "gear_main_R": 45,                               # + = retract
    "door_nose_L": 70, "door_nose_R": 70, "door_main_L": 60, "door_main_R": 60,          # + = open
    "door_gear_L": 60, "door_gear_R": 60,
}

angles = {"deflected": DEFLECTED, "gear": GEAR}.get(pose, {})
for name, deg in angles.items():
    o = bpy.data.objects.get(name)
    if o is None:
        print(f"PREVIEW missing node {name}")
        continue
    o.matrix_basis = o.matrix_basis @ mathutils.Matrix.Rotation(math.radians(deg), 4, 'X')
if pose == "bend":
    # stage3.blend only: bend both wings up (2.5 deg per bone about the bone's local X).
    rig = bpy.data.objects["wing_rig"]
    for pb in rig.pose.bones:
        if pb.name != "wing_root":
            pb.rotation_mode = 'XYZ'
            pb.rotation_euler.x = math.radians(2.5)
    bpy.context.view_layer.update()
if pose == "deflected":
    for name, t in TRANSLATE.items():
        o = bpy.data.objects[name]
        o.location += o.matrix_basis.to_3x3() @ mathutils.Vector(t)

cam = render.setup('OBJECT' if colour == "parts" else 'TEXTURE')
if colour == "parts":
    render.color_parts()

VIEWS = {
    "rear_left": ((26, 62, 14), (0, 24, 0), 36),
    "front_right": ((-30, -12, 8), (-4, 20, -1), 34),
    "tail": ((12, 52, 9), (0, 37, 3), 15),
    "wing_below": ((-20, 34, -12), (-11, 22, -0.5), 18),
    "boom": ((-16, 44, -5), (0, 37, -1.5), 14),
    "gear": ((-12, 4, -6), (-1.5, 13, -2.5), 16),
    "gear_front": ((0, -40, -2.2), (0, 19, -2.2), 11),
    "nose_gear_side": ((-30, 4.8, -2.3), (0, 4.8, -2.3), 5),
    "tail_side": ((-40, 37, 3), (0, 37, 3), 14),
}
for name, (pos, target, scale) in VIEWS.items():
    render.shoot(cam, f"{out}_{name}.png", pos, target, scale)
