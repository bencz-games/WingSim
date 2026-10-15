"""Airbus A320 family (FlightGear A320-family, GPL-2.0-only) -> WingSim package `a320-214`.

Everything aircraft-specific the generic FlightGear converter (`tools/blender/fgconvert`) needs: source files,
the engine variants, which model files make which part, the nose datum, geometric corrections against the Airbus
data, WingSim node names for the FlightGear animation groups, deployment directions, the wing rig, and how
FlightGear properties the animations read reach the WingSim bus.
"""
import os

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", "..", ".."))
FG_DIR = os.path.join(ROOT, "assets", "aircraft", "FlightGear", "A320-family")
WORK = os.path.join(ROOT, "assets", "aircraft", "a320", "work")
PACKAGE = os.path.join(ROOT, "data", "aircraft", "a320-214")
ALIAS_FILES = ["A320-main.xml"]           # sim/multiplay/generic/* aliases used by the model XML
SKIP_MODELS = [r"Models/(Services|Autopush)/", r"A320-groundservices", r"Models/Effects/Particles/"]

# Published Airbus data (A320 Aircraft Characteristics - Airport and Maintenance Planning, §2-1-1, rev. Jun 2023,
# "A320" column; ceo with wing-tip fences): overall length 37.57 m, span 34.10 m (35.80 m with sharklets), height
# 11.76 m, wheel track 7.59 m (main-gear strut centre lines), wheelbase 12.64 m (nose-gear axle to main-gear axle).
PUBLISHED = {"length": 37.57, "span": 34.10, "span_sharklet": 35.80, "height": 11.76, "track": 7.59,
             "wheelbase": 12.64}

# Engine variants: the top-level model of each FlightGear -set (A320-200-CFM is the A320-214 with CFM56-5B4) and the
# model file that holds its engines (both nacelles, pylons, fans, reversers).
VARIANTS = {
    "cfm56":   {"xml": "Models/A320-200-CFM.xml", "engines": "Models/Fuselage/a320.cfm.xml",
                "livery": {"fuselage": "Models/Liveries/CFM/4k/SWR-fuselage.png", "engine": "Models/Liveries/CFM/2k/SWR-engine.png"}},
    "v2500":   {"xml": "Models/A320-200-IAE.xml", "engines": "Models/Fuselage/a320.v2500.xml",
                "livery": {"engine": "Models/Liveries/IAE/2k/SAS-engine.png"}},
    "leap1a":  {"xml": "Models/A320neo-CFM.xml", "engines": "Models/Fuselage/a320.cfm.leap.xml",
                "livery": {"engine": "Models/Liveries/CFM-NEO/2k/SAS-engine.png"}},
    "pw1100g": {"xml": "Models/A320neo-PW.xml", "engines": "Models/Fuselage/a320.pw.xml",
                "livery": {"engine": "Models/Liveries/PW-NEO/2k/DLH-engine.png"}},
}
DEFAULT_VARIANT = "cfm56"

# Parts: which model files (regex on the file of a sub-model group) make each glTF part. A node belongs to the
# innermost listed file above it; `exclude` cuts sub-trees out.
PARTS = {
    "airframe":   {"include": [r"^Models/Fuselage/fuselage\.xml$"], "exclude": []},
    "engines":    {"include": [r"^Models/Fuselage/a320\.(cfm|v2500|cfm\.leap|pw)\.xml$"], "exclude": []},
    "flightdeck": {"include": [r"^Models/FlightDeck/a320\.flightdeck\.xml$", r"^Models/Instruments/"], "exclude": []},
}

# Objects never converted: the fan "motion blur" discs FlightGear swaps in above 40 % N1 (WingSim spins the real fan
# with the anti-strobe cap of `spin.blades`), the fire trucks of the ground-services option, a stray curve, a cargo
# container, and the objects FlightGear hides for good (a `select` on /fdm/jsbsim/zero: main-gear lock-stay
# actuators and the inner flap mechanism).
DROP_OBJECTS = [r"^FanSpinning", r"^Firetruck", r"^NurbsPath", r"^ULD45$", r"^MLGLockstayActuator", r"^FlapMechanism"]
# Selects that only swapped a dropped object in and out (the real fan stays visible at every N1).
IGNORE_SELECT_OBJECTS = [r"^Fan"]

