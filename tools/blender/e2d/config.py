"""Part configuration for the Grumman E-2D Advanced Hawkeye (Sketchfab "Grumman E-2D Advanced Hawkeye",
Muhamad Mirza Arrafi, CC-BY-4.0).

Pipeline (tools/blender/e2d/build.sh runs everything; intermediates in assets/.../work, git-ignored):
  stage1_normalize.py  import, weld, split into loose pieces, scale to the published length (17.60 m), model
                       space, remove the HF antenna wires, part-wise size corrections (e2d_fix.py), dimension
                       report (published vs model).
  stage2_parts.py      named parts: props, rotodome, flaps/ailerons, elevators, rudders, wing fold panels, gear
                       legs/struts/wheels/doors, tail hook; hinge frames; hierarchy.
  stage3_rig_export.py PBR materials (source textures kept), glTF export -> data/aircraft/e2d/model/model.glb.
  preview_pose.py      verification renders (neutral, deflected, gear, folded).

The source is merged by material into 4 meshes (01 = fuselage, wings, tail and props; 02 = nacelles, gear,
rotodome, tail surfaces; 03/04 = cockpit and small details), already nose -Y / up +Z / left wing +X. It splits
into ~8 600 loose pieces; almost every movable surface is a separate piece, so parts are selected with
regions measured on the normalised model (model space, metres, Blender axes: -Y forward, +Z up, -X right
wing). Only RIGHT-hand (-X) parts are given; mirrored parts swap x -> -x and _R -> _L.

Size (published data):
  length 17.60 m, span 24.56 m, height 5.58 m, rotodome 7.32 m (24 ft): Northrop Grumman / USN fact file,
  Revell kit 04012 data sheet; wheel track 5.93 m, wheelbase 7.06 m (FAS DOD-101 E-2 table); folded width
  8.94 m (29 ft 4 in); propeller diameter 4.11 m (NP2000, 13.5 ft).
Measured after scaling to the length (x0.18109): span 23.81 m (-3.1 %), rotodome 7.20 m (-1.7 %), props
3.70 m (-10 %), track 5.88 m (-0.9 %), wheelbase 7.13 m (+1.0 %). Corrections (e2d_fix.py): props scaled
uniformly about their hubs, rotodome scaled uniformly about its centre, outer wing panels stretched spanwise
outboard of the fold joint (|x| 3.72 m). Nacelles, inner wing, gear and fuselage are untouched.
"""
from common.islands import All, Box, Capsule, Halfspaces, Not, Slab  # noqa: F401

# ----------------------------------------------------------------------------------------------
# Published dimensions (m) and normalisation
# ----------------------------------------------------------------------------------------------
OVERALL_LENGTH = 17.60
WING_SPAN = 24.56
OVERALL_HEIGHT = 5.58
PUBLISHED = dict(length=17.60, span=24.56, height=5.58, rotodome_diameter=7.32, prop_diameter=4.11,
                 track=5.93, wheelbase=7.06, folded_width=8.94)

FUSELAGE_MATERIAL = "01___Default"
CENTRE_SECTION = 0.12          # cross-section through the cockpit for the centre line
# HF antenna wires (fuselage spine -> outer fins): long, thin, few triangles, near the centre line.
WIRES = dict(min_length=4.0, max_radius=0.12, max_tris=12, max_abs_x=3.5)

ROOT = "e2d"

# ----------------------------------------------------------------------------------------------
# Size corrections (stage 1, after scaling)
# ----------------------------------------------------------------------------------------------
PROP = dict(hub_x=3.20, hub_z=0.87, disc_y=4.915, y_range=(4.0, 5.115), capture_radius=1.95, diameter=4.11)
ROTODOME = dict(centre_y=10.30, centre_z=3.31, min_z=2.86, capture_radius=3.75, diameter=7.32)
OUTER_WING = dict(fold_x=3.72, y_range=(6.5, 10.6), z_range=(0.5, 1.8))

