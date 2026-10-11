"""Part configuration for the Boeing E-3A Sentry (Sketchfab, Muhamad Mirza Arrafi, CC-BY-4.0).

Same approach as the KC-135R (same author, merged by material): stage 2 selects loose pieces with
regions measured on the normalised model (model space, metres, after stage 1: nose at y = 0, -X right
wing). Only RIGHT-hand (-X) parts are given; the left-hand counterpart is mirrored (x -> -x, _R -> _L).
"""
from common.islands import All, Box, Capsule, Halfspaces, Not, Slab  # noqa: F401

# ----------------------------------------------------------------------------------------------
# Published dimensions (m) and normalisation (USAF E-3 fact sheet; Boeing 707-320B airframe)
# ----------------------------------------------------------------------------------------------
OVERALL_LENGTH = 46.61
WING_SPAN = 44.42
OVERALL_HEIGHT = 12.60

FUSELAGE_MATERIALS = ("chassis_vlo.1", "chassis_vlo.3")
CENTRE_SECTION = 0.30
WIRES = dict(min_length=10.0, max_radius=0.04, end_radius=0.25, end_max_tris=80)

ROOT = "e3a"

# ----------------------------------------------------------------------------------------------
# Stage-1 corrections (fixes.py). Measured after the length scaling (model space).
# ----------------------------------------------------------------------------------------------
# Rotodome: 30 ft diameter, 6 ft thick (USAF E-3 Sentry fact sheet).
ROTODOME = dict(axis_xy=(0.0, 30.36), min_z=4.5, search_radius=5.5, diameter=9.14, thickness=1.83)
# Landing gear: the source legs are ~1 m too long (see fixes.py). The gear of each leg is one source
# mesh (Object_7 / Object_8 main, Object_9 nose; loose pieces keep the name prefix). Target: wheel
# bottoms at the fin top - 12.85 m (published 12.60 m on the ground + ~0.25 m static strut and tyre
# compression, the same allowance the KC-135R model of the same author shows) = -3.39 m.
GEAR_FIX = [
    # The leg doors hang off the struts but belong to other source meshes: pieces inside
    # `extra_boxes` follow the same leg shortening.
    dict(name="main", source_objects={"Object_7", "Object_8"}, z_top=-1.20, z_low=-3.10, shorten=0.98,
         extra_boxes=[((-3.85, 22.30, -3.30), (-3.55, 23.60, -1.30)), ((3.55, 22.30, -3.30), (3.85, 23.60, -1.30))]),
    dict(name="nose", source_objects={"Object_9"}, z_top=-1.98, z_low=-2.80, shorten=0.47,
         extra_boxes=[((-0.30, 5.55, -3.30), (0.30, 6.00, -2.10))]),
]

# ----------------------------------------------------------------------------------------------
# Wing reference height (between the skins) along the trailing-edge region, by |x| (measured).
# ----------------------------------------------------------------------------------------------
ZW_TABLE = [(2.0, -1.25), (3.0, -1.20), (6.6, -0.75), (10.3, -0.45), (13.4, -0.15), (16.6, 0.06),
            (19.5, 0.20), (23.0, 0.40)]
# Leading-edge line (plan view) and its height, by |x| (measured on the normalised model).
LE_TABLE = [(2.0, 14.94, -1.12), (4.0, 16.48, -0.92), (6.0, 18.00, -0.72), (8.0, 19.53, -0.49),
            (11.0, 21.81, -0.24), (13.0, 23.32, -0.08), (17.0, 26.35, 0.17), (19.0, 27.86, 0.28),
            (21.0, 29.38, 0.36), (21.5, 29.75, 0.39)]


def _interp(table, x, col=1):
    x = abs(x)
    for a, b in zip(table, table[1:]):
        if x <= b[0]:
            return a[col] + (b[col] - a[col]) * (x - a[0]) / (b[0] - a[0])
    a, b = table[-2], table[-1]
    return b[col] + (b[col] - a[col]) * (x - b[0]) / (b[0] - a[0])


def zw(x):
    return _interp(ZW_TABLE, x)


