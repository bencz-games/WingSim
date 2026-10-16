# Credits — JSBSim script converter test data

- `aircraft/737/737.xml` is JSBSim's Boeing 737 model, copied verbatim from **JSBSim 1.3.2** (the PyPI package's
  `jsbsim/aircraft/737/737.xml`; JSBSim-Team, LGPL-2.1, https://github.com/JSBSim-Team/jsbsim). The converter reads its
  `<ground_reactions>` contacts (what `gear/unit[i]` names); with the two files below it is a JSBSim root that runs the
  script in JSBSim itself.
- `aircraft/737/v1_cut_init.xml` (JSBSim's `reset00.xml` with the engines running and the heading of the WingSim test)
  and `scripts/737_v1_cut.xml` (the V1 cut of `data/scenarios/b737-max8-v1-cut.scenario.json` written as a JSBSim
  script) are WingSim's (FECHA 3.3), in JSBSim's formats.