# Report helpers: wheel boxes (by piece centre), fuselage station, tail box.
GEAR_REPORT = {
    "nose": ((-0.40, 1.10, -2.30), (0.40, 1.80, -1.55), 500),
    "main_L": ((2.75, 8.10, -2.30), (3.10, 9.10, -1.30), 500),
    "main_R": ((-3.10, 8.10, -2.30), (-2.75, 9.10, -1.30), 500),
}
FUSELAGE_STATION = 2.5
TAIL_REPORT_BOX = ((-4.6, 15.0, -0.5), (4.6, 17.7, 3.5))

# ----------------------------------------------------------------------------------------------
# Stage 2: parts (right-hand side; mirrored x -> -x, _R -> _L). Boxes select loose pieces by centre.
# Measured on work/stage1.blend (after the corrections above).
# ----------------------------------------------------------------------------------------------
MAT_SKIN = {"01___Default"}          # fuselage, wings, tail-plane skins, props, flaps, ailerons
MAT_PARTS = {"02___Default"}         # nacelles, gear, rotodome, fins, rudders, elevators, hook

# Propellers (stage-1 tag e2d_group = prop_1 / prop_2): hub centre and disc plane. prop_1 = left (+X).
PROP_HUB = dict(x=3.20, y=4.915, z=0.87)

# Rotodome (stage-1 tag e2d_group = rotodome): rotates about the vertical axis through its centre.
ROTODOME_AXIS = dict(x=0.0, y=10.296, z=3.31)

# Trailing-edge surfaces of the right wing (material 01). flap_in: fuselage -> nacelle (inner wing, fixed),
# flap_out: fold joint -> |x| 6.85 and aileron: |x| 6.85 -> 12.0 (both on the folding outer panel).
WING_SURFACES = [
    dict(name="flap_R_in", box=Box((-3.90, 9.00, 0.70), (-0.80, 10.50, 1.30)), positive="te_down"),
    dict(name="flap_R_out", box=Box((-6.95, 8.80, 0.85), (-3.40, 10.25, 1.40)), positive="te_down"),
    dict(name="aileron_R", box=Box((-12.05, 8.85, 0.95), (-6.80, 10.05, 1.55)), positive="te_down"),
]

# Elevator (one per side, aft of the hinge at y 16.74; tail-plane dihedral 11.6 deg).
ELEVATOR_R = Slab([(-0.12, 16.72, 1.16), (-3.42, 16.72, 1.87), (-3.42, 17.47, 1.87), (-0.12, 17.47, 1.16)], 0.22, 0.22)

# Four fins; the port (left) inner fin has no rudder. Rudders numbered left -> right.
RUDDERS = [
    dict(name="rudder_1", box=Box((3.28, 16.56, -0.15), (4.15, 17.50, 3.40))),     # left outer
    dict(name="rudder_2", box=Box((-1.85, 16.695, 1.50), (-1.30, 17.10, 3.30))),   # right inner
    dict(name="rudder_3", box=Box((-4.15, 16.56, -0.15), (-3.28, 17.50, 3.40))),   # right outer
]

# Folding outer wing panel (everything outboard of the fold joint that is not a movable surface).
WING_FOLD_R = Box((-12.40, 6.50, 0.40), (-3.72, 10.60, 1.90))
FOLD_JOINT_X = 3.90                    # |x| of the joint (lower skin 3.68, upper skin 4.03)
# Stowed panel: span aft and slightly outboard, chord vertical with the leading edge down, upper surface
# outboard. Searched: outboard tilt and droop of the stowed span, stowed position of the root leading edge.
FOLD_SEARCH = dict(tilt_deg=(-4.0, -3.0, -2.0, -1.0, 0.0, 1.0, 2.0), droop_deg=(-4.0, -2.0, 0.0, 2.0, 4.0, 6.0),
                   root_dy=(-0.6, -0.3, 0.0, 0.3), root_z=(-0.9, -0.7, -0.5, -0.3, -0.1), root_x=(3.95, 4.05, 4.15, 4.25),
                   target_half_width=PUBLISHED["folded_width"] / 2)
