"""Renders test poses to verify hinges, pivots and sign conventions of the E-2D parts.

Usage: blender -b stage2.blend --python preview_pose.py -- <out_prefix> [pose] [colour]
  pose   : neutral | deflected (default) | gear (gear retracted, doors closed, hook down) | folded | halffold
  colour : texture (default) | parts (debug colour per part)

Every rotation is about the node's local X (positive = natural deployment), exactly as animations.json
drives them at runtime; the wing fold angle is the `wingsim_fold_deg` property written by stage 2.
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
    "aileron_L": 20, "aileron_R": -15,                        # + = TE down
    "flap_L_in": 30, "flap_R_in": 30, "flap_L_out": 30, "flap_R_out": 30,
    "elevator_L": -20, "elevator_R": -20,                     # - = TE up
    "rudder_1": 20, "rudder_2": 20, "rudder_3": 20,           # + = TE right
    "prop_1": 10, "prop_2": 10, "rotodome": 30, "tailhook": 30,
}
GEAR = {"gear_nose": 95, "gear_main_L": 90, "gear_main_R": 90,             # + = retract
        "strut_lower_main_L": 90, "strut_lower_main_R": 90,                 # wheel turns flat
        "door_main_L_in": -82, "door_main_R_in": -85, "door_main_L_out": -81, "door_main_R_out": -87,
        "door_nose_L": -87, "door_nose_R": -88, "door_nose_fwd": -59, "tailhook": 65}           # doors: - = close; hook + = down

fold = bpy.data.objects["e2d"].get("wingsim_fold_deg", 0.0)
angles = {"deflected": DEFLECTED, "gear": GEAR,
          "folded": {"wing_fold_L": fold, "wing_fold_R": fold},
          "halffold": {"wing_fold_L": fold / 2, "wing_fold_R": fold / 2}}.get(pose, {})
for name, deg in angles.items():
    o = bpy.data.objects.get(name)
    if o is None:
        print(f"PREVIEW missing node {name}")
        continue
    o.matrix_basis = o.matrix_basis @ mathutils.Matrix.Rotation(math.radians(deg), 4, 'X')
bpy.context.view_layer.update()

cam = render.setup('OBJECT' if colour == "parts" else 'TEXTURE')
if colour == "parts":
    render.color_parts(("fuselage", "e2d"))

VIEWS = {
    "front_left": ((22, -16, 9), (0, 8.5, 0.8), 26),
    "rear_right": ((-22, 34, 10), (0, 9.0, 0.8), 26),
    "top": ((0, 8.8, 60), (0, 8.8, 0.0), 27),
    "front": ((0, -50, 0.6), (0, 8.8, 0.6), 26),
    "side": ((50, 8.8, 0.8), (0, 8.8, 0.8), 19),
    "tail": ((-9, 26, 6), (0, 16.3, 1.6), 9.5),
    "gear": ((-9, 3, -4), (-1.5, 6.0, -1.2), 9),
    "nose_gear": ((-30, 1.8, -1.2), (0, 1.8, -1.2), 3.5),
    "main_gear": ((-30, 8.4, -0.9), (-3.2, 8.4, -0.9), 3.5),
    "main_gear_front": ((-3.2, -40, -0.9), (-3.2, 8.4, -0.9), 3.0),
    "main_gear_below": ((-6.0, 3.0, -9.0), (-3.2, 8.2, -0.6), 4.0),
}
for name, (pos, target, scale) in VIEWS.items():
    if name == "top":
        cam.location = pos
        cam.rotation_euler = (0, 0, math.pi)
        cam.data.ortho_scale = scale
        bpy.context.scene.render.filepath = f"{out}_{name}.png"
        bpy.ops.render.render(write_still=True)
        continue
    render.shoot(cam, f"{out}_{name}.png", pos, target, scale)
