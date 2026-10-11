"""Renders test poses to verify hinges, pivots and sign conventions of the E-3A parts.

Usage: blender -b stage2.blend --python preview_pose.py -- <out_prefix> [pose] [colour]
  pose   : deflected (default) | neutral | gear (gear half retracted, doors open) | bend (stage3.blend: wing rig bent)
  colour : texture (default) | parts (debug colour per part)

Every rotation is about the node's local X (positive = natural deployment), exactly as animations.json
drives them at runtime. The rotodome turns about its local X (vertical axis).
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
    "spoiler_L1": 40, "spoiler_L2": 40, "spoiler_R1": 40, "spoiler_R2": 40,              # + = TE up
    "flap_L_in": 30, "flap_L_out": 30, "flap_R_in": 30, "flap_R_out": 30,                # + = TE down
    "krueger_L1": 70, "krueger_L2": 70, "krueger_L3": 70,                                # + = LE down
    "krueger_R1": 70, "krueger_R2": 70, "krueger_R3": 70,
    "elevator_L": -20, "elevator_R": -20,                                                # - = TE up
    "rudder": 25,                                                                        # + = TE right
    "stabilizer": 3,                                                                     # + = TE down
    "rotodome": 45,                                                                      # + = CCW from above
    "fan_1": 10, "fan_2": 10, "fan_3": 10, "fan_4": 10,
}
GEAR = {
    "gear_nose": 45, "gear_main_L": 45, "gear_main_R": 45,                               # + = retract
    "door_nose_L": 70, "door_nose_R": 70, "door_main_L": 70, "door_main_R": 70,          # + = open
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

cam = render.setup('OBJECT' if colour == "parts" else 'TEXTURE')
if colour == "parts":
    render.color_parts(render.STATIC_PREFIXES + ("rotodome",) if pose == "gear" else render.STATIC_PREFIXES)

VIEWS = {
    "rear_left": ((28, 70, 16), (0, 26, 0), 42),
    "front_right": ((-34, -14, 9), (-4, 22, -1), 40),
    "tail": ((14, 60, 10), (0, 41, 3), 17),
    "wing_below": ((-22, 38, -12), (-11, 25, -0.5), 20),
    "wing_above": ((-24, 44, 14), (-11, 25, -0.5), 22),
    "rotodome": ((-16, 14, 18), (0, 30.4, 6.6), 14),
    "gear": ((-13, 8, -6), (-1.5, 17, -2.5), 18),
    "gear_front": ((0, -40, -2.0), (0, 22, -2.0), 11),
    "nose_gear_side": ((-30, 5.3, -2.4), (0, 5.3, -2.4), 5),
    "side": ((-60, 23, 3), (0, 23, 3), 50),
}
for name, (pos, target, scale) in VIEWS.items():
    render.shoot(cam, f"{out}_{name}.png", pos, target, scale)