def te(quad, below=0.55, above=0.55):
    """Plan-view quad (hinge inboard, hinge outboard, TE outboard, TE inboard) at wing height."""
    return Slab([(x, y, zw(x)) for x, y in quad], below, above)


def krueger(x_in, x_out, depth=(0.10, 0.85), below=0.45, above=0.05):
    """Lower leading-edge band from |x| = x_in to x_out, `depth` aft of the leading edge (right wing)."""
    pts = []
    for x, d in ((x_in, depth[0]), (x_out, depth[0]), (x_out, depth[1]), (x_in, depth[1])):
        pts.append((-x, _interp(LE_TABLE, x) + d, _interp(LE_TABLE, x, 2) - 0.05))
    return Slab(pts, below, above)


# ----------------------------------------------------------------------------------------------
# Movable surfaces (right wing). Most of them are separate pieces in the source; the regions only
# have to contain the piece centres. Order matters: spoiler plates and ailerons are claimed before
# the flaps around them. `hinge`: "le" = forward edge of the selected geometry.
# ----------------------------------------------------------------------------------------------
WING_SURFACES = [
    # Spoiler plates on the upper surface (one panel ahead of each flap in the source), numbered
    # outboard -> inboard. Quads are the plate corners (hinge line first).
    dict(name="spoiler_R1", region=Slab([(-11.81, 26.23, -0.06), (-14.79, 27.78, 0.13), (-14.48, 28.39, 0.05),
                                         (-11.49, 26.86, -0.18)], 0.12, 0.12),
         hinge="le", positive="te_up"),
    dict(name="spoiler_R2", region=Slab([(-4.45, 23.47, -0.83), (-7.56, 24.51, -0.48), (-7.35, 25.20, -0.60),
                                         (-4.23, 24.18, -0.96)], 0.12, 0.12),
         hinge="le", positive="te_up"),
    # Trailing-edge surfaces: outboard (low-speed) aileron with its tab, inboard (high-speed) aileron
    # between the engines, outboard and inboard flaps.
    dict(name="aileron_R_out", region=te([(-15.00, 28.80), (-20.72, 31.55), (-20.72, 32.60), (-15.00, 29.95)]),
         hinge="le", positive="te_down", max_size=3.4),   # max_size keeps the wingtip skin and probe out
    dict(name="aileron_R_in", region=te([(-9.05, 25.80), (-11.50, 26.82), (-11.50, 28.10), (-9.05, 27.10)]),
         hinge="le", positive="te_down"),
    dict(name="flap_R_out", region=te([(-11.00, 26.55), (-15.80, 28.63), (-15.80, 29.95), (-11.00, 27.90)]),
         hinge="le", positive="te_down"),
    dict(name="flap_R_in", region=te([(-1.80, 23.85), (-9.66, 25.05), (-9.66, 27.20), (-1.80, 26.00)]),
         hinge="le", positive="te_down"),
    # Krueger leading-edge flaps (lower leading-edge strips), numbered outboard -> inboard.
    dict(name="krueger_R1", region=krueger(15.9, 21.4), hinge="le", positive="le_down"),
    dict(name="krueger_R2", region=krueger(10.25, 15.6), hinge="le", positive="le_down"),
    dict(name="krueger_R3", region=krueger(4.70, 9.75), hinge="le", positive="le_down"),
]

# Tail (both elevators from one mirrored definition; rudder on the centre line).
TAIL_SURFACES = [
    dict(name="elevator_R", region=Slab([(-0.10, 41.90, 1.45), (-7.45, 44.90, 1.75), (-7.45, 47.00, 1.75),
                                         (-0.10, 47.00, 1.45)], 0.8, 0.8),
         hinge="le", positive="te_down", mirror=True),
    dict(name="rudder", region=Slab([(0.0, 41.20, 2.0), (0.0, 42.20, 8.05), (0.0, 44.80, 8.05),
                                     (0.0, 44.80, 2.0)], 0.45, 0.45),
         hinge=("line", (0.0, 41.35, 2.10), (0.0, 42.32, 7.99)), positive="te_right", mirror=False),
]
TAIL_MATERIALS = {"elevator_l.0"}
STABILIZER_BOX = Box((-7.6, 38.5, 0.6), (7.6, 47.0, 2.2))   # what is left of the tailplane
STABILIZER_PIVOT = ((-1.0, 42.5, 1.45), (1.0, 42.5, 1.45))  # trim pivot near the rear spar [est], lateral

