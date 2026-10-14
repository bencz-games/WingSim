"""Stage 5c of the FlightGear converter (research 14 E1 §4.1): the flight deck's `cockpit.json`. Plain Python.

* Controls: every `pick`, `knob` and `slider` animation of the flight deck becomes a control with an interaction kind
  derived from its FlightGear bindings (`property-toggle` -> toggle, `property-assign` with a release -> button, a fixed
  `property-assign` -> rotary position, `property-cycle` -> rotary, `property-adjust` and knobs -> knob, sliders ->
  slider, `nasal` -> a named action whose script text is kept for the C# rewrite), the bus variable the property
  reaches (same rules as the animations), and the pick volume stage 2 measured (oriented box, 3 mm margin, following the
  node that moves the control).
* Annunciators: one per light ID (fgconvert/cockpit.py): the AND of the conditions of its lamp selects translated to the
  bus (FlightGear's <condition> grammar in JSON), the brightness of its material animation, a luminance by kind.
* Displays: the screen nodes, with their FlightGear brightness property.
* Eye points: the configuration's (captain; first officer mirrored).
"""
import json
import re

from fgconvert import assemble as A


def body(v):
    return [A.r6(x) for x in A.model_to_body(v)]


def fg_value(text):
    try:
        return float(text)
    except (TypeError, ValueError):
        if str(text).strip().lower() in ("true", "false"):
            return 1.0 if str(text).strip().lower() == "true" else 0.0
        return None


def emission_rgb(emission):
    """[r, g, b] of a material animation's <emission>, or None when a channel is unset (simgear's ColorSpec then keeps
    the object's own emission, which the lamp model treats as full white)."""
    if not emission:
        return None
    rgb = {"red": None, "green": None, "blue": None}
    for c in emission.get("children", []):
        if c["tag"] in rgb:
            rgb[c["tag"]] = fg_value(c.get("text"))
    if any(v is None for v in rgb.values()):
        return None
    return [rgb["red"], rgb["green"], rgb["blue"]]


