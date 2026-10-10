"""Surface description of the Boeing 737 MAX 8: texture atlases, physical material roles and the
rules that give every face of the SketchUp-derived model its role.

Material values (linear base colour, GGX roughness, metalness) — sources and reasoning:
* Airline topcoat (polyurethane, e.g. Aerodur/Desothane HS): >= 85-90 GU at 60 deg when new,
  slightly duller after months in service -> roughness ~0.30 dielectric (F0 0.04).
* Boeing wing/stabiliser grey (BAC 707 grey, BMS 10-60 enamel): semi-gloss, weathers quickly ->
  roughness ~0.42. Colour approximated as sRGB #B5B8BB.
* Bare/clad aluminium leading edges and the inlet lip: F0 (0.913, 0.922, 0.924) linear
  (physicallybased.info "Aluminum"), polished lip ~0.15, eroded leading edges ~0.26.
* Chrome-plated oleo pistons: F0 (0.550, 0.556, 0.554) linear, roughness ~0.08.
* Tyre rubber: albedo ~0.02-0.03, roughness ~0.85-0.9.
* Hot-section metal (Inconel nozzle and plug, heat tinted): metallic, darkened F0, roughness ~0.5.
* Composite fan blades (LEAP 3D-woven carbon): dark, dielectric, roughness ~0.3.
Glass and light lenses keep their source opacity and route to the renderer's blended glass path.
"""
import math

# ----------------------------------------------------------------------------------------------
# Atlases: (texture size of colour + normal, ORM size). Objects are matched by name prefix.
# ----------------------------------------------------------------------------------------------
ATLASES = {
    "fuselage": dict(size=4096, orm=2048, prefixes=("fuselage", "rudder", "door_nose_", "door_main_"),
                     chunk={"fuselage": 8.0}),
    "wing": dict(size=4096, orm=2048, prefixes=("wing_L", "wing_R", "stabilizer", "elevator_", "slat_", "krueger_",
                                               "spoiler_", "aileron_", "flap_")),
    "engine": dict(size=2048, orm=1024, prefixes=("engine_", "fan_", "reverser_")),
    "gear": dict(size=2048, orm=1024, prefixes=("gear_", "strut_lower_", "wheel_", "door_strut_")),
    # Inside of the hull (flight deck and cabin seen from the cockpit camera and through windows):
    # occlusion only, as sky visibility (long AO distance) so the interior is not lit like the
    # outside. Its faces share the lightmap UV layer with the fuselage atlas but sample their own map.
    "cabin": dict(size=2048, orm=2048, prefixes=(), roles=("interior",), maps=("orm",), ao_distance=60.0),
}
ATLAS_INDEX = {a: i for i, a in enumerate(ATLASES)}


def atlas_of(name):
    for atlas, a in ATLASES.items():
        if a["prefixes"] and name.startswith(a["prefixes"]):
            return atlas
    return None


def face_atlas(obj_atlas, role):
    """Atlas of one face: role-based atlases (the cabin) take precedence over the object's."""
    for atlas, a in ATLASES.items():
        if role in a.get("roles", ()):
            return atlas
    return obj_atlas


def srgb(r, g, b):
    f = lambda c: c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4
    return (f(r), f(g), f(b))


ALUMINIUM = (0.913, 0.922, 0.924)
BAC707 = srgb(0.71, 0.72, 0.73)

# role -> physical parameters. `color` overrides the source colour; `textured=False` roles get no
# texture maps; `blend` keeps the source opacity (glass path); `emissive` is the light colour of a
# lens (placeholder: the runtime scales it by the light's state/intensity).
ROLES = {
    "paint_gloss": dict(metallic=0.0, roughness=0.30),
    "paint_grey": dict(metallic=0.0, roughness=0.42, color=BAC707),
    "paint_satin": dict(metallic=0.0, roughness=0.48),
    "window_black": dict(metallic=0.0, roughness=0.06),
    "aluminium_bare": dict(metallic=1.0, roughness=0.26, color=ALUMINIUM),
    "aluminium_polished": dict(metallic=1.0, roughness=0.15, color=ALUMINIUM),
    "aluminium_satin": dict(metallic=1.0, roughness=0.36, color=tuple(c * 0.96 for c in ALUMINIUM)),
    "engine_liner": dict(metallic=0.0, roughness=0.62, color=(0.075, 0.076, 0.08)),
    "exhaust_metal": dict(metallic=1.0, roughness=0.50, color=(0.36, 0.33, 0.30)),
    "fan_blade": dict(metallic=0.0, roughness=0.32, color=(0.032, 0.033, 0.036)),
    "chrome": dict(metallic=1.0, roughness=0.08, color=(0.550, 0.556, 0.554)),
    "brake_metal": dict(metallic=1.0, roughness=0.55, color=(0.30, 0.29, 0.28)),
    "rubber": dict(metallic=0.0, roughness=0.88, color=(0.026, 0.026, 0.027)),
    "interior": dict(metallic=0.0, roughness=0.90),
    "glass": dict(metallic=0.0, roughness=0.03, textured=False, blend=True),
    "glass_light": dict(metallic=0.0, roughness=0.03, textured=False, blend=True),
    "lens_nav_red": dict(metallic=0.0, roughness=0.05, textured=False, blend=True, color=(0.55, 0.02, 0.015),
                         emissive=(1.0, 0.03, 0.01), light="nav_left"),
    "lens_nav_green": dict(metallic=0.0, roughness=0.05, textured=False, blend=True, color=(0.02, 0.45, 0.12),
                           emissive=(0.02, 1.0, 0.25), light="nav_right"),
    "lens_nav_white": dict(metallic=0.0, roughness=0.05, textured=False, color=(0.85, 0.85, 0.82),
                           emissive=(1.0, 0.95, 0.85), light="nav_tail"),
    "lens_beacon": dict(metallic=0.0, roughness=0.10, textured=False, color=(0.5, 0.01, 0.01),
                        emissive=(1.0, 0.02, 0.0), light="beacon"),
}
ROLE_INDEX = {r: i for i, r in enumerate(ROLES)}

