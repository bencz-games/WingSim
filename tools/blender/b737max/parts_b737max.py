"""Part map for the SAIMON584Models Boeing 737 MAX 8 (Sketchfab, CC-BY-4.0).

Object names refer to the meshes produced by stage 1 (glTF import is deterministic). Only the
RIGHT-hand (-X) seeds are listed; the left-hand counterparts are found by mirror matching.

`hinge` tells stage 2 how to place the part's pivot (origin + local X axis):
  "le"   : hinge along the forward edge  (ailerons, elevators, spoilers, flaps)
  "te"   : hinge along the aft edge      (slats, Krueger flaps: they rotate about their trailing edge)
  "none" : origin at the bounding box centre, axes aligned with the aircraft
`positive` is the natural deployment direction for a positive angle about local X.
"""

# Movable wing surfaces, right wing, listed outboard -> inboard where numbered.
WING_PARTS = [
    dict(name="slat_R1", seeds=["Object_101"], hinge="te", positive="le_down"),
    dict(name="slat_R2", seeds=["Object_96"], hinge="te", positive="le_down"),
    dict(name="slat_R3", seeds=["Object_91"], hinge="te", positive="le_down"),
    dict(name="slat_R4", seeds=["Object_71"], hinge="te", positive="le_down"),
    dict(name="krueger_R1", seeds=["Object_106"], hinge="te", positive="le_down"),
    dict(name="krueger_R2", seeds=["Object_176"], hinge="te", positive="le_down"),
    dict(name="spoiler_R1", seeds=["Object_1256"], hinge="le", positive="te_up"),
    dict(name="spoiler_R2", seeds=["Object_1240"], hinge="le", positive="te_up"),
    dict(name="spoiler_R3", seeds=["Object_1236"], hinge="le", positive="te_up"),
    dict(name="spoiler_R4", seeds=["Object_1228"], hinge="le", positive="te_up"),
    dict(name="spoiler_R5", seeds=["Object_1232"], hinge="le", positive="te_up"),
    dict(name="spoiler_R6", seeds=["Object_1212", "Object_1288"], hinge="le", positive="te_up"),
    dict(name="aileron_R", seeds=["Object_55", "Object_1284", "Object_66"], hinge="le", positive="te_down"),
    dict(name="flap_R_out", seeds=["Object_34", "Object_29", "Object_30"], hinge="le", positive="te_down"),
    dict(name="flap_R_in", seeds=["Object_81", "Object_77"], hinge="le", positive="te_down"),
    dict(name="flap_fairing_R1", seeds=["Object_14"], hinge="none", positive="te_down"),
    dict(name="flap_fairing_R2", seeds=["Object_18"], hinge="none", positive="te_down"),
    dict(name="flap_fairing_R3", seeds=["Object_10"], hinge="none", positive="te_down"),
]

TAIL_PARTS = [
    dict(name="elevator_R", seeds=["Object_1517", "Object_1513"], hinge="le", positive="te_down", mirror=False),
    dict(name="elevator_L", seeds=["Object_1527", "Object_1523"], hinge="le", positive="te_down", mirror=False),
]

# Engine (right side seeds). The fan disc is found geometrically around the engine axis.
ENGINE_INLET_SEEDS_R = ["Object_1183", "Object_1184"]
REVERSER_SEEDS_R = ["Object_1175", "Object_1176"]

# Rudder: cut from the fin along this chord fraction (Boeing 737 rudder ≈ 30% chord).
RUDDER_HINGE_CHORD = 0.70
RUDDER_Z_RANGE = (1.75, 8.35)   # model-space z of the rudder's lower and upper ends (m)

# Landing gear zones (model space, metres).
NOSE_GEAR_Y = (1.5, 6.0)
MAIN_GEAR_Y = (17.5, 22.5)

# AT winglet lower feather (model space, m). The source models it almost flat (24 deg below its root,
# tip at |x| 18.29 m), which made the span 36.58 m against the published 35.92 m (117 ft 10 in, Boeing
# D6-38A004 737 MAX airport planning) while the wing and the upper feather (top at |x| 17.88 m) are right.
# Stage 2 cants it down about its root on the wing tip chord until its tip is at the published half-span
# (common.planform.cant_lower_tip_device): ~27 deg more, i.e. ~51 deg below the horizontal, as on the airplane.
TIP_LOWER_FEATHER_ROOT = (17.25, 0.30)   # |x|, z of the chordwise rotation axis
PUBLISHED_HALF_SPAN = 35.92 / 2
