# Blender asset pipeline

Every aircraft model is produced by **scripts** from the untouched source art, so any step can be
re-run or tweaked without manual work getting lost. Blender ≥ 4.2 headless (`blender -b`).

```
tools/blender/<aircraft>/
├── build.sh            runs every stage in order
├── lib.py              shared helpers (bounds, joins, hinge frames, parenting)
├── parts_<id>.py       part map: which source meshes form each movable part
├── stage1_normalize.py import → flatten hierarchy → real scale → WingSim model space
├── stage2_parts.py     split into named parts, pivots on hinges, hierarchy, two-sided plates
└── preview_pose.py     renders a deflected test pose to verify hinges and signs
```

Intermediate files go to `assets/aircraft/<id>/work/` (git-ignored, reproducible).

## Model space convention

Origin at the nose tip on the fuselage centre line, metres, Blender axes: **−Y forward, +Z up,
−X right wing**. Movable parts have their origin on the hinge, local **X along the hinge**, and a
**positive rotation about local X is the natural deployment direction** (`wingsim_positive`
custom property: `te_down`, `te_up`, `le_down`, `te_right`).

See `docs/AIRCRAFT_PACKAGES.md` for naming and how the runtime animates these nodes.
