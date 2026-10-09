"""Headless verification renders (Workbench): fixed orthographic cameras, optional per-part random
colours, used by every aircraft's preview script."""
import bpy
import mathutils


def setup(color_type='MATERIAL', resolution=(1600, 1000), cavity=True, backface_culling=False):
    sc = bpy.context.scene
    sc.render.engine = 'BLENDER_WORKBENCH'
    sc.display.shading.light = 'STUDIO'
    sc.display.shading.color_type = color_type
    sc.display.shading.show_backface_culling = backface_culling
    sc.display.shading.show_cavity = cavity
    sc.render.resolution_x, sc.render.resolution_y = resolution
    sc.render.film_transparent = False
    world = sc.world or bpy.data.worlds.new("World")
    sc.world = world
    cam_data = bpy.data.cameras.new("preview_cam")
    cam = bpy.data.objects.new("preview_cam", cam_data)
    sc.collection.objects.link(cam)
    sc.camera = cam
    cam_data.type = 'ORTHO'
    cam_data.clip_end = 500
    return cam


def shoot(cam, path, position, target, scale, up='Y'):
    p, t = mathutils.Vector(position), mathutils.Vector(target)
    cam.location = p
    cam.rotation_euler = (t - p).to_track_quat('-Z', up).to_euler()
    cam.data.ortho_scale = scale
    bpy.context.scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


STATIC_PREFIXES = ("fuselage", "wing_L", "wing_R", "stabilizer", "engine_")


def color_parts(static_prefixes=STATIC_PREFIXES):
    """Per-object debug colours (use with color_type='OBJECT'): static structure in greys, every
    movable part in a distinct saturated hue."""
    import colorsys
    k = 0
    for o in sorted(bpy.data.objects, key=lambda o: o.name):
        if o.type != 'MESH':
            continue
        if o.name.startswith(static_prefixes):
            g = 0.55 if o.name.startswith(("wing_", "stabilizer")) else 0.72
            o.color = (g, g, g, 1.0)
        else:
            h = (k * 0.618033988749895) % 1.0
            r, gg, b = colorsys.hsv_to_rgb(h, 0.85, 0.95)
            o.color = (r, gg, b, 1.0)
            k += 1