# Geometric corrections (FlightGear model frame: x aft, y right, z up), applied before the datum.
# The main-gear strut centre lines are at |y| = 3.871 m: a track of 7.742 m against the published 7.59 m (+2.0 %).
# Each main-gear assembly (fitting, strut, wheels, links, side and lock stays, actuators, the strut-mounted door)
# moves inboard by 0.076 m as a rigid body, with its animation pivots; the wing-mounted bay doors stay. The upper
# side-stay attachment moves with it (hidden in the wing-to-body fairing). The wheelbase (12.525 m, -0.9 %) is left
# as modelled: moving either gear along x would misplace it in its bay.
def _mlg(side):
    return (rf"^(MLGFitting{side}|MLGFitting{side}\.Placards|MLGWheels{side}|MLGCables{side}\d|MLGSlidingTubeAxle{side}"
            rf"|MLGTorqueLink{side}\d|MLGSlaveLink{side}\d|SideStay{side}\d|MLGLockStay{side}\d|MLGLockstayActuator{side}\d"
            rf"|MLGWingDoor{side}1|MLGWingDoor{side}1\.Inner)$")


TRACK_SHIFT = 3.871 - PUBLISHED["track"] / 2          # m, per side
RIGID_MOVES = [
    {"objects": _mlg("L"), "translate": [0.0, TRACK_SHIFT, 0.0]},     # left gear: y < 0, inboard = +y
    {"objects": _mlg("R"), "translate": [0.0, -TRACK_SHIFT, 0.0]},
]

# Datum: nose tip (most forward point of `Fuselage`) and the fuselage centre line (mid-height and mid-width of the
# `Fuselage` skin in a section of the constant barrel), in the FlightGear frame of the top model.
DATUM_OBJECT = "Fuselage"
DATUM_SECTION_X = (-11.0, -9.0)       # FG x range of the constant barrel (3.975 x 4.200 m) whose centre is the centre line

# Static objects split out of the part's static mesh (by object name): the wings are skinned on the rig.
STATIC_SPLIT = {
    "airframe": {"wing": [r"^Wings$", r"^Wings\.Placards$", r"^WingtipFence$", r"^navglass$", r"^Sharklet$",
                          r"^navglass\.sharklet$", r"^LightWing[LR]$", r"^FlapMechanism"]},
}

# The source's single "Static-Elements" object holds the fuselage details and the wing details (flap-track fairings,
# static wicks, lights) across the whole span: its faces outboard of the fuselage side (|x| > 2.25 m) join the wing, so
# they bend with it.
STATIC_FACE_MOVES = {"airframe": [("fuselage", "wing", 2.25)]}