# ----------------------------------------------------------------------------------------------
# Engines (TF33-PW-100A in 707-320B nacelles, two fan stages). Right side: engine 3 (inboard) and
# 4 (outboard); 2 and 1 are mirrored. fan_y spans both fan stages and the spinner.
# ----------------------------------------------------------------------------------------------
ENGINES = [
    dict(number=3, mirror=2, axis_x=-10.00, axis_z=-1.76, fan_y=(17.25, 17.85), fan_r=0.80,
         nacelle=Box((-11.30, 16.40, -2.90), (-8.70, 26.20, 0.20))),
    dict(number=4, mirror=1, axis_x=-15.80, axis_z=-1.25, fan_y=(22.00, 22.60), fan_r=0.80,
         nacelle=Box((-17.10, 21.15, -2.40), (-14.50, 31.20, 0.60))),
]
ENGINE_MATERIALS = {"wings_vlo.2", "polygon_15.0"}

# ----------------------------------------------------------------------------------------------
# Landing gear. Each leg is one source mesh (name prefix), so no region is needed. Wheels are found
# automatically (round pieces); strut_lower = pieces below `split_z`; the trunnion pivot is measured.
# The 707 main gear swings inboard into the fuselage, the nose gear forward.
# ----------------------------------------------------------------------------------------------
GEAR = [
    dict(id="main_R", source="Object_7", split_z=-2.45, pivot=(-3.26, 23.28, -1.30), axis=(0, 1, 0),
         positive="inboard_R", extra=Box((-3.85, 22.30, -2.40), (-3.55, 23.60, -1.30))),
    dict(id="main_L", source="Object_8", split_z=-2.45, pivot=(3.26, 23.28, -1.30), axis=(0, 1, 0),
         positive="inboard_L", extra=Box((3.55, 22.30, -2.40), (3.85, 23.60, -1.30))),
    dict(id="nose", source="Object_9", split_z=-2.40, pivot=(0.0, 5.30, -2.00), axis=(1, 0, 0),
         positive="forward", extra=Box((-0.30, 5.55, -3.00), (0.30, 6.00, -2.00))),
]
# Doors (hinge line along the outer edge, positive = open, swinging down). The hinge height is read
# from the door geometry (vertices at the outer edge).
FUSELAGE_DOORS = [
    dict(name="door_main_R", box=Box((-1.60, 21.45, -2.60), (-0.30, 24.95, -1.80)), positive="down", mirror=True),
    dict(name="door_nose_R", box=Box((-0.48, 3.25, -2.20), (0.02, 4.62, -1.70)), positive="down", mirror=True),
]

# ----------------------------------------------------------------------------------------------
# Rotodome: one node turning about the vertical axis through its centre (struts stay on the fuselage).
# ----------------------------------------------------------------------------------------------
ROTODOME_REGION = dict(axis_xy=(0.0, 30.36), min_z=5.6, radius=4.75)

# ----------------------------------------------------------------------------------------------
# Static structure and rig
# ----------------------------------------------------------------------------------------------
SIDE_OF_BODY = 1.95
WING_BOX = Box((-23.0, 13.0, -2.9), (-SIDE_OF_BODY, 36.0, 1.2))
WING_MATERIALS = {"wings_vlo.0", "wings_vlo.1"}
WING_SKIN_MIN_SIZE = 3.5   # wing pieces larger than this (m) are skins, claimed before leftovers are absorbed
TIP_STATION = 21.9
RIG_SEGMENTS = 10

# Display families for the PBR clean-up (by source material name).
MATERIAL_FAMILY = {
    "glass": "glass", "interior.1": "interior",
}
GLASS_ALPHA = 0.6
PBR = {"paint": (0.0, 0.55), "glass": (0.0, 0.05), "interior": (0.0, 0.8), "metal": (0.7, 0.35),
       "rubber": (0.0, 0.92), "lens": (0.0, 0.08)}