FOLD_CHECKS = {   # (y0, y1, z0, z1): the stowed panel must stay outboard of these obstacles (min |x|)
    "clear_nacelle": ((5.0, 10.0, -0.75, 1.00), 3.76),   # nacelle and inner-wing lower skin reach |x| 3.71
    "clear_fairing": ((6.4, 10.0, 1.00, 1.70), 4.07),    # over-wing nacelle fairing reaches |x| 4.03
    "clear_fins": ((15.2, 17.7, -0.25, 3.40), 4.14),     # outer fins reach |x| 4.09
}
FOLD_MIN_Z = -1.55                                       # keep the stowed tips >= 0.7 m above the deck

# Landing gear (right side; nose on the centre line).
NOSE_GEAR = dict(box=Box((-0.42, 0.85, -2.35), (0.42, 1.95, -0.55)), split_z=-1.50,
                 pivot=(0.0, 1.46, -0.62), positive="aft", retract_deg=95)
MAIN_GEAR_R = dict(box=Box((-3.85, 7.45, -2.35), (-2.55, 10.0, -0.05)), split_z=-1.25,
                   pivot=(-3.21, 8.59, -0.32), positive="forward", retract_deg=90,
                   twist_axis_x=-3.207, twist_axis_y=8.599, twist_deg=90)
# The main wheel turns 90 deg about the strut (strut_lower local X = down the strut) while the leg swings
# forward 90 deg, so it lies flat in the nacelle (E-2 main gear: retracts forward, wheel rotates flat).
# Well doors: hanging open in the source (rest pose = open); hinge along their top edge.
MAIN_DOORS_R = [
    dict(name="door_main_R_in", box=Box((-3.01, 7.43, -0.95), (-2.75, 8.70, -0.60)), opens="inboard_R"),
    dict(name="door_main_R_out", box=Box((-3.62, 7.43, -0.95), (-3.36, 8.70, -0.60)), opens="right"),
]
# Main gear well side walls (upper parts of the well, above the doors) stay on the nacelle.
MAIN_WELL_WALLS_R = [Box((-3.02, 7.43, -0.66), (-2.75, 8.80, -0.20)), Box((-3.62, 7.43, -0.66), (-3.38, 8.80, -0.20))]
NOSE_DOOR_R = dict(name="door_nose_R", box=Box((-0.45, 1.80, -1.45), (-0.28, 3.10, -1.00)), opens="right")
# Forward nose-well door (centre line, hinged at its aft top edge, hangs forward-down when open).
NOSE_DOOR_FWD = dict(name="door_nose_fwd", box=Box((-0.26, 0.55, -1.65), (0.26, 1.12, -0.85)), opens="aft",
                     hinge_axis="x")
# Nose-gear drag brace (runs aft-up from the strut to the well roof) moves with the leg.
NOSE_GEAR_BRACE = Box((-0.15, 1.75, -1.55), (0.15, 2.80, -0.85))

# Arresting hook (A-frame + hook point); the pivot fittings at its forward end stay on the fuselage.
TAILHOOK = dict(box=Box((-0.50, 15.30, -0.70), (0.50, 17.10, -0.10)), pivot=(0.0, 15.10, -0.40), extend_deg=65)

# Display families for the PBR clean-up (by source material name).
MATERIAL_FAMILY = {"01___Default": "paint", "02___Default": "paint", "03___Default": "interior",
                   "04___Default": "glass"}
PBR = {"paint": (0.0, 0.5), "glass": (0.0, 0.05), "interior": (0.0, 0.8), "metal": (0.7, 0.35),
       "rubber": (0.0, 0.92), "lens": (0.0, 0.08)}
