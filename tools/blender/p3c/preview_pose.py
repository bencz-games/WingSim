"""Renders test poses to verify hinges, pivots and sign conventions of the P-3C parts.

Usage: blender -b stage2.blend --python preview_pose.py -- <out_prefix> [pose] [colour]
  pose   : deflected (default) | neutral | gear (gear half retracted, doors closing)
  colour : texture (default) | parts (debug colour per part)

Every rotation is about the node's local X (positive = natural deployment), translations along the
parent's axes in metres, exactly as animations.json drives them at runtime (Fowler flaps: translate aft
along the chord, then rotate).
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
    "aileron_L": 16, "aileron_R": -23,                    # + = TE down (P-3B: 16.2 down / 23.3 up)
    "elevator_L": -25, "elevator_R": -25,                 # - = TE up (30 up / 15 down)
    "elevator_tab_L": 15, "elevator_tab_R": 15,
    "rudder": 25, "rudder_tab": -20,                      # + = TE right
    "flap_L": 40, "flap_R": 40,                           # landing: 40 deg at 100 % extension
    "prop_1": 20, "prop_2": 20, "prop_3": 20, "prop_4": 20,
}
# Fowler travel at full extension (world metres, aft along the chord, see the README/report) [est].
FOWLER = {"flap_L": (0.18, 1.05, 0.0), "flap_R": (-0.18, 1.05, 0.0)}
GEAR = {
    "gear_nose": 50, "gear_main_L": 50, "gear_main_R": 50,                     # + = retract (forward)
    "door_nose_L": -45, "door_nose_R": -45, "door_main_L_in": -45, "door_main_L_out": -45,
    "door_main_R_in": -45, "door_main_R_out": -45,                             # modelled open; - = closing
}

angles = {"deflected": DEFLECTED, "gear": GEAR}.get(pose, {})
for name, deg in angles.items():
    o = bpy.data.objects.get(name)
    if o is None:
        print(f"PREVIEW missing node {name}")
        continue
    o.matrix_basis = o.matrix_basis @ mathutils.Matrix.Rotation(math.radians(deg), 4, 'X')
if pose == "deflected":
    for name, t in FOWLER.items():
        o = bpy.data.objects[name]
        world = o.matrix_world.copy()
        o.matrix_world = mathutils.Matrix.Translation(t) @ world

cam = render.setup('OBJECT' if colour == "parts" else 'TEXTURE')
if colour == "parts":
    render.color_parts()

VIEWS = {
    "rear_left": ((30, 60, 14), (0, 20, 0), 38),
    "front_right": ((-34, -14, 8), (-3, 14, -1), 36),
    "tail": ((12, 46, 9), (0, 28, 2.5), 15),
    "wing_rear": ((-8, 40, 2), (-7, 14, -1), 14),
    "gear": ((-14, 2, -4), (-3, 11, -2.2), 14),
    "nose_gear_side": ((-30, 3.5, -2.2), (0, 3.5, -2.2), 5),
    "main_gear_side": ((-30, 12.5, -2.2), (-4.75, 12.5, -2.2), 6),
    "front": ((0, -60, 0.5), (0, 10, 0.5), 33),
    "main_gear_front": ((-4.75, -40, -2.2), (-4.75, 12, -2.2), 4.5),
    "nose_gear_front": ((0, -40, -2.2), (0, 4, -2.2), 3.5),
    "side": ((-60, 17.8, 1.7), (0, 17.8, 1.7), 37),
}
for name, (pos, target, scale) in VIEWS.items():
    render.shoot(cam, f"{out}_{name}.png", pos, target, scale)
