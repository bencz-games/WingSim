"""Part configuration for the Boeing KC-135R Stratotanker (Sketchfab, Muhamad Mirza Arrafi, CC-BY-4.0).

The source is merged by material (8 meshes, 7 textured materials) but most parts survive as loose
pieces, so stage 2 selects parts with regions measured on the normalised model (model space, metres,
after stage 1: nose at y = 0, -X right wing). Only RIGHT-hand (-X) parts are given; `mirror=True`
creates the left-hand counterpart (x -> -x, `_R` -> `_L`).

Region helpers (see common/islands.py):
  te(...)      planar quad in plan view, z from the wing reference line, thick band (flaps, ailerons)
  upper(...)   planar quad lifted onto the upper wing surface, thin band (spoiler plates)
"""
from common.islands import All, Box, Capsule, Halfspaces, Not, Slab  # noqa: F401

# ----------------------------------------------------------------------------------------------
# Published dimensions (m) and normalisation
# ----------------------------------------------------------------------------------------------
OVERALL_LENGTH = 41.53
WING_SPAN = 39.88
OVERALL_HEIGHT = 12.70

FUSELAGE_MATERIAL = "material"
CENTRE_SECTION = 0.45
WIRES = dict(min_length=10.0, max_radius=0.04, end_radius=0.25, end_max_tris=80)

ROOT = "kc135r"


def zw(x):
    """Wing reference height (between the skins) at spanwise station x (dihedral ~7 deg)."""
    return -1.0 + 0.12 * (abs(x) - 4.8)


def te(quad, below=0.45, above=0.45):
    """Plan-view quad (hinge inboard, hinge outboard, TE outboard, TE inboard) at wing height."""
    return Slab([(x, y, zw(x)) for x, y in quad], below, above)


# ----------------------------------------------------------------------------------------------
# Movable surfaces (right wing). `hinge`: "le" = forward edge of the selected geometry.
# Order matters: spoiler plates are claimed before the flaps underneath them.
# ----------------------------------------------------------------------------------------------
WING_SURFACES = [
    # Spoiler plates on the upper surface, numbered outboard -> inboard.
    dict(name="spoiler_R1", upper=[(-15.00, 23.50), (-16.05, 24.00), (-15.67, 24.62), (-14.74, 24.12)],
         hinge="le", positive="te_up"),
    dict(name="spoiler_R2", upper=[(-12.00, 22.03), (-15.00, 23.50), (-14.74, 24.12), (-11.68, 22.68)],
         hinge="le", positive="te_up"),
    # Inboard spoiler. (A second inboard plate region, outboard of this one, only ever caught a 4-triangle
    # sliver whose "hinge" ran chordwise; it is left on the wing.)
    dict(name="spoiler_R3", upper=[(-4.47, 19.38), (-6.03, 19.92), (-5.95, 20.60), (-4.22, 20.06)],
         hinge="le", positive="te_up"),
    # Trailing-edge surfaces.
    dict(name="aileron_R_out", region=te([(-15.30, 24.50), (-20.85, 27.05), (-20.85, 28.30), (-15.25, 25.75)]),
         hinge="le", positive="te_down"),
    dict(name="aileron_R_in", region=te([(-9.58, 21.65), (-11.75, 22.62), (-11.30, 23.70), (-9.22, 22.75)]),
         hinge="le", positive="te_down"),
    dict(name="flap_R_out", region=te([(-11.80, 21.80), (-15.95, 23.80), (-15.30, 25.70), (-11.20, 23.65)]),
         hinge="le", positive="te_down"),
    dict(name="flap_R_in", region=te([(-3.95, 19.10), (-9.80, 20.80), (-9.20, 22.80), (-3.95, 21.00)]),
         hinge="le", positive="te_down"),
]

# Tail (both elevators from one mirrored definition; rudder on the centre line).
TAIL_SURFACES = [
    dict(name="elevator_R", region=Slab([(-0.15, 37.70, 1.45), (-7.40, 40.70, 1.45), (-7.40, 41.70, 1.45),
                                         (-0.15, 39.40, 1.45)], 0.7, 0.7),
         hinge="le", positive="te_down", mirror=True),
    dict(name="rudder", region=Slab([(0.0, 36.55, 2.2), (0.0, 38.30, 8.05), (0.0, 39.80, 8.05),
                                     (0.0, 38.60, 2.2)], 0.5, 0.5),
         hinge=("line", (0.0, 36.67, 2.07), (0.0, 38.40, 7.98)), positive="te_right", mirror=False),
]
STABILIZER_BOX = Box((-7.6, 34.0, 0.4), (7.6, 41.8, 2.6))   # what is left of the tailplane
STABILIZER_PIVOT = ((-1.0, 37.4, 1.45), (1.0, 37.4, 1.45))  # trim pivot near the rear spar, lateral

# ----------------------------------------------------------------------------------------------
# Engines (CFM56 / F108). Right side: engine 3 (inboard) and 4 (outboard); 2 and 1 are mirrored.
# The KC-135R has no thrust reversers, so none are modelled or created.
# ----------------------------------------------------------------------------------------------
ENGINES = [
    dict(number=3, mirror=2, axis_x=-10.08, axis_z=-1.48, fan_y=(13.75, 15.15), fan_r=0.93,
         nacelle=Box((-11.45, 13.0, -2.75), (-8.70, 21.2, 0.25))),
    dict(number=4, mirror=1, axis_x=-15.99, axis_z=-0.86, fan_y=(18.05, 19.45), fan_r=0.93,
         nacelle=Box((-17.40, 17.4, -2.15), (-14.60, 25.4, 0.80))),
]
ENGINE_MATERIALS = {"Detail"}

