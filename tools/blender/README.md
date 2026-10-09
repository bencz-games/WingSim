# Blender asset pipeline

Every aircraft model is produced by **scripts** from the untouched source art, so any step can be
re-run or tweaked without manual work getting lost. Blender ≥ 4.2 headless (`blender -b`), tested
with 5.2 (the OpenColorIO warning at start-up is harmless).

```
tools/blender/
├── common/              shared library (imported by every aircraft)
│   ├── scene.py         bounds, joins, flatten, frames (set_frame), parenting, planar sections
│   ├── normalize.py     import, wire/stray removal, real scale, WingSim model space, dimension report
│   ├── meshes.py        loose-part separation, hinge-nose tubes, two-sided plates, spanwise refinement
│   ├── islands.py       part selection on loose pieces: regions (Box, Slab, Capsule, Halfspaces…),
│   │                    mirroring, claiming, absorbing leftovers onto the nearest part
│   ├── cutting.py       planar carving of merged meshes (bisect + optional caps) and hinge noses
│   ├── hinges.py        hinge frames: origin on the hinge, local X along it, sign = deployment
│   ├── materials.py     PBR clean-up (families, merged colours, textures kept)
│   ├── rig.py           flexible-wing bone chain, skinning, attachment of wing parts to bones
│   ├── export.py        glTF export settings
│   └── render.py        headless Workbench verification renders, per-part debug colours
├── b737max/             Boeing 737 MAX 8 (SketchUp-derived source, one object per part)
└── kc135r/              Boeing KC-135R (Sketchfab source merged by material)
```

Each aircraft folder holds `build.sh` (runs every stage), the stage scripts, a part configuration
(`parts_b737max.py`, `kc135r/config.py`) and `preview_pose.py`. Intermediate files go to
`assets/aircraft/<id>/work/` (git-ignored, reproducible).

```bash
tools/blender/b737max/build.sh               # -> data/aircraft/b737-max8/model/model.glb (67 parts)
tools/blender/kc135r/build.sh                # -> data/aircraft/kc135r/model/model.glb   (60 parts + wing rig)
PREVIEW=1 tools/blender/kc135r/build.sh      # + verification renders in assets/.../work/preview_*.png
```

## Model space convention

Origin at the nose tip on the fuselage centre line, metres, Blender axes: **−Y forward, +Z up,
−X right wing**. Movable parts have their origin on the hinge, local **X along the hinge**, and a
**positive rotation about local X is the natural deployment direction** (`wingsim_positive`
custom property, see `common/hinges.py`: `te_down`, `te_up`, `le_down`, `te_right`, `retract`,
`open`, `down`, `right`, `spin`, `extend`). Fans and wheels spin about local X; telescoping parts
translate along local X. See `docs/AIRCRAFT_PACKAGES.md` for naming and how the runtime animates nodes.

## The three stages

1. **Normalise** (`stage1_normalize.py`): import, bake the hierarchy, (Sketchfab) weld glTF seams
   with `merge_vertices` and split every mesh into loose parts (`meshes.separate_loose`, each piece
   remembers its source material in `src_mesh`), remove antenna wires (`normalize.remove_wires`:
   long, thin pieces plus small fittings at their ends), scale to the published length and move
   into model space (`normalize.to_model_space`, centre line from a fuselage cross-section). It
   prints the measured length/span/height next to the published ones.
2. **Parts** (`stage2_parts.py`): claim pieces into named parts in order — refuelling boom, engines
   (fan discs by a capsule around the engine axis), landing gear (wheels found as round pieces,
   lower strut below a split height), doors, wing and tail surfaces, then static structure. Where a
   part is not a separate piece it is carved out with `cutting.carve` (planes = half-spaces; faces
   are bisected so UVs stay continuous; `cap=True` closes the openings). Small leftovers lying on
   a movable surface are absorbed by it; everything else becomes the fuselage. Hinge frames are
   placed from the geometry (`hinges.le_hinge_line`) or from measured lines, signs from the
   deployment direction (`hinges.place_hinge`). Finally the node hierarchy is built.
3. **Rig + export** (`stage3_rig_export.py`): PBR materials, wing bone chain along the elastic axis
   (low-poly wings are first bisected at every bone station so they bend smoothly), skinning,
   wing parts attached to the nearest bone, glTF export (`texcoords=True` for textured models).

`preview_pose.py` deflects every surface (and lowers/extends the boom, retracts the gear, or bends
the wing rig) exactly as `animations.json` would, and renders fixed views. **Look at the PNGs**:
wrong signs and pivots are obvious there and nowhere else. `common/render.color_parts()` paints
each movable part in its own colour to check what a region captured.

## Adding a new aircraft

1. Put the source and its `CREDITS.md` in `assets/aircraft/<id>/`; create `tools/blender/<id>/`
   (copy `kc135r/` for Sketchfab exports merged by material, `b737max/` for per-part sources).
2. Run stage 1 alone and read the `STAGE1` dimension report; fix orientation with the `pre`
   matrix of `normalize.to_model_space` if the source is not nose −Y / up +Z / left wing +X.
3. Measure on the normalised model (`work/stage1.blend`): render plan and side views of the
   islands (Workbench, colour type `RANDOM`) and planar sections (`scene.section_points`) to read
   hinge lines and part outlines in model-space metres.
4. Write the config: one region per right-hand part (mirrored automatically), hinge (`"le"` or a
   measured line), positive direction, plus engines, gear, special parts and static boxes.
   Prefer `Slab` quads that follow the hinge line; use the thin "upper surface" slab for plates
   lying on a wing (spoilers) and claim them before the surface underneath.
5. Run stage 2 and check the `STAGE2` table (pieces, cut faces, parent, pivot, sign), then
   `preview_pose.py … deflected parts` / `gear parts` until every hinge and sign is right.
6. Run stage 3, render `bend` on `stage3.blend`, and copy the best renders to
   `docs/screenshots/<id>-*.png`.

## KC-135R notes

- Source: Sketchfab "Boeing KC-135R Stratotanker" (Muhamad Mirza Arrafi, CC-BY-4.0), 8 meshes /
  7 textured materials, 11 042 loose pieces after welding. Nearly every movable surface is already
  a separate piece; the only cut is the telescoping refuelling tube, carved off the outer boom tube
  at 7.5 m along the boom axis (28 faces split, both ends capped). The inner tube pieces already
  modelled inside the boom make the extension visible up to ~5.8 m.
- Measured after scaling to the published length (factor 1.0214): length 41.53 m (41.53),
  span **44.43 m (39.88)**, height 12.95 m (12.70). The source wings are ~11 % too long relative to
  the fuselage; the model is scaled uniformly (non-uniform scaling would make the engines oval)
  and the discrepancy is left for the flight model, which uses the published geometry.
- Removed: the HF antenna wire from the fin to the cabin roof and its fittings (17 pieces).
- No thrust reversers are created: the KC-135R's F108 (CFM56) installation has none. The separate
  lower leading-edge panels are kept static (no slats/Krueger flaps are animated).