# WingSim names of FlightGear animation groups: (type, first object or animation name) -> node name. Unlisted
# groups get a generated snake_case name. Chained animations of one object (rotate then translate) get a suffix.
NAME_MAP = {
    ("rotate", "AileronL"): "aileron_L", ("rotate", "AileronR"): "aileron_R",
    ("rotate", "ElevatorL"): "elevator_L", ("rotate", "ElevatorR"): "elevator_R",
    ("rotate", "Hstabs"): "stabilizer", ("rotate", "Rudder"): "rudder",
    ("rotate", "FlapL1"): "flap_L_in", ("rotate", "FlapL2"): "flap_L_out",
    ("rotate", "FlapR1"): "flap_R_in", ("rotate", "FlapR2"): "flap_R_out",
    ("translate", "FlapL1"): "flap_L_in_track", ("translate", "FlapL2"): "flap_L_out_track",
    ("translate", "FlapR1"): "flap_R_in_track", ("translate", "FlapR2"): "flap_R_out_track",
    ("rotate", "FairingL1"): "flap_fairing_L1", ("rotate", "FairingL2"): "flap_fairing_L2",
    ("rotate", "FairingL3"): "flap_fairing_L3", ("rotate", "FairingR1"): "flap_fairing_R1",
    ("rotate", "FairingR2"): "flap_fairing_R2", ("rotate", "FairingR3"): "flap_fairing_R3",
    ("rotate", "SlatL1"): "slat_L1", ("rotate", "SlatL2"): "slat_L2",
    ("rotate", "SlatR1"): "slat_R1", ("rotate", "SlatR2"): "slat_R2",
    **{("rotate", f"Spoiler{s}{i}"): f"spoiler_{s}{i}" for s in "LR" for i in range(1, 6)},
    **{("rotate", f"SpoilerActuator{s}{i}"): f"spoiler_actuator_{s}{i}" for s in "LR" for i in range(1, 6)},
    **{("translate", f"SpoilerActuatorRod{s}{i}"): f"spoiler_actuator_rod_{s}{i}" for s in "LR" for i in range(1, 6)},
    ("rotate", "NLGFitting"): "gear_nose", ("rotate", "MLGFittingL"): "gear_main_L", ("rotate", "MLGFittingR"): "gear_main_R",
    ("rotate", "Steering (Nose)"): "steer_nose",
    ("translate", "Compression (Nose)"): "strut_lower_nose",
    ("translate", "Compression (Left)"): "strut_lower_main_L", ("translate", "Compression (Right)"): "strut_lower_main_R",
    ("spin", "Tire rotation (nose)"): "wheel_nose",
    ("spin", "Tire rotation (Left)"): "wheel_main_L", ("spin", "Tire rotation (Right)"): "wheel_main_R",
    ("rotate", "MLGWingDoorL2"): "door_main_wing_L", ("rotate", "MLGWingDoorR2"): "door_main_wing_R",
    ("rotate", "MLGGearDoorL"): "door_main_L", ("rotate", "MLGGearDoorR"): "door_main_R",
    ("rotate", "NLGAftDoorL"): "door_nose_aft_L", ("rotate", "NLGAftDoorR"): "door_nose_aft_R",
    ("translate", "NLGAftDoorL"): "door_nose_aft_L_slide", ("translate", "NLGAftDoorR"): "door_nose_aft_R_slide",
    ("rotate", "NLGForewardDoorL"): "door_nose_fwd_L", ("rotate", "NLGForewardDoorR"): "door_nose_fwd_R",
    ("translate", "NLGForewardDoorL"): "door_nose_fwd_L_slide", ("translate", "NLGForewardDoorR"): "door_nose_fwd_R_slide",
    ("rotate", "Cargo1"): "door_cargo_fwd", ("rotate", "Cargo2"): "door_cargo_aft", ("rotate", "Cargo3"): "door_cargo_bulk",
    ("rotate", "LightWingL"): "landing_light_L", ("rotate", "LightWingR"): "landing_light_R",
    ("rotate", "WindshildWiperL"): "wiper_L", ("rotate", "WindshildWiperR"): "wiper_R",
    ("rotate", "RAT Deploy"): "rat", ("spin", "RAT Spin"): "rat_turbine",
    ("rotate", "RatDoorL"): "door_rat_L", ("rotate", "RatDoorR"): "door_rat_R",
    ("rotate", "ApuFlap"): "apu_inlet_flap",
}
# Engine part (every variant): the same node names so one set of bindings serves all.
ENGINE_NAME_RULES = [
    # (regex on the first object, type) -> name template; {s} = L/R side, {n} = door number
    (r"^Fan\w*?([LR])$", "spin", "fan_{s}"),
    (r"^Reverser([LR])Door(\d)$", "rotate", "reverser_{s}_{n}"),
    (r"^Reverser([LR])Door\w*$", "rotate", "reverser_{s}"),
    (r"^Reverser([LR])Door\w*$", "translate", "reverser_{s}"),
]

