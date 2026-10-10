"""Photographic verification renders (Cycles): physical sky + sun, perspective cameras, a ground
plane, and a filmic tone map applied in Python.

The tone map is done here (ACES fitted curve on the linear EXR) because Blender builds whose
OpenColorIO config fails to load fall back to the clipping "Standard" view transform, which makes
any sunlit white surface look blown out and flat.
"""
import math
import os

import bpy
import mathutils
import numpy as np


def _gpu_works():
    """Renders an 8x8 frame: distro builds often list a CUDA device but ship no kernels for it
    (and have no nvcc to compile them), which only shows up as a render error."""
    sc = bpy.context.scene
    saved = (sc.render.resolution_x, sc.render.resolution_y, sc.render.resolution_percentage,
             sc.cycles.samples, sc.render.filepath)
    sc.render.resolution_x = sc.render.resolution_y = 8
    sc.render.resolution_percentage = 100
    sc.cycles.samples = 1
    cam = sc.camera
    if cam is None:
        sc.camera = bpy.data.objects.new("gpu_probe_cam", bpy.data.cameras.new("gpu_probe_cam"))
        sc.collection.objects.link(sc.camera)
    try:
        bpy.ops.render.render(write_still=False)
        ok = True
    except RuntimeError:
        ok = False
    finally:
        if cam is None:
            bpy.data.objects.remove(sc.camera, do_unlink=True)
            sc.camera = None
        (sc.render.resolution_x, sc.render.resolution_y, sc.render.resolution_percentage,
         sc.cycles.samples, sc.render.filepath) = saved
    return ok


def use_gpu(prefer=None):
    """Cycles on OptiX/CUDA/HIP/Metal/oneAPI when a device exists and actually renders, else CPU.
    `WINGSIM_CYCLES_DEVICE=CPU` forces the CPU. Returns the device type used."""
    sc = bpy.context.scene
    sc.render.engine = 'CYCLES'
    sc.cycles.device = 'CPU'
    if prefer is None:
        prefer = os.environ.get("WINGSIM_CYCLES_DEVICE", "GPU").upper() != "CPU"
    if not prefer:
        return 'CPU'
    prefs = bpy.context.preferences.addons['cycles'].preferences
    for kind in ('OPTIX', 'CUDA', 'HIP', 'METAL', 'ONEAPI'):
        try:
            prefs.compute_device_type = kind
        except TypeError:
            continue
        prefs.get_devices()
        if not any(d.type == kind for d in prefs.devices):
            continue
        for d in prefs.devices:
            d.use = d.type == kind
        sc.cycles.device = 'GPU'
        if _gpu_works():
            return kind
        sc.cycles.device = 'CPU'
    return 'CPU'


def sky(sun_elevation_deg=58.0, sun_azimuth_deg=135.0, sun_strength=4.0, sky_strength=0.35,
        altitude=0.0, air=1.0, dust=1.0, ozone=1.0):
    """Physical sky (multiple scattering when available) for the ambient term and a separate sun lamp
    with the real 0.53 deg disc for crisp shadows. Azimuth is measured in model space from -Y (nose)
    towards -X (right wing), i.e. 0 = sun ahead of the aircraft."""
    sc = bpy.context.scene
    world = bpy.data.worlds.new("lookdev_sky")
    world.use_nodes = True
    nt = world.node_tree
    nt.nodes.clear()
    out = nt.nodes.new("ShaderNodeOutputWorld")
    bg = nt.nodes.new("ShaderNodeBackground")
    tex = nt.nodes.new("ShaderNodeTexSky")
    types = [i.identifier for i in tex.bl_rna.properties['sky_type'].enum_items]
    tex.sky_type = next(t for t in ('MULTIPLE_SCATTERING', 'NISHITA', 'HOSEK_WILKIE') if t in types)
    if hasattr(tex, "sun_disc"):
        tex.sun_disc = False
    elev, azi = math.radians(sun_elevation_deg), math.radians(sun_azimuth_deg)
    # Sky texture: +Y is "north"; rotation measured from +Y. Our azimuth is from -Y (nose).
    for attr, val in (("sun_elevation", elev), ("sun_rotation", azi + math.pi), ("altitude", altitude),
                      ("air_density", air), ("aerosol_density", dust), ("dust_density", dust),
                      ("ozone_density", ozone)):
        if hasattr(tex, attr):
            setattr(tex, attr, val)
    bg.inputs["Strength"].default_value = sky_strength
    nt.links.new(tex.outputs["Color"], bg.inputs["Color"])
    nt.links.new(bg.outputs["Background"], out.inputs["Surface"])
    sc.world = world

    sun_data = bpy.data.lights.new("lookdev_sun", 'SUN')
    sun_data.energy = sun_strength
    sun_data.angle = math.radians(0.53)
    sun_data.color = (1.0, 0.97, 0.92)
    sun = bpy.data.objects.new("lookdev_sun", sun_data)
    sc.collection.objects.link(sun)
    # Unit vector towards the sun; a sun lamp shines along its local -Z, i.e. away from the sun.
    s = mathutils.Vector((-math.sin(azi) * math.cos(elev), -math.cos(azi) * math.cos(elev), math.sin(elev)))
    sun.rotation_euler = (-s).to_track_quat('-Z', 'Y').to_euler()
    return world, sun


