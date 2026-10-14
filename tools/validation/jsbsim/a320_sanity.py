#!/usr/bin/env python3
"""The FlightGear A320 family's own JSBSim model, trimmed at the conditions of WingSim's A320 tests: a sanity comparison
for the A320-214 flight model (research 14 FDM-A320), never a data source (doc 06 §6).

The FDM (FDE/A320-200-CFM.xml, GPL-2.0-only) is copied to a temporary root without its <system> files (they need the
FlightGear property tree and Nasal) and with a small system that does what the FlightGear FCS would for a trim: the
elevator and stabilizer commands of JSBSim's trim drive /systems/fcs/elevator-l|r/final-deg and
/systems/fcs/stabilizer/final-deg (the properties the aerodynamics read), the flap and slat positions are set directly.
Each case prints α, θ, the elevator/THS, throttle, N1 and fuel flow.

Usage (JSBSim from PyPI, offline):
    python3 -m venv /tmp/jsb && /tmp/jsb/bin/pip install jsbsim==1.3.2
    /tmp/jsb/bin/python -I tools/validation/jsbsim/a320_sanity.py assets/aircraft/FlightGear/A320-family

Measured 2026-10-14 (JSBSim 1.3.2): see docs/research/08-lacunas-e-backlog.md §12 (A320 validation matrix).
"""
import pathlib
import re
import shutil
import sys
import tempfile

import jsbsim

FCS = """<?xml version="1.0"?>
<system name="wingsim-trim-fcs">
  <channel name="pitch">
    <pure_gain name="trim-elevator"><input>fcs/elevator-cmd-norm</input><gain>-30</gain>
      <output>/systems/fcs/elevator-l/final-deg</output></pure_gain>
    <pure_gain name="trim-elevator-r"><input>fcs/elevator-cmd-norm</input><gain>-30</gain>
      <output>/systems/fcs/elevator-r/final-deg</output></pure_gain>
    <pure_gain name="trim-ths"><input>fcs/pitch-trim-cmd-norm</input><gain>-13.5</gain>
      <output>/systems/fcs/stabilizer/final-deg</output></pure_gain>
  </channel>
</system>
"""

LB = 0.45359237


def build(source: pathlib.Path, root: pathlib.Path) -> None:
    aircraft = root / "aircraft" / "A320"
    shutil.copytree(source / "FDE", aircraft / "FDE")
    shutil.copytree(source / "Engines", aircraft / "Engines")
    (aircraft / "Systems").mkdir()
    (aircraft / "Systems" / "wingsim-trim-fcs.xml").write_text(FCS)
    xml = (source / "FDE" / "A320-200-CFM.xml").read_text()
    xml = re.sub(r"\s*<system file=\"[^\"]*\"/>", "", xml)
    # FlightGear's Nasal moves the fuel into the engine pipe tanks (5, 6); feed the engines from the inner wing tanks.
    xml = xml.replace("<feed>5</feed>", "<feed>1</feed>").replace("<feed>6</feed>", "<feed>3</feed>")
    xml = xml.replace("<propulsion>", "<system file=\"wingsim-trim-fcs\"/>\n\t<propulsion>", 1)
    (aircraft / "A320.xml").write_text(xml)


def case(root, name, alt_ft, kcas, mach, gamma_deg, mass_kg, flap, slat, gear):
    fdm = jsbsim.FGFDMExec(str(root), None)
    fdm.set_debug_level(0)
    fdm.set_engine_path("Engines")
    fdm.set_systems_path("Systems")
    fdm.load_model("A320")
    # Properties FlightGear (not JSBSim) creates (absolute paths the aerodynamics and the engine decks read): 0.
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
    fdm["fcs/flap-pos-deg"] = flap
    fdm["fcs/slat-pos-deg"] = slat
    fdm["fcs/slat-pos-norm"] = slat / 27
    fdm["/systems/gear/all-norm"] = 1 if gear else 0
    # Mass: payload to the requested gross mass on the centre cabin station, fuel as loaded.
    empty = fdm["inertia/empty-weight-lbs"]
    fuel = sum(fdm[f"propulsion/tank[{i}]/contents-lbs"] for i in range(8))
    fdm["inertia/pointmass-weight-lbs[1]"] = max(0.0, mass_kg / LB - empty - fuel - fdm["inertia/pointmass-weight-lbs[0]"] - fdm["inertia/pointmass-weight-lbs[2]"]
                                               - fdm["inertia/pointmass-weight-lbs[3]"] - fdm["inertia/pointmass-weight-lbs[4]"])
    fdm["ic/h-sl-ft"] = alt_ft
    if mach:
        fdm["ic/mach"] = mach
    else:
        fdm["ic/vc-kts"] = kcas
    fdm["ic/gamma-deg"] = gamma_deg
    fdm["ic/psi-true-deg"] = 90
    fdm.run_ic()
    for i in range(2):
        fdm[f"propulsion/engine[{i}]/set-running"] = 1
    try:
        fdm["simulation/do_simple_trim"] = 1
        ok = True
    except Exception:  # JSBSim raises when the trim fails
        ok = False
    thrust = (fdm["propulsion/engine[0]/thrust-lbs"] + fdm["propulsion/engine[1]/thrust-lbs"]) * 4.44822 / 1000
    print(f"{name}: trim {'ok' if ok else 'FAILED'}, mass {fdm['inertia/weight-lbs'] * LB:.0f} kg, alpha {fdm['aero/alpha-deg']:.2f} deg, "
          f"theta {fdm['attitude/theta-deg']:.2f} deg, elevator {fdm['/systems/fcs/elevator-l/final-deg']:.1f} deg, "
          f"THS {fdm['/systems/fcs/stabilizer/final-deg']:.1f} deg, throttle {fdm['fcs/throttle-cmd-norm[0]']:.3f}, "
          f"N1 {fdm["propulsion/engine[0]/n1"]:.1f} %, thrust {thrust:.1f} kN total, CL {fdm['aero/cl-squared'] ** 0.5:.3f}")


def main() -> None:
    source = pathlib.Path(sys.argv[1])
    with tempfile.TemporaryDirectory() as tmp:
        root = pathlib.Path(tmp)
        build(source, root)
        case(root, "cruise FL350 M0.78 64 t", 35000, 0, 0.78, 0, 64000, 0, 0, False)
        case(root, "approach CONF FULL 135 KCAS 3 deg 60 t", 1000, 135, 0, -3, 60000, 35, 27, True)
        case(root, "climb 250 KCAS FL100 70 t level", 10000, 250, 0, 0, 70000, 0, 0, False)


if __name__ == "__main__":
    main()
