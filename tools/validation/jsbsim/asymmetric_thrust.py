#!/usr/bin/env python3
"""JSBSim's 737 free response to asymmetric thrust: the reference of
tests/WingSim.Tests/B737EngineOutTests.AsymmetricThrustYawsAndRollsTowardTheIdleEngine (research 14 A1, doc 10 §2.1 b).

Trimmed at 250 KIAS / 10 000 ft, wings level, yaw damper removed, hands off; engine 1 (left) to idle and engine 2 to
full thrust over 1 s, then 5 s untouched. Prints the state at the end and the yaw acceleration N/Izz of the thrust
asymmetry, which the test uses to normalise both aircraft's responses.

Usage (JSBSim from PyPI, read only as a comparison: doc 06 §6):
    python3 -m venv /tmp/jsb && /tmp/jsb/bin/pip install jsbsim==1.3.2
    /tmp/jsb/bin/python -I tools/validation/jsbsim/asymmetric_thrust.py references/jsbsim

The 737 model is copied to a temporary root with the yaw damper's input removed from the rudder summer; the copy is
deleted afterwards. Measured 2026-10-14 (JSBSim 1.3.2): r -2.365 deg/s, beta +1.704 deg, phi -28.089 deg after 5 s,
yaw moment 292.6 kN m on Izz 2.693e6 kg m^2 (0.1087 rad/s^2), 48.5 t.
"""
import math
import pathlib
import shutil
import sys
import tempfile

import jsbsim


def build_root(reference: pathlib.Path, target: pathlib.Path) -> None:
    """Copies the 737 and the engine decks, and removes the yaw damper from the rudder sum."""
    shutil.copytree(reference / "aircraft" / "737", target / "aircraft" / "737")
    shutil.copytree(reference / "engine", target / "engine")
    if (reference / "systems").exists():
        shutil.copytree(reference / "systems", target / "systems")
    xml = target / "aircraft" / "737" / "737.xml"
    text = xml.read_text()
    marker = "<input>fcs/yaw-damper-final</input>"
    if marker not in text:
        raise SystemExit("737.xml: yaw damper input not found (JSBSim data changed?)")
    xml.write_text(text.replace(marker, "<!-- yaw damper removed -->", 1))


def run(root: pathlib.Path) -> None:
    fdm = jsbsim.FGFDMExec(str(root))
    fdm.set_debug_level(0)
    fdm.load_model("737")
    fdm["ic/h-sl-ft"] = 10000
    fdm["ic/vc-kts"] = 250
    fdm["ic/gamma-deg"] = 0
    fdm["ic/psi-true-deg"] = 90
    fdm["ic/phi-deg"] = 0
    fdm["gear/gear-cmd-norm"] = 0
    fdm["fcs/flap-cmd-norm"] = 0
    fdm.run_ic()
    for i in range(2):
        fdm[f"propulsion/engine[{i}]/set-running"] = 1
    fdm.do_trim(1)
    dt = fdm.get_delta_t()
    thr0 = fdm["fcs/throttle-cmd-norm[0]"]
    print(f"trim: throttle {thr0:.3f}, alpha {fdm['aero/alpha-deg']:.2f} deg, vc {fdm['velocities/vc-kts']:.1f} kt, "
          f"mass {fdm['inertia/weight-lbs'] * 0.45359237:.0f} kg")
    izz = fdm["inertia/izz-slugs_ft2"] * 1.35581795
    t = 0.0
    while t < 6.0 - 1e-9:
        k = min(1.0, t / 1.0)
        fdm["fcs/throttle-cmd-norm[0]"] = thr0 * (1 - k)
        fdm["fcs/throttle-cmd-norm[1]"] = thr0 + (1.0 - thr0) * k
        fdm.run()
        t += dt
    left = fdm["propulsion/engine[0]/thrust-lbs"] * 4.4482216
    right = fdm["propulsion/engine[1]/thrust-lbs"] * 4.4482216
    moment = (right - left) * 193 * 0.0254
    print(f"after 5 s: r {math.degrees(fdm['velocities/r-rad_sec']):.3f} deg/s, beta {fdm['aero/beta-deg']:.3f} deg, "
          f"phi {fdm['attitude/phi-deg']:.3f} deg, p {math.degrees(fdm['velocities/p-rad_sec']):.3f} deg/s")
    print(f"thrust {left / 1000:.1f} / {right / 1000:.1f} kN, yaw moment {moment / 1000:.1f} kN m, Izz {izz:.4g} kg m^2, "
          f"N/Izz {moment / izz:.4f} rad/s^2")


def main() -> None:
    reference = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else "references/jsbsim").resolve()
    with tempfile.TemporaryDirectory() as tmp:
        root = pathlib.Path(tmp)
        build_root(reference, root)
        run(root)


if __name__ == "__main__":
    main()