def ground(z, size=400.0, color=(0.22, 0.21, 0.2), roughness=0.85):
    """Large concrete-coloured plane under the wheels (contact shadows and bounce light)."""
    me = bpy.data.meshes.new("lookdev_ground")
    s = size / 2
    me.from_pydata([(-s, -s + 20, z), (s, -s + 20, z), (s, s + 20, z), (-s, s + 20, z)], [], [(0, 1, 2, 3)])
    ob = bpy.data.objects.new("lookdev_ground", me)
    bpy.context.scene.collection.objects.link(ob)
    mat = bpy.data.materials.new("lookdev_ground")
    mat.use_nodes = True
    b = mat.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*color, 1.0)
    b.inputs["Roughness"].default_value = roughness
    me.materials.append(mat)
    return ob


def emulate_backface_culling():
    """Cycles ignores the material backface-culling flag that the runtime rasteriser honours. The
    SketchUp-derived meshes carry inward-facing duplicates of their skin (black "interior" faces at
    the same position), so without this Cycles shows a mottled mix of both. Rays reaching a culled
    material from behind pass through it instead."""
    for mat in bpy.data.materials:
        if not mat.use_backface_culling or not mat.use_nodes or mat.get("lookdev_culled"):
            continue
        nt = mat.node_tree
        out = next((n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL' and n.is_active_output), None)
        if out is None or not out.inputs["Surface"].links:
            continue
        surface = out.inputs["Surface"].links[0].from_socket
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        transp = nt.nodes.new("ShaderNodeBsdfTransparent")
        mix = nt.nodes.new("ShaderNodeMixShader")
        nt.links.new(geo.outputs["Backfacing"], mix.inputs["Fac"])
        nt.links.new(surface, mix.inputs[1])
        nt.links.new(transp.outputs["BSDF"], mix.inputs[2])
        nt.links.new(mix.outputs["Shader"], out.inputs["Surface"])
        mat["lookdev_culled"] = True


def camera(lens_mm=50.0):
    sc = bpy.context.scene
    data = bpy.data.cameras.new("lookdev_cam")
    data.lens = lens_mm
    data.clip_start, data.clip_end = 0.1, 2000.0
    data.sensor_width = 36.0
    cam = bpy.data.objects.new("lookdev_cam", data)
    sc.collection.objects.link(cam)
    sc.camera = cam
    return cam


def aces(x):
    """Narkowicz's ACES filmic fit (input pre-exposed, linear) -> display-referred [0, 1]."""
    a, b, c, d, e = 2.51, 0.03, 2.43, 0.59, 0.14
    return np.clip((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0)


def to_srgb(x):
    return np.where(x <= 0.0031308, 12.92 * x, 1.055 * np.power(np.maximum(x, 1e-9), 1 / 2.4) - 0.055)


def shoot(cam, path_png, position, target, lens_mm=50.0, exposure=1.0, keep_exr=False):
    """Renders a linear EXR, tone-maps it (ACES fit + sRGB) and writes `path_png`."""
    sc = bpy.context.scene
    p, t = mathutils.Vector(position), mathutils.Vector(target)
    cam.location = p
    cam.rotation_euler = (t - p).to_track_quat('-Z', 'Y').to_euler()
    cam.data.lens = lens_mm
    sc.view_settings.view_transform = 'Standard'
    sc.view_settings.exposure = 0.0
    sc.render.image_settings.file_format = 'OPEN_EXR'
    sc.render.image_settings.color_depth = '32'
    exr = os.path.splitext(path_png)[0] + ".exr"
    sc.render.filepath = exr
    bpy.ops.render.render(write_still=True)
    img = bpy.data.images.load(exr)
    img.colorspace_settings.name = 'Non-Color'
    w, h = img.size
    px = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(px)
    px = px.reshape(h, w, 4)
    lum = px[..., :3].mean(axis=2)
    print(f"LOOKDEV stats p50={np.percentile(lum, 50):.3f} p90={np.percentile(lum, 90):.3f} p99={np.percentile(lum, 99):.3f} top_row={lum[:h // 10].mean():.3f}")
    rgb = to_srgb(aces(px[..., :3] * exposure))
    px[..., :3] = rgb
    px[..., 3] = 1.0
    out = bpy.data.images.new(os.path.basename(path_png), w, h, alpha=False, float_buffer=False)  # 8-bit PNG
    out.colorspace_settings.name = 'Non-Color'
    out.pixels.foreach_set(px.ravel())
    out.filepath_raw = path_png
    out.file_format = 'PNG'
    out.save()
    bpy.data.images.remove(img)
    bpy.data.images.remove(out)
    if not keep_exr:
        os.remove(exr)
    print(f"LOOKDEV {path_png}")
