"""Stage 5b of the FlightGear converter (research 14 E1 §4, §7): node descriptions -> package files.

Plain Python (no bpy). Reads the stage-0 scenes and the stage-2..5 part descriptions and writes into the package:

* `animations.json` (airframe and flight deck) and `model/engine_<variant>.animations.json` (one per engine variant):
  every FlightGear transform animation as a WingSim binding on a bus variable, with the unit factors of its XML
  (`factor`, `offset`, clamps and interpolation tables become `rotate`/`translate`/`spin`/`keyframes`; `select` becomes
  `visible`; `locked-track` becomes `lookAt`);
* `model/model.json` (parts, engine variants, the bones the engines ride);
* `cockpit.json` (controls with pick volumes, annunciators by light ID, display surfaces, eye points) when the
  configuration has a flight deck;
* `CONVERT.md`, the report: counts, the producer of every animated variable, the animations left out and why.

Variables: a FlightGear property reaches the bus through, in order, the configuration's `FG_CORE` rules (FlightGear
core properties that WingSim's physics or package variables provide under their own names and units), the package's
`import/fg-property-map.json` (inputs: physics -> FlightGear; outputs: FlightGear -> WingSim names), then the
mechanical naming of research 14 A2 (`FgPropertyPath`). A binding is emitted only when the variable has a producer:
the systems graph, the physics (configuration `PHYSICS_VARIABLES`) or a package variable. A property that only Nasal
wrote in FlightGear (the systems interface lists it as pending) is an error in the report and its node stays at rest
until a producer exists (research 14 E1 §4).

Usage: python3 -I assemble.py <config.py>
"""
import glob
import importlib.util
import json
import math
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))


