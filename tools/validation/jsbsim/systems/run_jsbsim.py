#!/usr/bin/env python3
"""Reference traces of the A320 systems in JSBSim: the input of A320ImportValidationTests (research 14 A2 §4).

JSBSim (the PyPI package, LGPL-2.1, used offline as a reference, never shipped) runs the A320's own <system> files
(FlightGear A320-family, GPL-2.0-only) in a skeleton aircraft with no aerodynamics, engines or gear, at 120 Hz. Every
property the systems read but do not write is forced each frame from a deterministic stimulus; the properties they
write are recorded. The C# test replays the same inputs into the imported graph (data/aircraft/a320-214/systems) and
compares.

The manifest (tests/WingSim.Tests/Data/A320Systems/manifest.json, written by tools/fgimport) lists the files, inputs and
outputs with their JSBSim spellings and bus names. JSBSim's own properties that the systems read (velocities/vc-kts,
aero/qbar-psf…) are tied to JSBSim's models and cannot be forced, so the copy of the system files given to JSBSim reads
them from untied mirrors (wsin/velocities/vc-kts…), which the stimulus drives. FlightGear creates every property before
the FDM loads (from the -set.xml and Nasal), so the harness creates them too, at their initial values.

Stimulus: each input holds a value and jumps at random times (mean 4 s) to a value that matters to the logic: the
constants it is compared with in the switch tests (and just above and below them), 0 and 1, and its FlightGear initial
value; inputs used as booleans in functions take 0 or 1; inputs never compared move in random steps at 10 Hz.
--system NAME records the outputs of that system only and moves only the inputs it depends on (through every other
system's blocks); the other inputs hold their initial values. Seeded: the same arguments give the same trace.

Usage:
    python3 -m venv /tmp/jsb && /tmp/jsb/bin/pip install jsbsim==1.3.2
    /tmp/jsb/bin/python -I tools/validation/jsbsim/systems/run_jsbsim.py \\
        assets/aircraft/FlightGear/A320-family data/aircraft/a320-214/systems \\
        tests/WingSim.Tests/Data/A320Systems/manifest.json OUT.trace.gz --seconds 60 --seed 1 [--system a320-hydraulic]

Trace format (gzip text, one record per line): '# ...' comments; 'I frame var value' input events; 'O frame var value'
output records; 'A var every' marks an analog output recorded every `every` frames (the others are change events and
hold between records). Frame 0 is the state after JSBSim's RunIC; frame k after the k-th run().
"""
import argparse
import gzip
import json
import math
import pathlib
import random
import re
import sys
import tempfile

import jsbsim

SKELETON = """<?xml version="1.0"?>
<fdm_config name="skel" version="2.0" release="BETA">
  <fileheader><author>WingSim A2 validation skeleton</author></fileheader>
  <metrics>
    <wingarea unit="FT2">1</wingarea><wingspan unit="FT">1</wingspan><chord unit="FT">1</chord>
    <htailarea unit="FT2">0</htailarea><htailarm unit="FT">0</htailarm><vtailarea unit="FT2">0</vtailarea><vtailarm unit="FT">0</vtailarm>
    <location name="AERORP" unit="IN"><x>0</x><y>0</y><z>0</z></location>
    <location name="EYEPOINT" unit="IN"><x>0</x><y>0</y><z>0</z></location>
    <location name="VRP" unit="IN"><x>0</x><y>0</y><z>0</z></location>
  </metrics>
  <mass_balance>
    <ixx unit="SLUG*FT2">1000</ixx><iyy unit="SLUG*FT2">1000</iyy><izz unit="SLUG*FT2">1000</izz>
    <emptywt unit="LBS">100000</emptywt>
    <location name="CG" unit="IN"><x>0</x><y>0</y><z>0</z></location>
  </mass_balance>
  <ground_reactions/>
  <propulsion/>
{systems}
  <aerodynamics/>
</fdm_config>
"""

SPECIAL = {"simulation/channel-dt"}  # computed by JSBSim itself (and by the WingSim graph)
VARIABLE = re.compile(r"[a-z][a-z0-9_]*(\.[a-z0-9_]+)+")


def number(text):
    try:
        return float(text)
    except ValueError:
        return None


