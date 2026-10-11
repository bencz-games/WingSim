"""Part configuration for the Lockheed P-3C Orion (Sketchfab "Lockheed P-3 Orion VP-11", Muhamad Mirza
Arrafi, CC-BY-4.0).

Pipeline (tools/blender/p3c/build.sh):
  stage1_normalize.py  import, weld, split into loose pieces, turn nose to -Y, scale to the published
                       length, centre line, then part-wise size corrections (CORRECTIONS below) and the
                       dimension report (published vs model)
  stage2_parts.py      claim pieces into named parts (props, surfaces, gear, wings, tail), hinge frames,
                       hierarchy
  stage3_rig_export.py PBR materials, glTF export -> data/aircraft/p3c/model/model.glb
  preview_pose.py      verification renders (neutral / deflected / gear)

Source problems and corrections (references: NASA WFF "P-3B Orion Airborne Laboratory Experimenter
Handbook" 548-HDBK-0001 §2.2 and Figure 2-2; p3orion.nl P-3C data):
  * the source is a P-3A/B-style airframe in VP-11 markings; external geometry is the P-3C's
  * scaled to the published length (35.61 m incl. MAD boom) the wing spanned 34.55 m (+14 %), the
    fuselage was 3.71 m across (+7.5 %), the fin 0.6 m too low, the nacelles 0.59/1.14 m too far out,
    the props 4.38 m (+6 %), the main legs 1.86 m and the nose leg 0.59 m too far forward, the nose leg
    0.25 m too short: corrected with a piecewise-linear spanwise map (slope 1 across each nacelle band,
    so nacelles and props move rigidly), a fuselage cross-section scale about the wing-root plane, a fin
    stretch above the fuselage crown, props rescaled about their hubs, legs moved rigidly
  * left as modelled: inboard prop tip ground clearance 0.94 m (published 0.555 m) — the source's nacelles
    sit ~0.4 m high relative to the fuselage; fixing it needs a new wing/fuselage junction. Wing chords
    are ~4 % larger than the published taper (area ~130 m² vs 120.8 m²).

Regions are measured on the normalised model (model space, metres after stage 1: nose at y = 0, +Y aft,
+Z up, -X right wing). Only RIGHT-hand (-X) parts are given; the left-hand ones are mirrored.
"""
from common.islands import All, Any, Box, Capsule, Halfspaces, Not, Slab  # noqa: F401

# ----------------------------------------------------------------------------------------------
# Published dimensions (m) and normalisation
# ----------------------------------------------------------------------------------------------
OVERALL_LENGTH = 35.61     # P-3C, NAVAIR 01-75PAC-1 (NATOPS) / Jane's: 116 ft 10 in
WING_SPAN = 30.37          # 99 ft 8 in
OVERALL_HEIGHT = 10.27     # 33 ft 8.5 in (static, on the ground)
PROP_DIAMETER = 4.11       # Hamilton Standard 54H60-77, 13 ft 6 in
GEAR_TRACK = 9.50          # main gear track, 31 ft 2 in (Jane's)
WHEELBASE = 9.07           # nose to main gear, 29 ft 9 in (Jane's)

ROOT = "p3c"

# Published geometry used by the corrections (NASA WFF P-3B Experimenter Handbook 548-HDBK-0001, §2.2
# and Figure 2-2; the P-3B and P-3C share the airframe). Fuselage stations are inches, nose = F.S. 105.
FUSELAGE_DIAMETER = 3.45   # 11 ft 4 in max diameter
INBOARD_PROP_Y = 4.77      # prop axis from the centre line: fuselage radius + 3 ft 2.86 in tip clearance + prop radius
OUTBOARD_PROP_Y = 9.10     # inboard axis + prop diameter + 8.81 in tip-to-tip gap
MAIN_AXLE_STATION = (621 - 105) * 0.0254   # F.S. 621 -> 13.11 m from the nose
NOSE_AXLE_STATION = (265 - 105) * 0.0254   # F.S. 265 -> 4.06 m from the nose
NOSE_AXLE_ABOVE_MAIN = (43.2 - 42.1) * 0.0254  # axle W.L. 43.2 vs 42.1 (static)


def _prop(number, x, z, y_aft):
    """Propeller pieces: inside a 2.35 m cylinder on the axis, between the spinner tip and the blade roots
    (the cowl lip starts right behind; the outboard spinners sit 0.2 m further aft)."""
    return dict(number=number, region=All(Capsule((x, 6.0, z), (x, 10.0, z), 2.35),
                                          Box((x - 2.5, 6.9, z - 2.5), (x + 2.5, y_aft, z + 2.5))))