# Roughness textures are multipliers of the material factor (glTF: roughness = factor * G). The
# factor carries the role's nominal value times this headroom, so weathering can make a surface up
# to 30 % rougher than nominal and still fit in the texture; a renderer that ignores textures sees
# a value only slightly above nominal.
ROUGHNESS_HEADROOM = 1.3


def roughness_factor(role):
    return min(1.0, ROLES[role]["roughness"] * ROUGHNESS_HEADROOM)

GEAR_PREFIXES = ("gear_", "strut_lower_", "wheel_", "door_strut_")


def engine_frame(obj):
    """(axis x, axis z, inlet front y) of the engine a nacelle/fan/reverser part belongs to: stage 2
    puts the engine_<side> origin on the fan axis at the inlet front."""
    import bpy
    t = bpy.data.objects[f"engine_{obj.name[-1]}"].matrix_world.translation
    return t.x, t.z, t.y


def face_role(obj, mat_name, family, c, n, ymax):
    """Role of one face. `c`, `n`: world centre and normal, `ymax`: aftmost vertex y (ring-shaped
    boundaries follow mesh rings instead of zig-zagging through triangle strips); `family`: stage 3
    material family."""
    name = obj.name
    if family == "interior":
        return "interior"
    if family == "lens" or mat_name.startswith("lens_"):
        return "lens_nav_white"
    if family == "glass":
        if name.startswith("wing_"):
            if mat_name == "glass_383838":  # wing-tip leading edge: forward position light
                return "lens_nav_red" if name == "wing_L" else "lens_nav_green"
            return "glass_light"            # wing-root landing/turn-off light covers
        return "glass"
    if mat_name == "paint_990000":          # red anti-collision beacons, top and bottom
        return "lens_beacon"
    if family == "rubber":
        return "rubber"

    if name.startswith(("engine_", "reverser_", "fan_")):
        ax, az, front = engine_frame(obj)
        r = math.hypot(c.x - ax, c.z - az)
        if name.startswith("fan_"):
            return "fan_blade" if family == "metal" else "paint_gloss"
        if ymax - front < 0.40:             # inlet lip: highlight and the curl into the inlet
            return "aluminium_polished"
        if c.y > 17.55 and r < 0.75:        # primary nozzle and plug
            return "exhaust_metal"
        if mat_name == "paint_050505":      # core nozzle region
            return "exhaust_metal"
        if family == "metal":               # inner barrel / bypass duct (back faces of the cowls)
            return "engine_liner"
        if c.y > 16.2 and r < 0.95:         # core cowl
            return "paint_satin"
        return "paint_gloss"

    if name.startswith(GEAR_PREFIXES):
        if mat_name == "metal_b8b8b8":
            return "chrome"
        if mat_name == "paint_141414" and name.startswith("wheel_"):
            return "brake_metal"
        return "paint_satin"

    if mat_name == "metal_b8b8b8":
        return "chrome"
    if family == "metal":
        return "aluminium_satin"
    if mat_name == "paint_b3b3b3":
        forward = -n.y
        if name.startswith("slat_") and forward > 0.55:
            return "aluminium_bare"
        if name == "stabilizer" and forward > 0.5:
            return "aluminium_bare"
        return "paint_grey"
    if mat_name == "paint_050505":
        return "window_black" if name == "fuselage" else "paint_satin"
    return "paint_gloss"
