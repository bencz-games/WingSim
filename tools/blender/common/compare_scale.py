"""Scale check: renders several exported aircraft models side by side (plan and side views, orthographic,
1 m grid squares of 10 m) so their real sizes can be compared at a glance.

Usage: blender -b --python compare_scale.py -- <out_prefix> <label>=<model.glb> [<label>=<model.glb> ...]

Each model keeps its own model space (nose tip at the origin, -Y forward, +Z up); models are placed in a row
along X, noses aligned on y = 0, wheels on z = lowest point of each model. Labels show the measured length
and span of every model next to it.
"""
import os
import sys

import bpy
import mathutils

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from common import render, scene  # noqa: E402

args = sys.argv[sys.argv.index("--") + 1:]
out = args[0]
entries = [a.split("=", 1) for a in args[1:]]

bpy.ops.wm.read_factory_settings(use_empty=True)
placed = []
x_cursor = 0.0
for label, path in entries:
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=path)
    new = [o for o in bpy.data.objects if o not in before]
    roots = [o for o in new if o.parent is None]
    bpy.context.view_layer.update()
    # The glTF importer adds an "Icosphere" bone-shape mesh for skinned models: not part of the aircraft.
    for o in [o for o in new if o.type == 'MESH' and o.name.startswith("Icosphere")]:
        new.remove(o)
        bpy.data.objects.remove(o, do_unlink=True)
    roots = [o for o in new if o.parent is None]
    mn, mx = scene.world_bounds([o for o in new if o.type == 'MESH'])
    span, length, height = mx.x - mn.x, mx.y - mn.y, mx.z - mn.z
    offset = mathutils.Vector((x_cursor + span / 2 - (mn.x + mx.x) / 2, -mn.y, -mn.z))
    for r in roots:
        r.location += offset
    placed.append((label, span, length, height, x_cursor, x_cursor + span))
    print(f"COMPARE {label}: length {length:.2f} m, span {span:.2f} m, height {height:.2f} m (gear extended)")
    x_cursor += span + 8.0


def text(body, location, size=2.2):
    curve = bpy.data.curves.new(name="label", type='FONT')
    curve.body = body
    curve.size = size
    curve.align_x = 'CENTER'
    obj = bpy.data.objects.new("label", curve)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = location
    return obj


# Ground grid: 10 m squares (thin bars) under the whole row.
total_x = x_cursor
grid_mat = bpy.data.materials.new("grid")
grid_mat.diffuse_color = (0.15, 0.15, 0.15, 1)
for i in range(int(total_x // 10) + 2):
    bpy.ops.mesh.primitive_cube_add(size=1, location=(i * 10.0 - 4, 25.0, -0.05))
    o = bpy.context.object
    o.scale = (0.08, 60.0, 0.02)
    o.data.materials.append(grid_mat)
for j in range(0, 6):
    bpy.ops.mesh.primitive_cube_add(size=1, location=(total_x / 2 - 4, j * 10.0, -0.05))
    o = bpy.context.object
    o.scale = (total_x + 8, 0.08, 0.02)
    o.data.materials.append(grid_mat)

for label, span, length, height, x0, x1 in placed:
    t = text(f"{label}\n{length:.2f} m x {span:.2f} m", ((x0 + x1) / 2, length + 6.0, 0.0))
    t.rotation_euler = (0, 0, 0)

cam = render.setup('MATERIAL', resolution=(2400, 1300))
bpy.context.scene.display.shading.color_type = 'TEXTURE'
centre = mathutils.Vector((total_x / 2 - 4, 24.0, 0.0))
render.shoot(cam, f"{out}_plan.png", centre + mathutils.Vector((0, 0, 100)), centre, total_x + 12)
for o in bpy.data.objects:
    if o.name.startswith("label"):
        o.hide_render = True
side_centre = mathutils.Vector((total_x / 2 - 4, 24.0, 6.0))
render.shoot(cam, f"{out}_front.png", side_centre + mathutils.Vector((0, -150, 0)), side_centre, total_x + 12, up='Z')
