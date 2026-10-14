# Credits — A320 systems validation data

- `manifest.json` is written by `tools/fgimport` from the FlightGear A320 family's system files (revision 2509;
  GPL-2.0-only, "version 2 of the GNU General Public License"): it names their properties. Same licence.
- `*.trace.gz` are reference traces recorded by `tools/validation/jsbsim/systems/run_jsbsim.py` with **JSBSim 1.3.2**
  (the PyPI package, LGPL-2.1, https://github.com/JSBSim-Team/jsbsim) running the A320's own system files: JSBSim's
  output on WingSim's stimulus, used only as a reference (research 14 A2 §4). The traces name A320 properties (GPL-2.0-only).