def thresholds(systems_dir, manifest):
    """Constants each input is compared with in the JSBSim switch tests, and the inputs used as booleans in functions."""
    found, booleans = {}, set()

    def walk(node):
        if isinstance(node, list) and node and isinstance(node[0], str):
            op, args = node[0], node[1:]
            if op in ("and", "or", "not"):
                booleans.update(a.lstrip("-") for a in args if isinstance(a, str))
            if op == "ifthen" and args and isinstance(args[0], str):
                booleans.add(args[0].lstrip("-"))
            for a in args:
                walk(a)
        elif isinstance(node, dict):
            for v in node.values():
                walk(v)
        elif isinstance(node, list):
            for v in node:
                walk(v)

    for entry in manifest["systems"]:
        text = (systems_dir / entry["json"]).read_text()
        for m in re.finditer(r'"(-?[a-z0-9_.]+) (eq|ne|lt|le|gt|ge|==|!=|<|<=|>|>=|EQ|NE|LT|LE|GT|GE) ([^"]+)"', text):
            var, value = m.group(1).lstrip("-"), number(m.group(3))
            if value is not None:
                found.setdefault(var, set()).add(value)
        walk(json.loads(text))
    return found, booleans


def variables(node, into):
    """Every bus variable named anywhere in a block (inputs, conditions, functions, tables, parameters)."""
    if isinstance(node, str):
        for token in node.split():
            token = token.lstrip("-")
            if VARIABLE.fullmatch(token):
                into.add(token)
    elif isinstance(node, list):
        for v in node:
            variables(v, into)
    elif isinstance(node, dict):
        for key, v in node.items():
            if key not in ("op", "name", "out", "integrator", "type", "unit"):
                variables(v, into)


def dependencies(systems_dir, manifest, names):
    """The outputs of the named systems, and every forced input they depend on through all the systems' blocks."""
    writers = {}
    outputs = set()
    for entry in manifest["systems"]:
        doc = json.loads((systems_dir / entry["json"]).read_text())
        for channel in doc["channels"]:
            for block in channel["blocks"]:
                reads = set()
                variables({k: v for k, v in block.items() if k != "out"}, reads)
                if channel.get("enable"):
                    reads.add(channel["enable"])
                for out in block.get("out", []):
                    writers.setdefault(out, []).append(reads)
                    if doc["name"] in names:
                        outputs.add(out)
    closure, todo = set(outputs), list(outputs)
    while todo:
        for reads in writers.get(todo.pop(), []):
            for r in reads - closure:
                closure.add(r)
                todo.append(r)
    return outputs, {i["var"] for i in manifest["inputs"]} & closure


def stimulus(manifest, compared, booleans, seconds, seed, active=None, rate=120):
    """Input events {frame: [(var, value)]}, deterministic. Inputs outside `active` hold their initial value."""
    rng = random.Random(seed)
    frames = int(seconds * rate)
    events = {}
    for inp in manifest["inputs"]:
        var = inp["var"]
        if inp["property"] in SPECIAL:
            continue
        initial = inp["initial"]
        events.setdefault(0, []).append((var, initial))
        if active is not None and var not in active:
            continue
        consts = sorted(compared.get(var, ()))
        if var in booleans or (consts and set(consts) <= {0.0, 1.0}):
            values = [0.0, 1.0]
        elif consts:
            values = {initial, 0.0, 1.0}
            for c in consts:
                d = 1.0 if c == round(c) and abs(c) < 100 else max(abs(c) * 0.05, 1e-3)
                values.update((c, c - d, c + d))
            values = sorted(values)
        else:
            values = None
        if values is not None:
            t = 0
            while True:
                t += max(1, int(rng.expovariate(1 / 4.0) * rate))
                if t >= frames:
                    break
                events.setdefault(t, []).append((var, rng.choice(values)))
        else:
            # Steps along random ramps around the initial value (arithmetic-only inputs), every 12 frames.
            scale = max(1.0, abs(initial))
            level, t = initial, 0
            while t < frames:
                span = max(rate, int(rng.uniform(1, 6) * rate))
                target = initial + rng.uniform(-1.5, 1.5) * scale
                for k in range(12, span + 1, 12):
                    if t + k >= frames:
                        break
                    events.setdefault(t + k, []).append((var, level + (target - level) * k / span))
                level, t = target, t + span
    return frames, events


def build_root(aircraft, manifest, workdir):
    """Skeleton aircraft whose Systems/ are the A320 files with JSBSim's own input properties renamed to mirrors."""
    root = workdir / "root"
    sysdir = root / "aircraft" / "skel" / "Systems"
    sysdir.mkdir(parents=True)
    spellings = []
    for inp in manifest["inputs"]:
        if inp["jsbsimRelative"] and inp["property"] not in SPECIAL:
            spellings.extend(inp["spellings"])
    spellings = sorted(set(spellings), key=len, reverse=True)
    pattern = re.compile(r'(?<![A-Za-z0-9_/\[\].-])(' + "|".join(re.escape(s) for s in spellings) + r')(?![A-Za-z0-9_/\[.-])')
    lines = []
    for entry in manifest["systems"]:
        src = aircraft / entry["file"]
        text = pattern.sub(lambda m: "wsin/" + m.group(1), src.read_text())
        (sysdir / src.name).write_text(text)
        lines.append(f'  <system file="{src.stem}"/>')
    (root / "aircraft" / "skel" / "skel.xml").write_text(SKELETON.replace("{systems}", "\n".join(lines)))
    return root