# Natural deployment direction of a positive angle (tools/blender/common/hinges.py): the converter turns each
# hinge's local X so that this holds and negates the binding where FlightGear's sign is the other way.
POSITIVE = {
    r"^aileron_[LR]$": "te_down", r"^elevator_[LR]$": "te_down", r"^stabilizer$": "te_down",
    r"^flap_[LR]_(in|out)$": "te_down", r"^flap_fairing_[LR]\d$": "te_down",
    r"^spoiler_[LR]\d$": "te_up", r"^slat_[LR]\d$": "le_down", r"^rudder$": "te_right",
    # A320: the nose gear retracts forward, the main gears inboard (centroid motion of a small positive rotation).
    r"^gear_nose$": "retract:forward", r"^gear_main_L$": "retract:inboard_L", r"^gear_main_R$": "retract:inboard_R",
}

# Wing rig (common/rig.py): bones along the elastic axis from the side of body to the tip of the box.
# The wing skin leaves the fuselage at |x| = 1.97 m and ends at 16.30 m (the fence or sharklet sits outboard).
RIG = {"side_of_body": 2.0, "tip_station": 16.25, "segments": 10, "elastic_axis_chord": 0.40, "straight_axis": True,
       "root_head": (0.0, 15.8, -0.6), "root_tail": (0.0, 15.8, -0.1)}
# Wing-mounted nodes that ride the bone at their spanwise centre (regex on node names).
WING_MOUNTED = [r"^(aileron|spoiler|spoiler_actuator|spoiler_actuator_rod|flap|flap_fairing|slat)_[LR]", r"^landing_light_[LR]$",
                r"^(wingtip_fence|sharklet)_select_[LR]$"]
# Movable surfaces longer than this (m) are cut at the rig's bone stations into segments that each ride their bone
# (stage_rig.segment_surface): the 10 m outer slat, the flaps and the aileron follow the bending wing.
SEGMENT_SPAN = 2.0
# Nodes that hold both wings' tip devices in one (FlightGear selects the fence or the sharklet variant with one select
# animation): split by side into <name>_L / <name>_R, each riding its wing's tip bone (the select binding is kept on
# both), so the device follows the wing's bending instead of staying at its jig position.
WING_TIP_SPLIT = [r"^wingtip_fence_select$", r"^sharklet_select$"]

# Static mesh names per part ("wing" and "engine" are split into _L/_R by face side after the build).
STATIC_NAME = {"airframe": "fuselage", "engines": "engine", "flightdeck": "flightdeck"}

# Base engine textures (the livery's engine texture replaces them on the livery's engine objects).
ENGINE_TEXTURES = ["Models/Fuselage/res/engine-CFM56.png", "Models/Fuselage/res/engine-IAE-V2500.png",
                   "Models/Fuselage/res/engine-leap1a.png", "Models/Fuselage/res/engine-pwpp.png"]

# Normal maps (FlightGear effect texture unit 2) by the colour texture they were painted for.
NORMAL_MAPS = [
    (r"^(Fuse-Main|[A-Z0-9]+-fuselage)\.png$", "Models/Effects/Lightmaps/Fuse-Main-Normal.png"),
    (r"^(engine-CFM56|CFM56-white|[A-Z]{3}-engine)\.png$", "Models/Effects/Lightmaps/Engine-CFM56-Normal.png"),
    (r"^engine-IAE-V2500\.png$", "Models/Effects/Lightmaps/Engine-IAE-V2500-Normal.png"),
    (r"^(engine-leap1a|engine-pwpp)\.png$", "Models/Effects/Lightmaps/Engine-LEAPA1-Normal.png"),
]

# Navigation light lenses: the runtime light system drives their glow (lights.json "lens").
LENS_MATERIALS = {"glass.red": "nav_left", "glass.green": "nav_right"}

# Material roles forced by AC3D material or effect name (regex), before the effect-based defaults.
MATERIAL_ROLES = []

# ---- Animated variables (assemble.py) ----------------------------------------------------------------
# FlightGear gear units (FG gear[n] = JSBSim unit n) and the WingSim gear strut variable prefixes.
GEAR_UNITS = {0: "gear.nose", 1: "gear.main.L", 2: "gear.main.R"}