def load_config(path):
    spec = importlib.util.spec_from_file_location("aircraft_config", path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def read_jsonc(path):
    text = open(path, encoding="utf-8").read()
    text = re.sub(r"^\s*//.*$", "", text, flags=re.M)
    text = re.sub(r"(?<=[,\[{\s\"\d])\s*//[^\n\"]*$", "", text, flags=re.M)
    return json.loads(text)


# ---- FlightGear property names (research 14 A2 §3.4, mirror of Systems/Naming/FgPropertyPath) -------------

def parse_path(path, jsbsim_relative=False):
    path = path.strip()
    segs = []
    if jsbsim_relative and not path.startswith("/"):
        segs += [("fdm", 0, False), ("jsbsim", 0, False)]
    for raw in [p for p in path.split("/") if p.strip()]:
        raw = raw.strip()
        if raw == ".":
            continue
        if raw == "..":
            if segs:
                segs.pop()
            continue
        m = re.match(r"^(.*)\[(\d+)\]$", raw)
        if m:
            segs.append((m.group(1), int(m.group(2)), True))
        else:
            segs.append((raw, 0, False))
    return segs


def canonical(path):
    return "/" + "/".join(f"{n}[{i}]" for n, i, _ in parse_path(path))


def clean(name):
    return "".join(c.lower() if c.isascii() and c.isalnum() else "_" for c in name)


def bus_name(path, arrays=frozenset()):
    segs = parse_path(path)
    parts = []
    parent = ""
    start = 0
    if len(segs) >= 2 and segs[0][0] == "fdm" and segs[1][0] == "jsbsim":
        parts.append("fdm")
        parent = "/fdm[0]/jsbsim[0]"
        start = 2
    for name, idx, _ in segs[start:]:
        c = clean(name)
        numbered = idx != 0 or (parent, name) in arrays
        if numbered:
            if not (parts and parts[-1] == c + "s"):
                parts.append(c)
            parts.append(str(idx + 1))
        else:
            parts.append(c)
        parent += f"/{name}[{idx}]"
    return ".".join(parts)


# ---- Bus producers -----------------------------------------------------------------------------------

class Bus:
    """What exists on the aircraft's bus and who produces it (from the package files)."""

    def __init__(self, cfg):
        pkg = cfg.PACKAGE
        self.graph = set()
        self.names = {}          # canonical FG path -> bus name (from the A2 import)
        for f in glob.glob(os.path.join(pkg, "systems", "*.json")):
            if f.endswith("interface.json"):
                continue
            d = json.load(open(f, encoding="utf-8"))
            for p in d.get("properties", []):
                self.graph.add(p["name"])
            for ch in d.get("channels", []):
                for b in ch.get("blocks", []):
                    outs = b.get("out") or []
                    for o in outs:
                        self.graph.add(o)
                    for o in b.get("digitalOutputs", []) or []:
                        if "out" in o:
                            for x in (o["out"] if isinstance(o["out"], list) else [o["out"]]):
                                self.graph.add(x)
                    name = b.get("name")
                    if name and outs:
                        self.names.setdefault(canonical(name if name.startswith("/") else "/fdm/jsbsim/" + name), outs[-1])
        iface_path = os.path.join(pkg, "systems", "interface.json")
        self.pending = {}
        self.exports = set()
        if os.path.exists(iface_path):
            iface = json.load(open(iface_path, encoding="utf-8"))
            for p in iface.get("pending", []):
                self.pending[p["var"]] = p
                if p.get("source"):
                    self.names.setdefault(canonical(p["source"]), p["var"])
            for e in iface.get("exports", []):
                self.exports.add(e["wingSim"])
            for i in iface.get("inputs", []):
                self.graph.add(i["var"])
                if i.get("source"):
                    self.names.setdefault(canonical(i["source"]), i["var"])
        self.map = read_jsonc(os.path.join(pkg, "import", "fg-property-map.json"))
        self.map_inputs = {canonical(e["fg"]): e for e in self.map.get("inputs", [])}
        self.map_outputs = {}
        for e in self.map.get("outputs", []):
            self.map_outputs.setdefault(canonical(e["fg"]), []).append(e)
        self.map_model = {}
        for e in self.map.get("model", []):
            self.map_model.setdefault(canonical(e["fg"]), []).append(e)
        vpath = os.path.join(pkg, "variables.json")
        self.package = {v["name"] for v in read_jsonc(vpath)} if os.path.exists(vpath) else set()
        # Variables the package scripts define (Context.DefineVar("name", ...), interpolations as wildcards).
        self.scripts = []
        for f in sorted(glob.glob(os.path.join(pkg, "scripts", "**", "*.cs"), recursive=True)):
            for m in re.finditer(r'DefineVar\(\$?"([^"]+)"', open(f, encoding="utf-8").read()):
                self.scripts.append(re.compile("^" + re.sub(r"\\\{[^}]*\\\}", ".+", re.escape(m.group(1))) + "$"))
        self.exterior = False    # set per part: exterior animations read WingSim variables only
        self.physics = [re.compile(p) for p in getattr(cfg, "PHYSICS_VARIABLES", [])]
        self.cockpit_writes = set()

    def producer(self, var):
        if var in self.exports:
            return "systems graph (export)"
        if var in self.cockpit_writes:
            return "cockpit control"
        if var in self.package:
            return "package variable"
        if any(r.search(var) for r in self.scripts):
            return "package script"
        if any(r.search(var) for r in self.physics):
            return "physics"
        if var in self.pending:
            return None
        if var in self.graph:
            return "systems graph"
        return None


def resolve(prop, bus, cfg, node_name):
    """FlightGear property -> (bus variable, scale, offset, producer, note) with fg = var * scale + offset."""
    if prop is None:
        return None
    key = prop if prop.startswith("/") else "/" + prop
    side = next((v for rx, v in getattr(cfg, "NODE_SIDE", {}).items() if re.search(rx, node_name)), None)
    if side is None:
        side = "L" if re.search(r"_L(\d*)(_|$)", node_name) else "R" if re.search(r"_R(\d*)(_|$)", node_name) else ""
    for rx, var, scale, offset, note in getattr(cfg, "FG_CORE", []):
        m = re.match(rx, key)
        if m:
            # an optional index group that did not match is FlightGear's implicit [0]
            gs = [("0" if g is None else g) for g in m.groups()]
            groups = {f"g{i}": g for i, g in enumerate(gs, 1)}
            idx = {f"n{i}": int(g) + 1 for i, g in enumerate(gs, 1) if g.isdigit()}
            strut = {f"strut{i}": cfg.GEAR_UNITS.get(int(g), "?") for i, g in enumerate(gs, 1)
                     if g.isdigit()} if hasattr(cfg, "GEAR_UNITS") else {}
            v = var.format(side=side, **groups, **idx, **strut).replace("-", "_")
            if v.startswith(("doors.", "options.")):
                v = v.lower()
            return v, scale, offset, bus.producer(v), note
    c = canonical(key)
    if c in bus.map_model:
        # The model's own map: fg = wingsim * scale + offset, {side} from the node.
        e = bus.map_model[c][0]
        if "{side}" in e["wingSim"] and not side:
            return None, 1.0, 0.0, None, f"property map (model): no side for node {node_name}"
        var = e["wingSim"].replace("{side}", side)
        return var, e.get("scale", 1.0), e.get("offset", 0.0), bus.producer(var), "property map (model)"
    if c in bus.map_inputs:
        e = bus.map_inputs[c]
        return e["wingSim"], e.get("scale", 1.0), e.get("offset", 0.0), bus.producer(e["wingSim"]), "property map input"
    if c in bus.map_outputs:
        outs = bus.map_outputs[c]
        e = next((o for o in outs if side and f".{side}." in o["wingSim"]), outs[0])
        s = e.get("scale", 1.0)
        # wingsim = fg * s + o  ->  fg = (wingsim - o) / s
        return e["wingSim"], 1.0 / s, -e.get("offset", 0.0) / s, bus.producer(e["wingSim"]), "property map output"
    name = bus.names.get(c) or bus_name(key)
    return name, 1.0, 0.0, bus.producer(name), "FlightGear name"


# ---- Bindings ----------------------------------------------------------------------------------------

def model_to_body(v):
    return [-v[1], -v[0], -v[2]]


def r6(x):
    return float(f"{x:.6g}")


def value_curve(anim, deg):
    """The FlightGear output (angle in degrees or displacement in metres) as a function of the property value:
    ("table", [(x, y)...]) or ("affine", factor, offset, lo, hi)."""
    if anim.get("interpolation"):
        return ("table", [(float(x), float(y)) for x, y in anim["interpolation"]])
    f = anim.get("factor", 1.0)
    o = anim.get("offset_deg" if deg else "offset_m", anim.get("offset", 0.0))
    lo = anim.get("min_deg" if deg else "min_m", anim.get("min"))
    hi = anim.get("max_deg" if deg else "max_m", anim.get("max"))
    return ("affine", f, o, lo, hi)


def keys_for(curve, scale, offset, sign):
    """Keyframe (at = bus value, out = WingSim value) list for a curve on the FG value fg = var*scale + offset."""
    def var_of(fg):
        return (fg - offset) / scale
    if curve[0] == "table":
        keys = [(var_of(x), sign * y) for x, y in curve[1]]
    else:
        _, f, o, lo, hi = curve
        pts = []
        if lo is not None and hi is not None and f != 0:
            x1, x2 = (lo - o) / f, (hi - o) / f
            pts = sorted([x1, x2])
        elif f != 0:
            pts = [0.0, 1.0]
        keys = []
        for x in pts:
            y = f * x + o
            if lo is not None:
                y = max(lo, y)
            if hi is not None:
                y = min(hi, y)
            keys.append((var_of(x), sign * y))
    keys.sort(key=lambda k: k[0])
    out = []
    for at, y in keys:
        if out and abs(at - out[-1][0]) < 1e-9:
            continue
        out.append((at, y))
    return out


# An exterior animation never reads the imported systems graph's own state (its FCS, gear doors or wipers are fed by
# pending Nasal inputs and stand still); WingSim's simulation refuses it at load (AircraftInstance).
EXTERIOR_GRAPH = "systems-graph internal (exterior animations read WingSim variables: property map \"model\")"


def make_binding(rec, anim, bus, cfg, report, nodes_by_object):
    node = rec["node"]
    kind = rec["kind"]
    sign = rec.get("sign", 1)
    if kind in ("rotate", "knob", "translate", "slider", "spin", "select"):
        if kind == "select":
            return visible_binding(rec, anim, bus, cfg, report)
        prop = anim.get("property")
        if prop is None:
            report["skipped"].append((node, kind, "expression or no property", json.dumps(anim.get("expression"))[:120]))
            return None
        r = resolve(prop, bus, cfg, node)
        var, scale, offset, producer, note = r
        report["vars"].setdefault(var, {"producer": producer, "fg": set(), "note": note})["fg"].add(prop)
        if producer is None:
            pend = bus.pending.get(var)
            why = f"pending ({pend['writer']}: {', '.join(pend.get('files', []) or ['-'])})" if pend else "no producer"
            report["unproduced"].append((node, prop, var, why))
            return None
        if bus.exterior and producer == "systems graph":
            report["unproduced"].append((node, prop, var, EXTERIOR_GRAPH))
            return None
        if kind == "spin":
            f = anim.get("factor", 1.0)
            b = {"node": node, "spin": {"var": var, "scale": r6(sign * f * scale)}}
            blades = next((n for rx, n in getattr(cfg, "SPIN_BLADES", []) if re.search(rx, node)), 0)
            if blades:
                b["spin"]["blades"] = blades
            return b
        deg = kind in ("rotate", "knob")
        curve = value_curve(anim, deg)
        if deg:
            if curve[0] == "affine" and curve[3] is None and curve[4] is None:
                _, f, o, _, _ = curve
                return {"node": node, "rotate": {"var": var, "scale": r6(sign * f * scale), "offset": r6(sign * (f * offset + o))}}
            keys = keys_for(curve, scale, offset, sign)
            return {"node": node, "keyframes": {"var": var, "keys": [{"at": r6(a), "rotate": r6(y)} for a, y in keys]}}
        axis = model_to_body(rec.get("axis_model", [0, 0, 1]))
        if curve[0] == "affine" and curve[3] is None and curve[4] is None and abs(curve[1] * offset + curve[2]) < 1e-12:
            return {"node": node, "translate": {"var": var, "axis": [r6(a) for a in axis], "scale": r6(curve[1] * scale)}}
        keys = keys_for(curve, scale, offset, 1)
        return {"node": node, "keyframes": {"var": var, "keys": [
            {"at": r6(a), "translate": [r6(y * axis[0]), r6(y * axis[1]), r6(y * axis[2])]} for a, y in keys]}}
    if kind == "locked-track":
        return look_at_binding(rec, anim, report, nodes_by_object)
    return None   # locked-track-slave: driven by its master's lookAt


def visible_binding(rec, anim, bus, cfg, report):
    cond = anim.get("condition")
    node = rec["node"]
    if rec.get("objects") and all(any(re.search(rx, o) for rx in getattr(cfg, "IGNORE_SELECT_OBJECTS", []))
                                  for o in rec["objects"]):
        report["skipped"].append((node, "select", "ignored by configuration (IGNORE_SELECT_OBJECTS)", json.dumps(cond)[:120]))
        return None
    parsed = parse_condition(cond)
    if parsed is None:
        report["skipped"].append((node, "select", "condition not a single comparison", json.dumps(cond)[:160]))
        return None
    prop, lo, hi = parsed
    r = resolve(prop, bus, cfg, node)
    var, scale, offset, producer, note = r
    report["vars"].setdefault(var, {"producer": producer, "fg": set(), "note": note})["fg"].add(prop)
    if producer is None:
        report["unproduced"].append((node, prop, var, "select: no producer"))
        return None
    if bus.exterior and producer == "systems graph":
        report["unproduced"].append((node, prop, var, "select: " + EXTERIOR_GRAPH))
        return None

    def to_var(x):
        return None if x is None else (x - offset) / scale
    a, b = to_var(lo), to_var(hi)
    if scale < 0:
        a, b = b, a
    v = {"var": var}
    if a is not None:
        v["min"] = r6(a)
    if b is not None:
        v["max"] = r6(b)
    return {"node": node, "visible": v}


def parse_condition(cond):
    """A select condition of one property: (property, min, max) with min/max on the FlightGear value, else None."""
    if cond is None:
        return None
    kids = cond.get("children", [])
    if len(kids) != 1:
        return None
    c = kids[0]
    t = c["tag"]
    if t == "property":
        return c.get("text"), 0.5, None
    if t == "not":
        inner = c.get("children", [])
        if len(inner) == 1 and inner[0]["tag"] == "property":
            return inner[0].get("text"), None, 0.5
        return None
    if t in ("greater-than", "greater-than-equals", "less-than", "less-than-equals"):
        ch = c.get("children", [])
        if len(ch) == 2 and ch[0]["tag"] == "property" and ch[1]["tag"] == "value":
            v = float(ch[1]["text"])
            if t.startswith("greater"):
                return ch[0]["text"], v + (1e-6 if t == "greater-than" else 0), None
            return ch[0]["text"], None, v - (1e-6 if t == "less-than" else 0)
    return None


def look_at_binding(rec, anim, report, nodes_by_object):
    node = rec["node"]
    target_obj = anim.get("target_name")
    target = nodes_by_object.get(target_obj)
    if target is None or "target_center_model" not in rec:
        report["skipped"].append((node, "locked-track", f"target '{target_obj}' not converted", ""))
        return None
    look = {"target": target, "targetPoint": [r6(x) for x in model_to_body(rec["target_center_model"])],
            "trackAxis": [r6(x) for x in model_to_body(rec["track_axis_model"])]}
    if "slave_center_model" in rec:
        look["elbow"] = [r6(x) for x in model_to_body(rec["slave_center_model"])]
    if rec.get("slave_node"):
        look["slave"] = rec["slave_node"]
    return {"node": node, "lookAt": look}


# ---- Report --------------------------------------------------------------------------------------------

def new_report():
    return {"skipped": [], "unproduced": [], "vars": {}}


def main():
    cfg = load_config(sys.argv[1])
    bus = Bus(cfg)
    out_dir = cfg.PACKAGE
    work = cfg.WORK
    parts = {}
    for path in sorted(glob.glob(os.path.join(work, "out", "*.part.json"))):
        d = json.load(open(path, encoding="utf-8"))
        parts[(d["part"], d["variant"])] = d
    scenes = {}

    def scene_of(variant):
        if variant not in scenes:
            scenes[variant] = json.load(open(os.path.join(work, f"scene_{variant}.json"), encoding="utf-8"))
        return scenes[variant]

    # The flight deck's controls first: a variable a cockpit control writes has a producer (the pilot).
    cockpit = None
    if ("flightdeck", getattr(cfg, "DEFAULT_VARIANT", "cfm56")) in parts:
        from fgconvert import cockpit_doc
        fd = parts[("flightdeck", cfg.DEFAULT_VARIANT)]
        builder = cockpit_doc.CockpitBuilder(cfg, bus, fd, scene_of(cfg.DEFAULT_VARIANT))
        cockpit = builder.document(fd.get("light_ids", {}))
        bus.cockpit_writes = set(builder.writes)

    reports = {}
    files = {}
    for (part, variant), d in sorted(parts.items()):
        scene = scene_of(variant)
        report = new_report()
        cfg.SPIN_BLADES = [(r"^fan_[LR]$", getattr(cfg, "FAN_BLADES", {}).get(variant, 0)), (r"^rat_turbine$", 2)]
        nodes_by_object = {}
        for rec in d["nodes"]:
            # the node that draws the object (a target follows that node's motion)
            for o in rec.get("owned", rec.get("objects", []) if rec["kind"] == "static" else []):
                nodes_by_object[o] = rec["node"]
            if "anim" in rec:
                a = scene["animations"][rec["anim"]]
                if a.get("name"):
                    nodes_by_object.setdefault(a["name"], rec["node"])
        slaves = {rec["master"]: rec["node"] for rec in d["nodes"] if rec["kind"] == "locked-track-slave"}
        for rec in d["nodes"]:
            if rec["kind"] == "locked-track" and rec["anim"] in slaves:
                rec["slave_node"] = slaves[rec["anim"]]
        bindings = []
        bus.exterior = part != "flightdeck"
        for rec in d["nodes"]:
            if "anim" not in rec:
                continue
            anim = scene["animations"][rec["anim"]]
            b = make_binding(rec, anim, bus, cfg, report, nodes_by_object)
            if b is not None:
                bindings.append(b)
        if part == "airframe" and d.get("rig"):
            for side in ("L", "R"):
                bones = [b["name"] for b in d["rig"]["bones"] if b["side"] == side]
                bindings.append({"nodes": bones, "beam": {"bend": f"structure.wing.{side}.bend.{{i}}",
                                                          "twist": f"structure.wing.{side}.twist.{{i}}"}})
        reports[(part, variant)] = (report, len(bindings), d)
        if part != "engines":
            # animations.json serves several parts: each binding names its part (node names are unique per part only)
            for b in bindings:
                b["part"] = part
        key = "animations.json" if part != "engines" else f"model/engine_{variant}.animations.json"
        files.setdefault(key, []).extend(bindings)

    for key, bindings in files.items():
        path = os.path.join(out_dir, key)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        header = ("// Generated by tools/blender/fgconvert/assemble.py from the FlightGear A320-family model XML (GPL-2.0-only).\n"
                  "// Do not edit: change tools/blender/a320/config.py and rebuild (tools/blender/a320/build.sh).\n"
                  "// Angles in degrees, translations in metres along body axes (X forward, Y right, Z down).\n")
        with open(path, "w", encoding="utf-8") as f:
            f.write(header)
            json.dump({"bindings": bindings}, f, indent=1)
            f.write("\n")
        print(f"ASSEMBLE {key}: {len(bindings)} bindings")
    if cockpit is not None:
        path = os.path.join(out_dir, "cockpit.json")
        with open(path, "w", encoding="utf-8") as f:
            f.write("// Generated by tools/blender/fgconvert/assemble.py (cockpit_doc.py) from the FlightGear A320-family flight deck\n"
                    "// (GPL-2.0-only). Do not edit: change tools/blender/a320/config.py and rebuild. Body axes from the nose datum, metres.\n")
            json.dump(cockpit, f, indent=1)
            f.write("\n")
        print(f"ASSEMBLE cockpit.json: {len(cockpit['controls'])} controls, {len(cockpit['annunciators'])} annunciators, "
              f"{len(cockpit['displays'])} displays")
    write_model_manifest(cfg, parts)
    write_report(cfg, reports, bus, cockpit, builder.report if cockpit is not None else None)


def write_model_manifest(cfg, parts):
    """model/model.json from the configuration's parts and the rig: each engine rides the bone at its station."""
    airframe = parts.get(("airframe", cfg.DEFAULT_VARIANT))
    engines = parts.get(("engines", cfg.DEFAULT_VARIANT))
    if airframe is None or not airframe.get("rig"):
        return
    attach = {}
    if engines is not None:
        for side in ("L", "R"):
            fan = next((n for n in engines["nodes"] if n["node"] == f"fan_{side}"), None)
            station = abs(fan["pivot"][0]) if fan else 5.6
            bone = next((b["name"] for b in airframe["rig"]["bones"]
                         if b["side"] == side and abs(b["head"][0]) <= station <= abs(b["tail"][0])), None)
            if bone:
                attach[f"engine_{side}"] = bone
    variants = {v: {"glb": f"engine_{v}.glb", "animations": f"engine_{v}.animations.json",
                    "description": cfg.VARIANT_NAMES.get(v, v)} for v in cfg.VARIANTS}
    doc = {
        "schema": "wingsim.model/1",
        "parts": [
            {"id": "airframe", "glb": "airframe.glb", "batch": True},
            {"id": "engines", "variant": "engine", "attach": attach, "batch": True},
            # The flight deck is inside the pressure hull: only the lamps with a shadow map light it (through the windows).
            {"id": "flightdeck", "glb": "flightdeck.glb", "visible": {"cameraWithin": cfg.FLIGHTDECK_CAMERA_WITHIN}, "batch": True,
             "interior": True},
        ],
        "variants": {"engine": {"default": cfg.DEFAULT_VARIANT, "options": variants}},
        "textureCompression": "bc",
    }
    deck = parts.get(("flightdeck", cfg.DEFAULT_VARIANT))
    if deck is not None and deck.get("far"):
        # Beyond the full flight deck's distance its far LOD (decimated, untextured) fills the windows, out to where
        # the windows are a few pixels.
        doc["parts"].append({"id": "flightdeck_far", "glb": deck["far"]["glb"],
                             "visible": {"cameraBeyond": cfg.FLIGHTDECK_CAMERA_WITHIN, "cameraWithin": cfg.FAR_LOD["flightdeck"]["within"]},
                             "batch": True, "interior": True})
    path = os.path.join(cfg.PACKAGE, "model", "model.json")
    with open(path, "w", encoding="utf-8") as f:
        f.write("// A320 family 3D model as glTF parts (research 14 E1 §3.1; docs/AIRCRAFT_PACKAGES.md \"Model parts\"), generated by\n"
                "// tools/blender/fgconvert/assemble.py: the airframe (wings skinned on the rig, rigid nodes batched), the engines of\n"
                "// the chosen type riding the wing bone at their station, the flight deck drawn only near the cockpit. The textures\n"
                "// stay PNG/JPEG in the glbs; the loader block-compresses them for the GPU.\n")
        json.dump(doc, f, indent=1)
        f.write("\n")
    print(f"ASSEMBLE model/model.json: engines attached to {attach}")


def write_report(cfg, reports, bus, cockpit=None, cockpit_report=None):
    lines = ["# A320-214 model conversion report", "",
             "Generated by `tools/blender/fgconvert/assemble.py` (research 14 E1); do not edit.", ""]
    if cockpit is not None and cockpit_report is not None:
        r = cockpit_report
        kinds = {}
        for c in cockpit["controls"]:
            kinds[c["kind"]] = kinds.get(c["kind"], 0) + 1
        lines += ["## Flight deck (`cockpit.json`)", "",
                  f"- {len(cockpit['controls'])} controls {dict(sorted(kinds.items()))}, of which {r['actions']} call a named action "
                  "(FlightGear Nasal, to rewrite in C#: `fgScript`).",
                  f"- {len(cockpit['annunciators'])} annunciators by light ID; {len(cockpit['displays'])} display surfaces (unlit "
                  "placeholders until workstream E3).", ""]
        if r["skipped_controls"]:
            lines += ["Controls not converted:", "", "| object | property / type | why |", "|---|---|---|"]
            for label, what, why in r["skipped_controls"]:
                lines.append(f"| `{label}` | `{what}` | {why} |")
            lines.append("")
        if r["skipped_lamps"]:
            lines += ["Lamps left dark (their condition has no producer on the bus yet, or is not translatable):", "",
                      "| light ID | objects | why |", "|---|---|---|"]
            for lid, objs, why in r["skipped_lamps"]:
                lines.append(f"| {lid} | {', '.join('`' + o + '`' for o in objs)} | {why} |")
            lines.append("")
    for (part, variant), (report, count, d) in sorted(reports.items()):
        r = d["report"]
        lines += [f"## {part} ({variant})", "",
                  f"- glb: `{d['glb']}`, {d['bytes'] / 1e6:.1f} MB; {r['objects']} AC3D objects, {r['polygons']} surfaces; "
                  f"{r['nodes']} nodes; {count} bindings.",
                  f"- dropped objects: {', '.join(sorted(set(r['dropped']))) or 'none'}; corrected (moved) objects: "
                  f"{len(set(r['moved']))}.", ""]
        if report["unproduced"]:
            lines += ["Animated nodes left at rest (no producer on the bus yet):", "",
                      "| node | FlightGear property | bus variable | why |", "|---|---|---|---|"]
            for node, prop, var, why in report["unproduced"]:
                lines.append(f"| `{node}` | `{prop}` | `{var}` | {why} |")
            lines.append("")
        if report["skipped"]:
            lines += ["Animations not translated:", "", "| node | type | reason | detail |", "|---|---|---|---|"]
            for node, kind, why, detail in report["skipped"]:
                lines.append(f"| `{node}` | {kind} | {why} | `{detail}` |")
            lines.append("")
        if report["vars"]:
            lines += ["Variables:", "", "| bus variable | producer | from | rule |", "|---|---|---|---|"]
            for var, v in sorted(report["vars"].items()):
                lines.append(f"| `{var}` | {v['producer'] or '**none**'} | {', '.join(sorted('`' + f + '`' for f in v['fg']))} | {v['note']} |")
            lines.append("")
        signs = [n for n in d["nodes"] if n.get("positive")]
        if signs:
            lines += ["Signs (positive = natural deployment; -1 = the FlightGear angle is negated):", "",
                      "| node | convention | sign |", "|---|---|---|"]
            for n in signs:
                lines.append(f"| `{n['node']}` | {n['positive']} | {n['sign']:+d} |")
            lines.append("")
    path = os.path.join(cfg.PACKAGE, "model", "CONVERT.md")
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print(f"ASSEMBLE report {path}")


if __name__ == "__main__":
    main()