class CockpitBuilder:
    def __init__(self, cfg, bus, part, scene):
        self.cfg, self.bus, self.part, self.scene = cfg, bus, part, scene
        self.report = {"controls": 0, "skipped_controls": [], "annunciators": 0, "skipped_lamps": [], "actions": 0}
        self.writes = set()
        self.ids = set()
        self.local_vars = {}     # cockpit state nothing else on the bus knows (button travel, selector positions)

    def unique(self, name):
        base, k = re.sub(r"[^0-9a-z_]+", "_", name.lower()).strip("_") or "control", 1
        name = base
        while name in self.ids:
            k += 1
            name = f"{base}_{k}"
        self.ids.add(name)
        return name

    def exists(self, var):
        """The variable is on the bus (a producer, a pending input of the systems graph, or a package variable)."""
        return var in self.bus.graph or var in self.bus.pending or var in self.bus.package

    # ---- controls ---------------------------------------------------------------------------------------
    def controls(self):
        out = []
        for c in self.part.get("controls", []):
            anim = self.scene["animations"][c["anim"]]
            ctl = self.control(c, anim)
            if ctl is not None:
                out.append(ctl)
        self.report["controls"] = len(out)
        return out

    def control(self, c, anim):
        pick = {"node": c["node"], "center": body(c["center_model"]),
                "axes": [body(a) for a in c["axes_model"]], "half": [A.r6(h) for h in c["half"]]}
        objects = c["objects"]
        label = objects[0]
        actions = anim.get("actions", [])
        left = [a for a in actions if not a["buttons"] or 0 in a["buttons"]]
        bindings = [b for a in left for b in a["bindings"]]
        release = [b for a in left for b in a.get("mod_up", [])]
        if anim["type"] in ("knob", "slider"):
            inc = anim.get("increase") or next((a for a in actions if 3 in a["buttons"] or 4 in a["buttons"]), None)
            adjust = [b for b in (inc or {}).get("bindings", []) if b["command"] == "property-adjust"]
            adjust += [b for b in bindings if b["command"] == "property-adjust"]
            if adjust:
                return self.adjust_control(adjust[0], "knob" if anim["type"] == "knob" else "slider", label, pick, bindings)
        script = next((b.get("script") for b in bindings if b["command"] == "nasal" and b.get("script")), None)
        props = [b for b in bindings if b["command"].startswith("property-")]
        ctl = None
        if props:
            b = props[0]
            cmd = b["command"]
            if cmd == "property-toggle":
                ctl = self.var_control(b.get("property"), "toggle", label, pick, values=[0.0, 1.0])
            elif cmd == "property-assign":
                v = fg_value(b.get("value"))
                rel = next((r for r in release if r["command"] == "property-assign" and r.get("property") == b.get("property")), None)
                if v is not None and rel is not None and fg_value(rel.get("value")) is not None:
                    ctl = self.var_control(b.get("property"), "button", label, pick, values=[fg_value(rel["value"]), v])
                elif v is not None:
                    ctl = self.var_control(b.get("property"), "rotary", label, pick, values=[v])
            elif cmd == "property-cycle":
                vals = [fg_value(x) for x in (b.get("values") or [b.get("value")])]
                if all(x is not None for x in vals):
                    ctl = self.var_control(b.get("property"), "rotary", label, pick, values=vals)
            elif cmd == "property-adjust":
                ctl = self.adjust_control(b, "knob", label, pick, bindings)
        if ctl is None and script is not None:
            ctl = {"id": self.unique(label), "kind": "action", "pick": pick}
        if ctl is None:
            self.report["skipped_controls"].append((label, anim["type"], "no translatable binding or no bus variable"))
            return None
        if script is not None:
            ctl["action"] = "fg." + self.action_name(script)
            ctl["fgScript"] = script.strip()[:400]
            self.report["actions"] += 1
        ctl["label"] = label
        if c["node"]:
            ctl["node"] = c["node"]
        return ctl

    @staticmethod
    def action_name(script):
        m = re.search(r"([A-Za-z_][\w.]*)\s*\(", script)
        return m.group(1) if m else "script"

    def resolve_write(self, prop, label):
        if not prop:
            return None
        var, scale, offset, producer, note = A.resolve(prop, self.bus, self.cfg, label)
        if not self.exists(var):
            # Cockpit state no system reads yet (the travel of a button, a selector's position): the cockpit document
            # declares it, so the control and the switch's own animation share it.
            self.local_vars.setdefault(var, prop)
        return var, scale, offset

    def var_control(self, prop, kind, label, pick, values):
        r = self.resolve_write(prop, label)
        if r is None:
            return None
        var, scale, offset = r
        self.writes.add(var)
        return {"id": self.unique(label), "kind": kind, "var": var,
                "values": [A.r6((v - offset) / scale) for v in values], "pick": pick}

    def adjust_control(self, b, kind, label, pick, bindings):
        r = self.resolve_write(b.get("property"), label)
        if r is None:
            return None
        var, scale, offset = r
        self.writes.add(var)
        ctl = {"id": self.unique(label), "kind": kind, "var": var, "pick": pick}
        step = fg_value(b.get("step"))
        if step is not None:
            ctl["step"] = A.r6(step / scale)
        lo, hi = fg_value(b.get("min")), fg_value(b.get("max"))
        if lo is not None:
            ctl["min"] = A.r6((lo - offset) / scale)
        if hi is not None:
            ctl["max"] = A.r6((hi - offset) / scale)
        if scale < 0 and lo is not None and hi is not None:
            ctl["min"], ctl["max"] = ctl["max"], ctl["min"]
        ctl["wrap"] = str(b.get("wrap", "false")).lower() == "true"
        return ctl

    # ---- annunciators -----------------------------------------------------------------------------------
    def annunciators(self, light_ids):
        out = []
        anims = self.scene["animations"]
        for lid, rec in sorted(light_ids.get("ids", {}).items(), key=lambda kv: int(kv[0])):
            lid = int(lid)
            terms = []
            ok = True
            why = ""
            for s in rec["selects"]:
                cond = self.condition(anims[s].get("condition"))
                if cond is None:
                    ok, why = False, f"select condition not translatable: {json.dumps(anims[s].get('condition'))[:140]}"
                    break
                missing = [v for v in self.vars_of(cond) if not self.produced(v)]
                if missing:
                    ok, why = False, "no producer: " + ", ".join(sorted(set(missing)))[:200]
                    break
                terms.append(cond)
            if not ok:
                self.report["skipped_lamps"].append((lid, rec["objects"][:4], why))
                continue
            a = {"lightId": lid, "name": ", ".join(rec["objects"][:3]) + (" …" if len(rec["objects"]) > 3 else "")}
            if terms:
                a["show"] = terms[0] if len(terms) == 1 else {"all": terms}
            if rec.get("material") is not None:
                prop = anims[rec["material"]].get("emission_property")
                if prop:
                    var, scale, offset, producer, note = A.resolve(prop, self.bus, self.cfg, "")
                    if self.produced(var):
                        a["brightness"] = {"var": var, "scale": A.r6(scale), "offset": A.r6(offset)}
                    else:
                        self.report["skipped_lamps"].append((lid, rec["objects"][:4], f"brightness '{var}' has no producer: full brightness"))
            # Lit legends and annunciators are bright (a few hundred cd/m²); panel integral lighting (a material animation
            # without a select) is dim.
            cdm2 = 300 if rec["selects"] else 30
            # FlightGear's emission colour (display units, 0..1) is the lamp's tint times its level: the dome-light
            # groups emit 0.2 grey (the flood light as a diffuse glow), the clock's backlight pure blue.
            rgb = emission_rgb(anims[rec["material"]].get("emission")) if rec.get("material") is not None else None
            if rgb is not None:
                level = max(rgb)
                if level <= 0:
                    self.report["skipped_lamps"].append((lid, rec["objects"][:4], "emission colour is black"))
                    continue
                cdm2 *= level
                if min(rgb) < level:
                    a["colour"] = [A.r6(c / level) for c in rgb]
            a["cdm2"] = A.r6(cdm2)
            out.append(a)
        self.report["annunciators"] = len(out)
        return out

    def produced(self, var):
        return var in self.writes or self.bus.producer(var) is not None

    def vars_of(self, c):
        if "var" in c:
            yield c["var"]
        if "other" in c:
            yield c["other"]
        for k in ("all", "any"):
            for sub in c.get(k, []):
                yield from self.vars_of(sub)
        if "not" in c:
            yield from self.vars_of(c["not"])

    def condition(self, cond):
        """FlightGear <condition> (JSON tree from fg_xml) -> cockpit.json condition, or None."""
        if cond is None:
            return {"const": True}
        kids = cond.get("children", [])
        parts = [self.term(k) for k in kids]
        if any(p is None for p in parts) or not parts:
            return None
        return parts[0] if len(parts) == 1 else {"all": parts}

    OPS = {"equals": "eq", "not-equals": "ne", "less-than": "lt", "less-than-equals": "le", "greater-than": "gt",
           "greater-than-equals": "ge"}
    FLIP = {"lt": "gt", "le": "ge", "gt": "lt", "ge": "le", "eq": "eq", "ne": "ne"}

    def term(self, n):
        t = n["tag"]
        if t in ("and", "or"):
            parts = [self.term(k) for k in n.get("children", [])]
            if not parts or any(p is None for p in parts):
                return None
            return {"all" if t == "and" else "any": parts}
        if t == "not":
            kids = n.get("children", [])
            if len(kids) != 1:
                inner = {"all": [self.term(k) for k in kids]}
                if any(p is None for p in inner["all"]):
                    return None
                return {"not": inner}
            inner = self.term(kids[0])
            return None if inner is None else {"not": inner}
        if t == "property":
            var, scale, offset, _, _ = A.resolve(n.get("text"), self.bus, self.cfg, "")
            if scale == 1 and offset == 0:
                return {"var": var}
            return {"var": var, "op": "ne", "value": A.r6(-offset / scale)}
        if t in self.OPS:
            kids = n.get("children", [])
            props = [k for k in kids if k["tag"] == "property"]
            vals = [k for k in kids if k["tag"] == "value"]
            op = self.OPS[t]
            if len(props) == 1 and len(vals) == 1:
                var, scale, offset, _, _ = A.resolve(props[0].get("text"), self.bus, self.cfg, "")
                v = fg_value(vals[0].get("text"))
                if v is None:
                    return None
                if scale < 0:
                    op = self.FLIP[op]
                return {"var": var, "op": op, "value": A.r6((v - offset) / scale)}
            if len(props) == 2:
                a = A.resolve(props[0].get("text"), self.bus, self.cfg, "")
                b = A.resolve(props[1].get("text"), self.bus, self.cfg, "")
                if a[1] == b[1] == 1 and a[2] == b[2] == 0:
                    return {"var": a[0], "op": op, "other": b[0]}
            return None
        return None

    # ---- displays -----------------------------------------------------------------------------------------
    def displays(self):
        out = []
        material = {}
        for a in self.scene["animations"]:
            if a["type"] == "material" and a.get("emission_property"):
                for o in a["objects"]:
                    material.setdefault(o, a["emission_property"])
        pixels = getattr(self.cfg, "DISPLAY_PIXELS", {})
        for rec in self.part["nodes"]:
            if rec["kind"] != "display":
                continue
            d = {"surface": rec["node"], "name": rec["surface"], "size": list(pixels.get(rec["surface"], (512, 512))),
                 "hz": 30, "cdm2": 350}
            prop = next((material[o] for o in rec["objects"] if o in material), None)
            if prop:
                var, scale, offset, producer, note = A.resolve(prop, self.bus, self.cfg, "")
                if self.produced(var):
                    d["brightness"] = {"var": var, "scale": A.r6(scale), "offset": A.r6(offset)}
            out.append(d)
        return out

    def document(self, light_ids):
        controls = self.controls()
        doc = {"schema": "wingsim.cockpit/1", "part": "flightdeck",
               "variables": [{"name": v, "unit": "", "initial": 0,
                              "description": f"Cockpit control state (FlightGear {p}); no system reads it yet"}
                             for v, p in sorted(self.local_vars.items())],
               "controls": controls, "annunciators": self.annunciators(light_ids), "displays": self.displays(),
               "eyePoints": {}}
        eye = getattr(self.cfg, "EYE_POINT", None)
        if eye is not None:
            doc["eyePoints"] = {"captain": list(eye), "fo": [eye[0], -eye[1], eye[2]]}
        return doc