# FlightGear core properties WingSim provides under its own names: (regex on the absolute path, bus variable, scale,
# offset, note) with fg = var * scale + offset. {strutN}/{nN}/{gN} use the regex groups, {side} the node's side.
FG_CORE = [
    (r"^/gear/gear(?:\[(\d)\])?/position-norm$", "{strut1}.position", 1.0, 0.0,
     "gear leg position (scripts/LandingGear.cs)"),
    (r"^/gear/gear(?:\[(\d)\])?/compression-norm$", "{strut1}.compression_m", 3.280839895, 0.0,
     "FlightGear's compression-norm is JSBSim's compression in feet"),
    (r"^/gear/gear(?:\[(\d)\])?/rollspeed-ms$", "{strut1}.wheel_speed_mps", 1.0, 0.0,
     "tyre model: wheel peripheral speed (FlightGear's factor is 60 / (2 pi r))"),
    (r"^/gear/gear(?:\[(\d)\])?/steering-norm$", "{strut1}.steering_deg", 1.0 / 75.0, 0.0,
     "steering angle; FlightGear normalises by the 75 deg the animation multiplies back"),
    (r"^/fdm/jsbsim/aero/alpha-deg-fixed$", "airdata.alpha_deg", 1.0, 0.0, "angle of attack (vanes)"),
    (r"^/engines/engine\[([01])\]/reverser-pos-norm$", "engines.{n1}.reverser_pct", 0.01, 0.0,
     "engine component: reverser translation, %"),
    (r"^/engines/engine\[3\]/n1$", "engines.1.n1_pct", 1.0, 0.0, "engine component N1 (FlightGear's display copy)"),
    (r"^/engines/engine\[4\]/n1$", "engines.2.n1_pct", 1.0, 0.0, "engine component N1 (FlightGear's display copy)"),
    (r"^/controls/lighting/landing-light-pos-l$", "lights.landing.L", 1.0, 0.0, "the lamp extends with its switch"),
    (r"^/controls/lighting/landing-light-pos-r$", "lights.landing.R", 1.0, 0.0, "the lamp extends with its switch"),
    (r"^/sim/model/door-positions/(\w+)/position-norm$", "doors.{g1}.position", 1.0, 0.0,
     "door opened by the crew or the ground staff (package variable)"),
    (r"^/options/model-options/([\w-]+)$", "options.{g1}", 1.0, 0.0, "model option of the variant (package variable)"),
]
# Side of nodes whose names do not end in _L/_R (the property map's {side} templates).
NODE_SIDE = {r"^engine_lfairing$": "L", r"^engine_rfairing$": "R"}
# Bus variables the physics registers for this package (flight_model.json components).
PHYSICS_VARIABLES = [
    r"^gear\.(nose|main\.[LR])\.(compression_m|wheel_speed_mps|wheel_rpm|steering_deg|position|wow)$",
    r"^engines\.[12]\.(n1_pct|n2_pct|reverser_pct|ff_kgph)$", r"^airdata\.", r"^attitude\.", r"^structure\.",
]
# Fan blade counts (anti-strobe cap of `spin.blades`): CFM56-5B 36, V2500-A5 22, LEAP-1A 18, PW1100G 20.
FAN_BLADES = {"cfm56": 36, "v2500": 22, "leap1a": 18, "pw1100g": 20}

# ---- Flight deck ---------------------------------------------------------------------------------------
# Parts whose geometry carries the `_LIGHTID` vertex attribute (lamps, panel lighting; fgconvert/cockpit.py).
LIGHT_ID_PARTS = ("flightdeck",)

