"""Size comparison render: the 737 MAX 8, P-3C and E-2D packages side by side at their real scale.

Usage: blender -b --factory-startup --python compare_sizes.py -- <repo root> <out_prefix>
Writes <out_prefix>_plan.png (top view, aircraft side by side, noses aligned) and <out_prefix>_side.png (side view,
aircraft in a row), Workbench, orthographic, with a 10 m ruler, so relative sizes can be checked by eye.
Model space: −Y forward, +Z up, −X right wing (tools/blender/README.md).
"""
import os
import sys

import bpy
import mathutils

argv = sys.argv[sys.argv.index("--") + 1:]
root, out = argv[0], argv[1]
sys.path.insert(0, os.path.join(root, "tools", "blender"))
from common import render  # noqa: E402

AIRCRAFT = [  # id, label, published length / span (m)
    ("b737-max8", "Boeing 737 MAX 8  39.52 x 35.92 m", 39.52, 35.92),
    ("p3c", "Lockheed P-3C Orion  35.61 x 30.37 m", 35.61, 30.37),
    ("e2d", "Northrop Grumman E-2D  17.60 x 24.56 m", 17.60, 24.56),
]

bpy.ops.wm.read_factory_settings(use_empty=True)


def import_aircraft(aircraft_id):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=os.path.join(root, "data", "aircraft", aircraft_id, "model", "model.glb"))
    objs = [o for o in bpy.data.objects if o not in before]
    rootobj = bpy.data.objects.new(f"root_{aircraft_id}", None)
    bpy.context.scene.collection.objects.link(rootobj)
    for o in objs:
        if o.parent is None:
            o.parent = rootobj
    bpy.context.view_layer.update()
    meshes = [o for o in objs if o.type == 'MESH']
    pts = [o.matrix_world @ v.co for o in meshes for v in o.data.vertices]
    lo = mathutils.Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    hi = mathutils.Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    return rootobj, lo, hi


def label(text, location, size=2.2):
    curve = bpy.data.curves.new(name=f"label_{text[:8]}", type='FONT')
    curve.body = text
    curve.size = size
    obj = bpy.data.objects.new(curve.name, curve)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = location
    obj.color = (0.05, 0.05, 0.05, 1)
    return obj


def box(name, center, size, color=(0.1, 0.1, 0.1, 1)):
    bpy.ops.mesh.primitive_cube_add(size=1, location=center)
    o = bpy.context.active_object
    o.name = name
    o.scale = size
    o.color = color
    return o


items = [(a, lbl, length, span, *import_aircraft(a)) for a, lbl, length, span in AIRCRAFT]
for _, _, _, _, obj, lo, hi in items:
    print(f"SIZE {obj.name}: length {hi.y - lo.y:.2f} span {hi.x - lo.x:.2f} height {hi.z - lo.z:.2f}")

# Plan view: side by side across X (gap 4 m), noses on y = 0, wheels on z = 0.
x = 0.0
for _, lbl, length, span, obj, lo, hi in items:
    width = hi.x - lo.x
    obj.location = (x - hi.x, 0, -lo.z)
    bpy.context.view_layer.update()
    name, dims = lbl.split("  ")
    label(name, (x - width + 1, -5, 0), 1.3)
    label(dims, (x - width + 1, -7.2, 0), 1.3)
    x -= width + 4
ruler = [box(f"ruler_{i}", (-2 - 10 * i - 5, 44, 0.05), (10, 0.6, 0.1), (0.1, 0.1, 0.1, 1) if i % 2 == 0 else (0.85, 0.2, 0.1, 1)) for i in range(6)]
label("0", (-2.5, 46, 0), 1.6)
label("60 m", (-66, 46, 0), 1.6)

bpy.context.view_layer.update()
cam = render.setup(color_type='OBJECT', resolution=(2200, 1100), cavity=True)
for o in bpy.data.objects:
    if o.type == 'MESH' and not o.name.startswith("ruler_"):
        o.color = (0.72, 0.74, 0.78, 1)
bpy.context.scene.display.shading.color_type = 'OBJECT'
cx = (x + 4) / 2
render.shoot(cam, out + "_plan.png", (cx, 20, 150), (cx, 20, 0), 108, up='Y')

# Side view: in a row along Y (gap 6 m), seen from the left (+X).
y = 0.0
for i, (_, lbl, length, span, obj, lo, hi) in enumerate(items):
    obj.location = (-(lo.x + hi.x) / 2, y - lo.y, -lo.z)
    y += (hi.y - lo.y) + 6
for o in list(bpy.data.objects):
    if o.name.startswith(("label_", "ruler_")):
        bpy.data.objects.remove(o, do_unlink=True)
y = 0.0
for _, lbl, length, span, obj, lo, hi in items:
    t = label(lbl.split("  ")[0], (20, y + 3, -4.0), 1.6)
    t.rotation_euler = (1.5708, 0, 1.5708)
    y += (hi.y - lo.y) + 6
for i in range(10):
    b = box(f"ruler_{i}", (20, 5 + 10 * i + 5 - 5, -1.2), (0.1, 10, 0.5), (0.1, 0.1, 0.1, 1) if i % 2 == 0 else (0.85, 0.2, 0.1, 1))
bpy.context.view_layer.update()
cy = (y - 6) / 2
render.shoot(cam, out + "_side.png", (150, cy, 4), (0, cy, 4), y + 4, up='Y')
print("COMPARE written", out)