def jsb_name(entry, is_input=True):
    """The JSBSim property of a manifest entry: inputs among JSBSim's own properties are read from mirrors."""
    prop = entry["property"]
    return "wsin/" + prop if is_input and entry["jsbsimRelative"] and prop not in SPECIAL else prop


def fmt(v):
    if math.isnan(v):
        return "NaN"
    if math.isinf(v):
        return "Infinity" if v > 0 else "-Infinity"
    return repr(float(v))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("aircraft", type=pathlib.Path)
    ap.add_argument("systems", type=pathlib.Path, help="imported systems folder (JSON)")
    ap.add_argument("manifest", type=pathlib.Path)
    ap.add_argument("out", type=pathlib.Path)
    ap.add_argument("--seconds", type=float, default=120)
    ap.add_argument("--seed", type=int, default=1)
    ap.add_argument("--system", action="append", default=[],
                    help="record the outputs of this system (JSON name, e.g. a320-hydraulic) and move only its inputs")
    ap.add_argument("--analog-every", type=int, default=8, help="record analog outputs every N frames")
    args = ap.parse_args()

    manifest = json.loads(args.manifest.read_text())
    compared, booleans = thresholds(args.systems, manifest)
    selected, active = (dependencies(args.systems, manifest, set(args.system)) if args.system else (None, None))
    frames, events = stimulus(manifest, compared, booleans, args.seconds, args.seed, active)
    outputs = [o for o in manifest["outputs"] if selected is None or o["var"] in selected]

    with tempfile.TemporaryDirectory() as tmp:
        root = build_root(args.aircraft, manifest, pathlib.Path(tmp))
        fdm = jsbsim.FGFDMExec(str(root))
        fdm.set_debug_level(0)
        fdm.set_dt(1.0 / 120.0)
        by_var = {i["var"]: i for i in manifest["inputs"]}

        def preset():
            for o in manifest["outputs"]:
                fdm[jsb_name(o, False)] = o["initial"]
            for var, value in events.get(0, []):
                fdm[jsb_name(by_var[var])] = value

        # Every property exists in FlightGear before the FDM loads (a channel's execute= property must): the graph's
        # own at their initial values, the inputs at their frame-0 values. Again after loading, for the properties
        # JSBSim only creates while loading (a <property> declaration does not override an existing value).
        preset()
        if not fdm.load_model("skel"):
            sys.exit("JSBSim could not load the skeleton")
        preset()
        fdm.run_ic()

        names = [(o["var"], jsb_name(o, False)) for o in outputs]
        history = {var: [] for var, _ in names}

        def record():
            for var, prop in names:
                history[var].append(fdm[prop])

        record()
        for frame in range(1, frames + 1):
            for var, value in events.get(frame, []):
                fdm[jsb_name(by_var[var])] = value
            fdm.run()
            record()

    with gzip.open(args.out, "wt", compresslevel=9) as f:
        f.write("# wingsim.jsbsim-trace/1\n")
        f.write(f"# JSBSim {jsbsim.__version__} (PyPI, LGPL-2.1) running the FlightGear A320-family systems "
                "(GPL-2.0-only); written by tools/validation/jsbsim/systems/run_jsbsim.py\n")
        f.write(f"# frames {frames} dt 1/120 seed {args.seed} seconds {args.seconds}"
                f"{' systems ' + ','.join(args.system) if args.system else ''}\n")
        for frame in sorted(events):
            for var, value in events[frame]:
                f.write(f"I {frame} {var} {fmt(value)}\n")
        analog = 0
        for var, values in history.items():
            changes = sum(1 for a, b in zip(values, values[1:]) if a != b and not (math.isnan(a) and math.isnan(b)))
            if changes > len(values) / 50:
                analog += 1
                f.write(f"A {var} {args.analog_every}\n")
                for k in range(0, len(values), args.analog_every):
                    f.write(f"O {k} {var} {fmt(values[k])}\n")
            else:
                prev = None
                for k, v in enumerate(values):
                    if prev is None or (v != prev and not (math.isnan(v) and math.isnan(prev))):
                        f.write(f"O {k} {var} {fmt(v)}\n")
                    prev = v
    moved = len(active) if active is not None else len(manifest["inputs"])
    print(f"{frames} frames, {moved} inputs moved, {sum(len(v) for v in events.values())} input events, "
          f"{len(names)} outputs ({analog} analog) -> {args.out}")


if __name__ == "__main__":
    main()