# Displays (workstream E3): each screen is its own named node with an unlit placeholder material, listed in
# cockpit.json "displays" (object regex -> surface name). Pixel sizes and refresh rates are E3's; these are the
# canvas sizes FlightGear's Nasal creates for them.
DISPLAY_OBJECTS = {r"^pfd1\.screen$": "pfd_capt", r"^pfd2\.screen$": "pfd_fo", r"^ND\.screen$": "nd_capt",
                   r"^ND_R\.screen$": "nd_fo", r"^uecam\.screen$": "ecam_upper", r"^uecam\.screen2$": "ecam_upper_xfr",
                   r"^lecam\.screen$": "ecam_lower", r"^iesi\.screen$": "iesi", r"^mcdu1\.screen$": "mcdu_capt",
                   r"^mcdu2\.screen$": "mcdu_fo", r"^dcduScreenL$": "dcdu_capt", r"^dcduScreenR$": "dcdu_fo",
                   r"^batt_voltage\.canvas\.L$": "batt_voltage_1", r"^batt_voltage\.canvas\.R$": "batt_voltage_2"}
DISPLAY_PIXELS = {"pfd_capt": (1024, 1024), "pfd_fo": (1024, 1024), "nd_capt": (1024, 1024), "nd_fo": (1024, 1024),
                  "ecam_upper": (1024, 1024), "ecam_upper_xfr": (1024, 1024), "ecam_lower": (1024, 1024),
                  "iesi": (512, 512), "mcdu_capt": (512, 512), "mcdu_fo": (512, 512), "dcdu_capt": (512, 256),
                  "dcdu_fo": (512, 256), "batt_voltage_1": (128, 64), "batt_voltage_2": (128, 64)}

# Captain's eye point, body axes from the nose datum (m): FlightGear's cockpit view 0 (A320-200-*-set.xml: x −0.45 m,
# y 1.403 m above, z −16.193 m from the JSBSim VRP at structural z −0.831), through the datum (body x = −(x + 18.8029),
# z = −(z + 0.181)). The comparison with Airbus' design eye position (AC / FCOM cockpit visibility figure) is pending:
# docs/research/08-lacunas-e-backlog.md.
EYE_POINT = (-2.610, -0.45, -0.753)

# The flight deck is drawn with the camera within this distance (m) of its bounds (cockpit and just outside the windows);
# beyond it its far LOD (stage_lod_export.export_far_lod: decimated, untextured, mean texture colours) fills the windows
# out to `within` (10 km: a zoomed camera, --fov 1°, still resolves the windows at 500 m; one draw per pass).
FLIGHTDECK_CAMERA_WITHIN = 25.0
FAR_LOD = {"flightdeck": {"triangles": 30000, "within": 10000.0}}

# The cabin and flight deck seen through the windows from outside: a dark inner surface of the fuselage skin (the
# skin's own faces turned inward), so no window shows the sky behind the airplane. Albedo [est]: the interior's
# luminance through a window is a few percent of the skin's in daylight (little light enters; the IBL does not know
# the fuselage occludes it), so the lining reads dark as in photographs.
INTERIOR_SHELL = {"airframe": {"objects": [r"^Fuselage$"], "name": "cabin_shell", "albedo": 0.03, "roughness": 0.9}}

# Window glass by AC3D material (stage_materials): opacity = 1 - luminous transmittance and roughness. A320 laminated,
# heated windshield: transmittance about 0.75-0.80 [est; FAA AC 25.773-1 asks at least 0.70 for the windshield]; its
# reflectance is the dielectric Fresnel term of the shader (F0 0.04, n 1.5), so no coating is modelled.
GLASS_MATERIALS = {r"^glass$": {"alpha": 0.22, "roughness": 0.03}}
# The cockpit glass's roughness map (fgconvert/stage_glass.py): clean 0.03, wiper arcs up to +0.10, grime up to +0.05 [est,
# matched by eye to exterior photographs of A320 windshields: soft smears, never frosted].
GLASS_MAP = {"materials": r"^glass$", "size": 512, "base": 0.03, "wiper": 0.10, "grime": 0.05}

VARIANT_NAMES = {"cfm56": "CFM56-5B (A320-214)", "v2500": "IAE V2527-A5 (A320-232)",
                 "leap1a": "CFM LEAP-1A (A320-251N)", "pw1100g": "PW1127G (A320-271N)"}