# Pre-correction measurements (model space after scaling to the length; z = 0 on the fuselage axis).
SOURCE = dict(
    fuselage_diameter=3.71,      # source width 3.70, height 3.72
    side_of_body=1.85,
    inboard_x=5.36, outboard_x=10.24,  # nacelle / prop axes
    inboard_hub_z=-0.42, outboard_hub_z=0.0,
    tip_x=17.276,
    main_axle=(5.36, 11.25, -2.89),    # main wheel axle (both wheels of a leg, centre)
    nose_axle=(0.0, 3.47, -2.66),
    wing_root_z=-1.2,                  # wing chord plane at the root
)

S = SOURCE
CORRECTIONS = dict(
    fuselage_scale=FUSELAGE_DIAMETER / S["fuselage_diameter"],
    side_of_body=S["side_of_body"],
    nacelles=[(S["inboard_x"], INBOARD_PROP_Y), (S["outboard_x"], OUTBOARD_PROP_Y)],
    nacelle_half_width=0.8,
    tip_pre=S["tip_x"], tip_post=WING_SPAN / 2,
    tail_y=21.0,                       # aft of this every point is tail: uniform lateral fuselage scale
    wing_root_z=S["wing_root_z"],
    vertical_blend=(1.95, 3.0),        # the fuselage's vertical scale fades out over the wing root
    fin=dict(from_y=17.0, root_z=1.70, stretch=None),  # stretch computed in stage 1 from OVERALL_HEIGHT
    prop_radius=PROP_DIAMETER / 2,
    props=[_prop(3, -S["inboard_x"], S["inboard_hub_z"], 8.62), _prop(4, -S["outboard_x"], S["outboard_hub_z"], 8.80),
           _prop(2, S["inboard_x"], S["inboard_hub_z"], 8.62), _prop(1, S["outboard_x"], S["outboard_hub_z"], 8.80)],
    # Main legs: strut and wheels only (|x - axis| < 0.52). The source put the legs at the front of the gear
    # bays; the bay doors (0.6 m either side of the leg) stay where they are and the leg moves to the aft end of
    # the bay, where the real gear pivots (it retracts forward).
    gear=[
        dict(name="main_R", region=Box((-S["inboard_x"] - 0.52, 9.3, -3.6), (-S["inboard_x"] + 0.52, 13.2, -1.6)),
             anchor=(-S["inboard_x"], S["main_axle"][1], -1.75),
             extra=(0.0, MAIN_AXLE_STATION - S["main_axle"][1], 0.0), lateral_to=-GEAR_TRACK / 2,
             max_piece_length=1.5),
        dict(name="main_L", region=Box((S["inboard_x"] - 0.52, 9.3, -3.6), (S["inboard_x"] + 0.52, 13.2, -1.6)),
             anchor=(S["inboard_x"], S["main_axle"][1], -1.75),
             extra=(0.0, MAIN_AXLE_STATION - S["main_axle"][1], 0.0), lateral_to=GEAR_TRACK / 2,
             max_piece_length=1.5),
        # Nose leg: moved aft to F.S. 265 and lengthened so its axle sits at the published height above the
        # main axle (the vertical fuselage scale lifts its attachment by ~5 cm, included in `by`).
        dict(name="nose", region=Box((-0.7, 1.4, -3.3), (0.7, 5.0, -1.80)),
             anchor=(0.0, S["nose_axle"][1], -1.86),
             extra=(0.0, NOSE_AXLE_STATION - S["nose_axle"][1], 0.0),
             lengthen=dict(top_z=-1.80, split_z=-2.28, by=None)),
    ],
    nacelle_regions=[
        dict(name=f"{n}", region=Box((x - 0.85, 6.5, -1.8), (x + 0.85, 17.0, 1.7)), anchor=(x, 12.0, 0.0))
        for n, x in (("3", -S["inboard_x"]), ("4", -S["outboard_x"]), ("2", S["inboard_x"]), ("1", S["outboard_x"]))
    ],
)

# Fuselage skin halves (largest pieces of these source materials) define the centre line.
FUSELAGE_MATERIALS = {"P-3.1", "aileron_r.1"}
# HF antenna wires from the fin tip to the cabin roof.
WIRES = dict(min_length=6.0, max_radius=0.05, end_radius=0.25, end_max_tris=80)

# ----------------------------------------------------------------------------------------------
# Stage 2: parts, measured on the CORRECTED model (work/stage1.blend). Right-hand side only.
# ----------------------------------------------------------------------------------------------
SIDE_OF_BODY = 1.72


def _slab(hinge_in, hinge_out, te_out, te_in, below=0.3, above=0.3):
    return Slab([hinge_in, hinge_out, te_out, te_in], below, above)


