#!/usr/bin/env python3
"""The nose-gear load and the lift coefficient against speed on a take-off roll at full thrust with the stick neutral, in
JSBSim's own 737 and in the FlightGear A320 family's JSBSim model: the sanity shape for WingSim's A320 take-off roll
(research 14 FECHA 1.8). A comparison of shapes, never a data source (doc 06 §6).

Each aircraft is placed at rest on a runway (JSBSim's ground trim), released at full throttle with the elevator neutral
and the THS (A320) or the trim (737) as set below, and run to 160 KCAS or until the nose wheel leaves the ground. Every
10 kt: CAS, pitch, α, the nose and main gear loads (spring × compression, the damper being idle at a steady roll), the
lift coefficient of the whole aircraft −F_z,aero/(q̄·S) and the CL the weight needs, W/(q̄·S).

The A320 is built as tools/validation/jsbsim/a320_sanity.py builds it (its <system> files removed, the THS and elevator
driven directly, CONF 1+F set on the surface positions).

Usage (JSBSim from PyPI, offline):
    python3 -m venv /tmp/jsb && /tmp/jsb/bin/pip install jsbsim==1.3.2
    /tmp/jsb/bin/python -I tools/validation/jsbsim/takeoff_roll.py assets/aircraft/FlightGear/A320-family
"""
import pathlib
import re
import shutil
import sys
import tempfile

import jsbsim

LB = 0.45359237
LBF = 4.44822
FT = 0.3048

FCS = """<?xml version="1.0"?>
<system name="wingsim-roll-fcs">
  <channel name="pitch">
    <pure_gain name="roll-elevator-l"><input>fcs/elevator-cmd-norm</input><gain>-30</gain>
      <output>/systems/fcs/elevator-l/final-deg</output></pure_gain>
    <pure_gain name="roll-elevator-r"><input>fcs/elevator-cmd-norm</input><gain>-30</gain>
      <output>/systems/fcs/elevator-r/final-deg</output></pure_gain>
  </channel>
</system>
"""


def build_a320(source: pathlib.Path, root: pathlib.Path) -> None:
    aircraft = root / "aircraft" / "A320"
    shutil.copytree(source / "FDE", aircraft / "FDE")
    shutil.copytree(source / "Engines", aircraft / "Engines")
    (aircraft / "Systems").mkdir()
    (aircraft / "Systems" / "wingsim-roll-fcs.xml").write_text(FCS)
    xml = (source / "FDE" / "A320-200-CFM.xml").read_text()
    xml = re.sub(r"\s*<system file=\"[^\"]*\"/>", "", xml)
    xml = xml.replace("<feed>5</feed>", "<feed>1</feed>").replace("<feed>6</feed>", "<feed>3</feed>")
    xml = xml.replace("<propulsion>", "<system file=\"wingsim-roll-fcs\"/>\n\t<propulsion>", 1)
    (aircraft / "A320.xml").write_text(xml)


def roll(fdm, name, area_ft2, nose_k, main_k, setup):
    fdm["ic/h-agl-ft"] = 0
    fdm["ic/vc-kts"] = 0
    fdm["ic/psi-true-deg"] = 90
    fdm["ic/theta-deg"] = 0
    setup(fdm)
    fdm.run_ic()
    for i in range(2):
        fdm[f"propulsion/engine[{i}]/set-running"] = 1
    try:
        fdm["simulation/do_simple_trim"] = 2  # ground trim
    except Exception:
        pass
    for _ in range(int(3 / fdm.get_delta_t())):
        fdm.run()
    for i in range(2):
        fdm[f"fcs/throttle-cmd-norm[{i}]"] = 1.0
    weight = fdm["inertia/weight-lbs"]
    print(f"{name}: {weight * LB:.0f} kg, CG x {fdm['inertia/cg-x-in']:.1f} in, at rest: pitch {fdm['attitude/theta-deg']:.2f} deg, "
          f"nose {nose_k * fdm['gear/unit[0]/compression-ft'] * LBF / 1000:.1f} kN "
          f"({100 * nose_k * fdm['gear/unit[0]/compression-ft'] / weight:.1f} % W)")
    following = 10
    t = 0.0
    while t < 120:
        fdm.run()
        t += fdm.get_delta_t()
        vc = fdm["velocities/vc-kts"]
        nose = nose_k * fdm["gear/unit[0]/compression-ft"]
        if vc >= following:
            following += 10
            mains = main_k * (fdm["gear/unit[1]/compression-ft"] + fdm["gear/unit[2]/compression-ft"])
            qbar = fdm["aero/qbar-psf"]
            cl = -fdm["forces/fbz-aero-lbs"] / (qbar * area_ft2) if qbar > 0 else 0
            print(f"  {vc:5.0f} kt: pitch {fdm['attitude/theta-deg']:5.2f} alpha {fdm['aero/alpha-deg']:5.2f} nose {nose * LBF / 1000:6.1f} kN "
                  f"mains {mains * LBF / 1000:6.1f} kN, CL {cl:.3f}, W/(qS) {weight / (qbar * area_ft2) if qbar > 0 else 0:.2f}, "
                  f"thrust {(fdm['propulsion/engine[0]/thrust-lbs'] + fdm['propulsion/engine[1]/thrust-lbs']) * LBF / 1000:.0f} kN")
        if vc > 40 and nose <= 0:
            print(f"  nose wheel off at {vc:.0f} kt")
            break
        if vc >= 160:
            break


def main() -> None:
    a320_source = pathlib.Path(sys.argv[1])
    with tempfile.TemporaryDirectory() as tmp:
        root = pathlib.Path(tmp)
        # JSBSim's 737 from the PyPI package's own data.
        package = pathlib.Path(jsbsim.__file__).parent
        fdm = jsbsim.FGFDMExec(str(package), None)
        fdm.set_debug_level(0)
        fdm.load_model("737")

        def setup_737(f):
            f["fcs/flap-cmd-norm"] = 0.375  # flaps 5
            f["fcs/flap-pos-norm"] = 0.375
            f["gear/gear-cmd-norm"] = 1
        roll(fdm, "JSBSim 737, flaps 5, trim 0", 1171, 90000, 120000, setup_737)

        build_a320(a320_source, root)
        fdm = jsbsim.FGFDMExec(str(root), None)
        fdm.set_debug_level(0)
        fdm.set_engine_path("Engines")
        fdm.set_systems_path("Systems")
        fdm.load_model("A320")
        texts = [p.read_text() for p in (root / "aircraft" / "A320").rglob("*.xml")]
        manager = fdm.get_property_manager()
        for text in texts:
            for prop in set(re.findall(r">\s*(/?[a-z][\w\-/\[\]]*/[\w\-\[\]]+)\s*<", text)):
                if not manager.hasNode(prop):
                    fdm[prop] = 0
        for i in range(2):
            fdm[f"/engines/engine[{i}]/n1"] = 0
            fdm[f"/engines/engine[{i}]/reverser-pos-norm"] = 0
        fdm["/systems/acconfig/autoconfig-running"] = 0
        fdm["/systems/fadec/limit/rated-thrust-factor"] = 1

        def setup_a320(f):
            f["fcs/flap-pos-deg"] = 10   # CONF 1+F
            f["fcs/slat-pos-deg"] = 18
            f["fcs/slat-pos-norm"] = 18 / 27
            f["/systems/gear/all-norm"] = 1
            f["/systems/fcs/stabilizer/final-deg"] = 0
        roll(fdm, "FlightGear A320 (JSBSim), CONF 1+F, THS 0", 1319.7, 33495, 64532, setup_a320)


if __name__ == "__main__":
    main()
