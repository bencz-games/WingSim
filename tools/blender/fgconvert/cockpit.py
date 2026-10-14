"""Flight-deck specifics of the FlightGear converter (research 14 E1 §3.2, §4.1). Plain Python, no bpy.

Lamps: FlightGear shows a lit annunciator by swapping lamp geometry in and out with `select` animations (one per
power source, state and light test, nested) and dims panel lighting with `material` animations. WingSim draws the lamp
geometry always and lets the cockpit shader decide per vertex: every lamp object gets a **light ID** (vertex attribute
`_LIGHTID`), and a per-frame buffer filled from the bus says, per ID, whether the lamp shows and how bright it is
(`cockpit.json` -> `annunciators`). Objects under the same chain of lamp selects (and the same brightness property)
share an ID: they light together.

A `select` is a lamp select when its condition reads electrical power, a light switch or test, an annunciator or
indicator, or when every object it switches is named like a lamp; the others swap real geometry (display transfer,
stowed masks) and stay node visibility (`visible` bindings). The report lists the classification.
"""
import re

LAMP_CONDITION = re.compile(r"(electrical/bus|annun|/lighting|indicators|/lights?/|-light|-lt\b|/fault|/on-light|"
                            r"brightness|/warnings?/|/caution|/cautions/|clr|/test)", re.I)
LAMP_OBJECT = re.compile(r"(led|glare|light|lamp|annun|_lt\b|\.lt\b|lt\.|_on\b|on\.|off\.|fault|fail|sgn|text|"
                         r"label|bulb|ind\b|legend|lit|arrow|flag|digits?|seg)", re.I)


def condition_properties(cond):
    out = []

    def walk(n):
        if n.get("tag") == "property" and n.get("text"):
            out.append(n["text"])
        for c in n.get("children", []):
            walk(c)
    if cond:
        walk(cond)
    return out


def is_lamp_select(anim):
    props = condition_properties(anim.get("condition"))
    if any(LAMP_CONDITION.search(p) for p in props):
        return True
    objs = anim.get("objects") or []
    return bool(objs) and all(LAMP_OBJECT.search(o) for o in objs)


def light_id_table(scene, cfg):
    """{ac node id: light ID} for the flight deck's lamp objects, and per ID the select and material animations
    (indices) that drive it. IDs start at 1 (0 = not a lamp)."""
    nodes = {n["id"]: n for n in scene["nodes"]}
    anims = scene["animations"]
    part_files = [re.compile(p) for p in cfg.PARTS["flightdeck"]["include"]]
    material_of = {}
    for i, a in enumerate(anims):
        if a["type"] == "material" and a.get("emission_property") and any(p.search(a["file"]) for p in part_files):
            for o in a["objects"]:
                material_of.setdefault(o, i)
    ids = {}
    table = {}
    lamp_selects = set()
    displays = [re.compile(p) for p in getattr(cfg, "DISPLAY_OBJECTS", {})]
    for n in scene["nodes"]:
        if n["kind"] != "ac" or not n.get("geometry") or any(d.search(n["name"]) for d in displays):
            continue
        selects = []
        p = n["parent"]
        while p is not None:
            pn = nodes[p]
            if pn["kind"] == "anim":
                a = anims[pn["anim"]]
                if a["type"] == "select" and any(r.search(a["file"]) for r in part_files) and is_lamp_select(a):
                    selects.append(pn["anim"])
                    lamp_selects.add(pn["anim"])
            p = pn["parent"]
        mat = material_of.get(n["name"])
        if not selects and mat is None:
            continue
        key = (tuple(sorted(set(selects))), mat)
        if key not in ids:
            ids[key] = len(ids) + 1
            table[ids[key]] = {"selects": list(key[0]), "material": mat, "objects": []}
        table[ids[key]]["objects"].append(n["name"])
        n_id = n["id"]
        table[ids[key]].setdefault("nodes", []).append(n_id)
    by_node = {}
    for lid, rec in table.items():
        for nid in rec["nodes"]:
            by_node[nid] = lid
    return {"by_node": by_node, "ids": table, "lamp_selects": sorted(lamp_selects)}