# Trailing-edge surfaces of the right wing. Quads: hinge inboard, hinge outboard, TE outboard, TE inboard
# (x, y, z) with a little margin ahead of the hinge line and aft of the trailing edge.
WING_SURFACES = [
    # Aileron from the outboard nacelle to the tip (published inboard end W.S. 383 = 9.73 m).
    dict(name="aileron_R", region=_slab((-9.80, 13.58, -0.62), (-14.85, 12.80, -0.14),
                                        (-14.85, 14.05, -0.14), (-9.80, 15.05, -0.62), 0.35, 0.35),
         positive="te_down", test="verts"),
    # Lockheed-Fowler flap: one piece from the fuselage to the aileron, passing under both nacelles.
    dict(name="flap_R", region=_slab((-0.40, 15.38, -1.66), (-10.55, 13.58, -0.66),
                                     (-10.55, 15.10, -0.66), (-0.40, 17.10, -1.66), 0.32, 0.32),
         positive="te_down", test="verts", trim_inboard=SIDE_OF_BODY + 0.02),
]
TAIL_SURFACES = [
    # Elevator trim tab (inboard, at the elevator trailing edge) before the elevator itself.
    dict(name="elevator_tab_R", region=Box((-3.75, 28.80, 0.05), (-0.78, 29.62, 0.75)), positive="te_down",
         mirror=True, test="box"),
    dict(name="elevator_R", region=_slab((-0.80, 28.38, 0.33), (-6.60, 28.38, 1.19),
                                         (-6.60, 29.35, 1.19), (-0.80, 29.35, 0.33), 0.3, 0.3),
         positive="te_down", mirror=True),
    dict(name="rudder_tab", region=Box((-0.08, 28.85, 1.90), (0.08, 29.65, 4.20)), positive="te_right",
         hinge="le_vertical", mirror=False, test="box"),
    dict(name="rudder", region=Slab([(0.0, 27.97, 0.78), (0.0, 28.05, 6.75), (0.0, 29.05, 6.75), (0.0, 29.95, 0.78)],
                                    0.3, 0.3),
         positive="te_right", hinge=("line", (0.0, 28.03, 0.86), (0.0, 28.12, 6.62)), mirror=False),
]

# Landing gear (corrected positions). Legs: strut + wheels; doors hang open as modelled.
GEAR = [
    dict(id="main_R", mirror="main_L", box=Box((-5.27, 12.30, -3.50), (-4.23, 13.75, -1.66)),
         split_z=-2.33, pivot=(-4.75, 13.10, -1.72), axis=(1, 0, 0), positive="forward",
         tyre=dict(min_height=0.85, tol=0.08, max_width=0.45),
         doors=[dict(name="door_main_R_in", box=Box((-4.32, 10.40, -2.25), (-3.95, 13.45, -1.55)),
                     hinge=((-4.16, 10.54, -1.63), (-4.16, 13.34, -1.63)), positive="left"),
                dict(name="door_main_R_out", box=Box((-5.60, 10.40, -2.25), (-5.20, 13.45, -1.55)),
                     hinge=((-5.38, 10.54, -1.63), (-5.38, 13.34, -1.63)), positive="right")]),
    dict(id="nose", mirror=None, box=Box((-0.335, 3.0, -3.40), (0.335, 5.3, -1.75)),
         split_z=-2.45, pivot=(0.0, 4.10, -1.80), axis=(1, 0, 0), positive="forward",
         tyre=dict(min_height=0.6, tol=0.08, max_width=0.45),
         doors=[dict(name="door_nose_R", box=Box((-0.48, 1.50, -1.98), (-0.30, 4.55, -1.25)),
                     hinge=((-0.37, 1.62, -1.32), (-0.37, 4.47, -1.32)), positive="right"),
                dict(name="door_nose_L", box=Box((0.30, 1.50, -1.98), (0.48, 4.55, -1.25)),
                     hinge=((0.37, 1.62, -1.32), (0.37, 4.47, -1.32)), positive="left")]),
]

# Nacelles (static, children of the wings) around the corrected prop axes; props are found from the hubs
# stored by stage 1.
NACELLES = {n: (x, z) for n, x, z in ((3, -INBOARD_PROP_Y, -0.42), (4, -OUTBOARD_PROP_Y, 0.0),
                                      (2, INBOARD_PROP_Y, -0.42), (1, OUTBOARD_PROP_Y, 0.0))}
NACELLE_HALF_WIDTH = 0.85
PROP_REGION_RADIUS = 2.25

WING_BOX = Box((-15.4, 9.0, -2.3), (-SIDE_OF_BODY, 18.6, 0.9))
STABILIZER_BOX = Box((-7.0, 25.0, -0.25), (-0.80, 29.9, 1.6))

# Display families for the PBR clean-up (by source material name).
MATERIAL_FAMILY = {"glass": "glass", "glass.001": "glass", "glass.002": "glass"}
GLASS_ALPHA = 0.5
PBR = {"paint": (0.0, 0.5), "glass": (0.0, 0.05), "interior": (0.0, 0.8), "metal": (0.7, 0.35),
       "rubber": (0.0, 0.92), "lens": (0.0, 0.08)}