# ----------------------------------------------------------------------------------------------
# Landing gear. Wheels are found automatically (round pieces); strut_lower = pieces below `split_z`.
# ----------------------------------------------------------------------------------------------
GEAR = [
    dict(id="main_R", mirror="main_L", box=Box((-4.95, 17.4, -3.6), (-1.55, 21.0, -1.10)),
         split_z=-2.38, pivot=(-3.49, 19.12, -1.22), axis=(0, 1, 0), positive="inboard_R",
         doors=[
             # Wing-root door closing the leg slot (hinged along its inboard edge, opens downward).
             dict(name="door_gear_R", box=Box((-3.75, 18.1, -1.70), (-1.85, 20.1, -1.10)),
                  hinge=((-1.95, 18.2, -1.62), (-1.95, 20.0, -1.62)), positive="down"),
             # Small fairing door fixed to the leg.
             dict(name="door_leg_R", box=Box((-4.95, 18.3, -2.25), (-3.80, 19.6, -1.85)))]),
    dict(id="nose", mirror=None, box=Box((-0.48, 3.9, -3.6), (0.48, 6.1, -1.45)),
         split_z=-2.55, pivot=(0.0, 4.75, -1.60), axis=(1, 0, 0), positive="forward", doors=[]),
]
# Doors on the fuselage (hinge line along the outer edge, positive = open, swinging down).
FUSELAGE_DOORS = [
    dict(name="door_main_R", box=Box((-1.50, 17.4, -2.45), (-0.50, 20.8, -1.95)),
         hinge=((-1.47, 17.58, -2.18), (-1.47, 20.67, -2.18)), positive="down", mirror=True),
    dict(name="door_nose_R", box=Box((-0.46, 3.05, -2.15), (-0.01, 4.35, -1.65)),
         hinge=((-0.43, 3.15, -1.85), (-0.43, 4.30, -1.85)), positive="down", mirror=True),
]

# ----------------------------------------------------------------------------------------------
# Flying refuelling boom. Pivot at the front of the boom shroud; boom axis from the inner tube.
# ----------------------------------------------------------------------------------------------
BOOM = dict(
    pivot=(0.0, 31.60, -1.00),
    axis=((0.0, 33.58, -0.75), (0.0, 41.06, 1.11)),
    capsule_r=0.40,                       # boom body: pieces entirely within this distance of the axis
    y_range=(31.58, 41.45),
    telescope_t=7.5,                      # station along the axis where the outer tube ends (m from axis start)
    telescope_islands_r=0.12,             # inner telescoping tubes: thin pieces centred on the axis
    ruddevator=Box((-1.30, 40.1, 0.55), (-0.10, 40.95, 1.45)),
    max_extension=5.8,
)

# ----------------------------------------------------------------------------------------------
# Static structure and rig
# ----------------------------------------------------------------------------------------------
SIDE_OF_BODY = 2.05
WING_BOX = Box((-23.0, 8.0, -2.6), (-SIDE_OF_BODY, 30.0, 1.8))
WING_MATERIALS = {"wings"}
RIG_SEGMENTS = 10

# Span correction (common/planform.py). After scaling to the published length the source wing tips are at
# |x| = 22.213 (span 44.43 m) while the fuselage, the chords and the planform area match the published data:
# the trapezoidal reference area measured on the source is 252 m² against 226.0 m² (2,433 ft², USAF fact
# sheet) and the span 11 % too long, i.e. a span-only error. Mapping |x| outboard of the side of body by
# K = (19.94 - 2.05) / (22.213 - 2.05) = 0.8873 gives span 39.88 m, area 226 m², c/4 sweep 36° (pub. 35°)
# and dihedral 7.0° (pub. 7°). Engines (with pylons) and the main gear are moved rigidly with the wing point
# they hang from (no oval nacelles or wheels). Region coordinates in this file are measured BEFORE the
# correction; everything stage 3 and the package read is after it.
SOURCE_SEMISPAN = 22.213
SPAN_FACTOR = (0.5 * WING_SPAN - SIDE_OF_BODY) / (SOURCE_SEMISPAN - SIDE_OF_BODY)
TIP_STATION = SIDE_OF_BODY + (21.6 - SIDE_OF_BODY) * SPAN_FACTOR   # rig: last regular bone (source 21.6)

TWO_SIDED = ()  # materials stay double-sided (the source relies on it); nothing to duplicate

# Display families for the PBR clean-up (by source material name).
MATERIAL_FAMILY = {
    "glass": "glass", "cockpit": "interior", "Dashboard": "interior",
    "material": "paint", "material_5": "paint", "wings": "paint", "Detail": "paint",
}
GLASS_ALPHA = 0.6   # the source glass is 60 % opaque (baseColorFactor alpha)
PBR = {"paint": (0.0, 0.55), "glass": (0.0, 0.05), "interior": (0.0, 0.8), "metal": (0.7, 0.35),
       "rubber": (0.0, 0.92), "lens": (0.0, 0.08)}
