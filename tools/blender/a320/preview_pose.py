"""Verification renders of the converted A320 (research 14 E1 §8): the exported parts posed by the package's own
bindings (`animations.json`, `model/engine_<variant>.animations.json`) through common/pose.py, which evaluates them
as the runtime does. Every movable surface at both extremes, gear down and up, reversers open, doors open.

Usage: blender -b -t 4 --python preview_pose.py -- <config.py> <out_prefix> [variant]
Renders <out_prefix>_<pose>_<view>.png (Workbench, texture colours, orthographic).
"""
import importlib.util
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))

import bpy  # noqa: E402

from common import pose as posing, render  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
spec = importlib.util.spec_from_file_location("cfg", args[0])
cfg = importlib.util.module_from_spec(spec)
spec.loader.exec_module(cfg)
out = args[1]
variant = args[2] if len(args) > 2 else cfg.DEFAULT_VARIANT
model = os.path.join(cfg.PACKAGE, "model")

bpy.ops.wm.read_factory_settings(use_empty=True)
for glb in ("airframe.glb", f"engine_{variant}.glb"):
    bpy.ops.import_scene.gltf(filepath=os.path.join(model, glb))
bindings = posing.read_jsonc(os.path.join(cfg.PACKAGE, "animations.json"))["bindings"]
eng = os.path.join(model, f"engine_{variant}.animations.json")
if os.path.exists(eng):
    bindings += posing.read_jsonc(eng)["bindings"]
poser = posing.Poser(bindings)

GEAR_DOWN = {"gear.nose.position": 1, "gear.main.L.position": 1, "gear.main.R.position": 1}
# A320 travel (FCOM DSC-27): ailerons +25/-25 (TE down +), elevators +17/-30, rudder +/-25 (TE right +, ground limit
# 30), stabilizer +4 (nose down) / -13.5 (nose up), spoilers 0..50, flaps 0..40 (FULL), slats 0..27.
POSES = {
    "neutral": dict(GEAR_DOWN),
    "max": {**GEAR_DOWN, "surfaces.aileron.L.deg": 25, "surfaces.aileron.R.deg": 25, "surfaces.elevator.L.deg": 17,
            "surfaces.elevator.R.deg": 17, "surfaces.rudder.deg": 25, "surfaces.stabilizer.deg": 4,
            **{f"surfaces.spoiler.{s}{i}.deg": 50 for s in "LR" for i in range(1, 6)},
            "surfaces.flap.L.deg": 40, "surfaces.flap.R.deg": 40, "surfaces.slat.L.deg": 27, "surfaces.slat.R.deg": 27,
            "engines.1.reverser_pct": 100, "engines.2.reverser_pct": 100, "engines.1.n1_pct": 20, "engines.2.n1_pct": 20},
    "min": {**GEAR_DOWN, "surfaces.aileron.L.deg": -25, "surfaces.aileron.R.deg": -25, "surfaces.elevator.L.deg": -30,
            "surfaces.elevator.R.deg": -30, "surfaces.rudder.deg": -25, "surfaces.stabilizer.deg": -13.5},
    "gear_up": {"gear.nose.position": 0, "gear.main.L.position": 0, "gear.main.R.position": 0,
                "systems.hydraulic.gear.door_left": 0, "systems.hydraulic.gear.door_right": 0,
                "systems.hydraulic.gear.door_nose": 0},
    "gear_transit": {"gear.nose.position": 0.5, "gear.main.L.position": 0.5, "gear.main.R.position": 0.5,
                     "systems.hydraulic.gear.door_left": 1, "systems.hydraulic.gear.door_right": 1,
                     "systems.hydraulic.gear.door_nose": 1},
    "compressed": {**GEAR_DOWN, "gear.nose.compression_m": 0.25, "gear.main.L.compression_m": 0.3,
                   "gear.main.R.compression_m": 0.3, "gear.nose.steering_deg": 40},
    "doors": {**GEAR_DOWN, **{f"doors.{d}.position": 1 for d in ("doorl1", "doorl4", "doorr1", "doorr4", "cargofwd",
                                                                 "cargoaft", "cargobulk")}},
}
# Model space (Blender axes): nose at y = 0, +y aft, +x left wing, +z up. Views: (camera, target, ortho scale).
VIEWS = {
    "rear_left": ((22, 52, 10), (3, 18, 0), 34),
    "front_right": ((-22, -10, 7), (-3, 18, -1), 34),
    "wing_below": ((14, 22, -12), (7, 18, -1), 20),
    "tail": ((12, 48, 8), (0, 34, 4), 14),
    "gear": ((-9, 10, -3.5), (0, 12, -3), 16),
    "engine_L": ((12, 6, -1.5), (5.8, 14, -1.5), 9),
    "nose_gear": ((-5, 2, -3), (0, 5, -2.8), 5),
}
SELECTED = {
    "neutral": ["rear_left", "front_right"],
    "max": ["rear_left", "front_right", "wing_below", "tail", "engine_L"],
    "min": ["rear_left", "tail", "wing_below"],
    "gear_up": ["gear", "front_right", "nose_gear"],
    "gear_transit": ["gear", "nose_gear"],
    "compressed": ["gear", "nose_gear"],
    "doors": ["front_right", "rear_left"],
}

cam = render.setup(color_type='TEXTURE', resolution=(1600, 1000), cavity=True, backface_culling=True)
for name, values in POSES.items():
    poser.apply(values)
    for view in SELECTED[name]:
        pos, target, scale = VIEWS[view]
        render.shoot(cam, f"{out}_{name}_{view}.png", pos, target, scale)
        print(f"PREVIEW {out}_{name}_{view}.png")
