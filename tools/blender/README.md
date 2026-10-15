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
│   ├── uvs.py           lightmap UV atlases (welded proxies, enclosed-face exclusion, packing)
│   ├── bake.py          Cycles data/AO/normal bakes, world->tangent normal conversion, image I/O
│   ├── procedural.py    numpy noise/fBm, grooves, fastener rows, outlines, normal perturbation
│   ├── export.py        glTF export settings
│   ├── glb_compare.py   plain-Python check that a re-export keeps nodes, rig and bounds
│   ├── render.py        headless Workbench verification renders, per-part debug colours
│   ├── lookdev.py       Cycles look-dev renders: physical sky + sun, ground, ACES tone map
│   ├── ac3d.py          AC3D (.ac) reader and Blender mesh builder (crease smoothing, UVs, extra vertex attributes)
│   ├── glb_post.py      glb post-processing: alpha modes from material extras, JPEG colour textures, extras stripped
│   └── pose.py          evaluates a package's animations.json in Blender as the runtime does (verification poses)
├── b737max/             Boeing 737 MAX 8 (SketchUp-derived source, one object per part)
├── kc135r/              Boeing KC-135R (Sketchfab source merged by material)
├── e3a/                 Boeing E-3A Sentry (same author and structure as the KC-135R)
├── fgconvert/           FlightGear model converter (AC3D + model XML -> glTF parts, animations, cockpit.json)
└── a320/                its configuration for the FlightGear A320 family (-> data/aircraft/a320-214)
```

Each aircraft folder holds `build.sh` (runs every stage), the stage scripts, a part configuration
(`parts_b737max.py`, `kc135r/config.py`) and `preview_pose.py`. Intermediate files go to
`assets/aircraft/<id>/work/` (git-ignored, reproducible).

```bash
tools/blender/b737max/build.sh               # -> data/aircraft/b737-max8/model/model.glb (67 parts, PBR textures)
SKIP_BAKE=1 tools/blender/b737max/build.sh   # reuse work/tex (the Cycles bake is the slow stage)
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

## The stages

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
   The 737 continues with three texturing stages (below); the KC-135R exports here.

### 737 MAX texturing (stages 4-6)

The SketchUp-derived 737 has flat-coloured materials only (the livery is geometry), so the
photographic look comes from baked maps on top of the material colours:

4. **Surface** (`stage4_surface.py`, config `surface_b737max.py`): fixes inside-out custom normals
   of mirrored source instances (`meshes.fix_flipped_custom_normals`), gives every face a physical
   **role** (glossy livery paint, Boeing grey, bare/polished aluminium leading edges and inlet lip,
   engine liner, exhaust metal, chrome, rubber, glass, nav/beacon lenses…) and rebuilds the
   materials per (atlas, role, colour). Livery colours stay in the material factors, so textures
   only carry what varies across a surface and livery edges stay as sharp as the geometry. Then
   **lightmap UVs**: four atlases (fuselage 4K, wing+tail 4K, engines 2K, gear 2K), Smart UV
   Project on welded proxies (livery pieces unwrap as one island), long fuselage islands cut every
   8 m, density equalised and packed. Faces never seen (inward duplicate skins, inner sheets of
   closed solids: no ray escapes, `uvs.enclosed_faces`) are parked in a reserved neutral corner.
5. **Bake** (`stage5_bake.py`, detail in `detail_b737max.py`): Cycles bakes world position,
   normal and role/part ids per texel; numpy evaluates the 737 structure (frames at 10 in,
   stringers, lap joints, splices, door gaps and doublers, cargo doors, wing ribs/spars/fuel access
   panels, nacelle joints and latches) as a height field and in-service weathering (panel tones,
   dirt in joints, belly film, door streaks, hydraulic stains at gear bays and flap tracks, exhaust
   soot, pylon heat tint, leading-edge erosion, walkway, brake dust); Cycles converts the perturbed
   world normals to a tangent-space map (MikkTSpace, as exported) and bakes ambient occlusion
   (1.5 m, all parts occlude). Outputs `work/tex/<atlas>_{basecolor.jpg,normal.png,orm.png}`.
6. **Export** (`stage6_export.py`): wires the maps (`baseColor = factor × map`, ORM shared by
   occlusion and metallic-roughness, roughness texture = multiplier of the role factor, normal map)
   and exports the GLB with UVs and tangents. `common/glb_compare.py old.glb new.glb` confirms the
   node names, hierarchy, rest transforms, skin and bounds are unchanged.

Budget (current build): GLB 24.9 MB, of which 10.8 MB textures — fuselage and wing 4K colour +
normal with 2K ORM, engines and gear 2K/1K, cabin 2K occlusion. Texel size 0.76 cm (fuselage),
0.61 cm (wing/tail), 0.87 cm (engines), 0.41 cm (gear), 1.56 cm (cabin). Uncompressed RGBA8 with
mips this is ~0.6 GB of VRAM; GPU block compression (BC7/BC5) would cut it by 4x. The interior
("cabin") atlas carries occlusion only, baked as sky visibility through the windscreen (60 m AO
distance, glass removed from the occluders) so the flight deck is not lit like the outside. Lens
materials carry the light colour as emissive (1 = 500 cd/m² in the runtime) and a `wingsim_light`
extra (`nav_left`, `nav_right`, `nav_tail`, `beacon`) for the light system to drive.

`preview_lookdev.py model.glb out_prefix` renders the exported GLB in Cycles under a midday sky
(front/rear 3/4, wing, nacelle, gear, doors, belly, tail). Cycles ignores backface culling, so it
nudges coincident double-sided skins apart and lets rays pass culled back faces first.

`preview_pose.py` deflects every surface (and lowers/extends the boom, retracts the gear, or bends
the wing rig) exactly as `animations.json` would, and renders fixed views. **Look at the PNGs**:
wrong signs and pivots are obvious there and nowhere else. `common/render.color_parts()` paints
each movable part in its own colour to check what a region captured.

## FlightGear models (`fgconvert/`, the A320 family)

A FlightGear aircraft is not source art to carve: its AC3D objects are already the parts, and its model XML says how
each moves. `fgconvert` converts both, reproducibly, into a WingSim parted model (research 14 E1;
`docs/AIRCRAFT_PACKAGES.md` "Model parts", "Flight deck"). The FlightGear sources stay outside git
(`assets/aircraft/FlightGear/A320-family`, revision in `data/aircraft/a320-214/import/A320-family.revision`).

```bash
tools/blender/a320/build.sh                         # every part and engine variant (Blender -t 4, one part at a time)
PARTS="engines" VARIANTS="cfm56" tools/blender/a320/build.sh   # one part; PARTS=none = stage 0 + assemble only
PREVIEW=1 tools/blender/a320/build.sh               # + pose renders in assets/aircraft/a320/work/preview_*.png
```

| Stage | Script | What it does |
|---|---|---|
| 0 | `fg_xml.py` (plain Python) | Reads the model XML as simgear does (PropertyList includes, `<offsets>`, sub-models, `<path>` resolution, aliases from the FDM's `-main.xml`) into a scene tree of AC3D objects under animation nodes, in FlightGear's model frame (x aft, y right, z up; rotations right-handed about the axis). Untyped animations are groups; `locked-track` slaves become their own entries. |
| 2 | `stage_parts.py` (`run_part.py`, Blender) | Builds one part: the datum (nose tip and centre line from an exact fuselage section), static geometry merged per material, a node per animated object with its hinge frame (local X = rotation axis, positive = the configured deployment: TE/LE points decide the sign), display surfaces as named nodes, lamp objects tagged with a light ID per vertex (`_LIGHTID`), and the cockpit's pick volumes (oriented boxes from the clustered control geometry). |
| 3 | `stage_materials.py` | AC3D Phong + FlightGear effects → glTF PBR (roles: livery, metal, rubber, glass, lens, display placeholder); normal maps where the effect has one. |
| 3b | `stage_glass.py`, `PartBuilder.interior_shell` | The cockpit glass's second UV set (a planar projection per window) and procedural roughness map (wiper arcs, grime); the airframe's dark inner shell (the fuselage skin turned inward), so no window is see-through from outside. |
| 4 | `stage_rig.py` | The flexible-wing rig of `common/rig.py` (straight elastic axis option), wing objects skinned, engines and pylons attached to their wing bone. Tip devices held for both wings in one node (`WING_TIP_SPLIT`) are split by side onto the tip bone; movable surfaces longer than `SEGMENT_SPAN` are cut at the bone stations into segments (`<node>_s1…`) that each ride their bone and carry the original's animation; children attach by the centre of their geometry. |
| 5 | `stage_lod_export.py` | glTF export with tangents, `glb_post.py`; the flight deck's far LOD (`FAR_LOD`: decimated, untextured mean colours, no glass) as `flightdeck_far.glb`. |
| 5b | `assemble.py`, `cockpit.py`, `cockpit_doc.py` (plain Python) | `animations.json` (FlightGear properties → bus variables through the package's map — its `model` section for the exterior: surfaces, flaps, slats, gear doors on the WingSim variables — and `FgPropertyPath`, with unit factors; every binding has a producer or is reported; exterior animations never read the imported graph's own state), `model/engine_<variant>.animations.json`, `model/model.json`, `cockpit.json` (controls by interaction kind, annunciators by light ID with their FlightGear conditions and emission colour, displays, eye points) and `model/CONVERT.md`, the report of everything left at rest or not converted. |

The aircraft configuration (`a320/config.py`) holds what the XML does not say: the datum section, part membership,
names (`NAME_MAP`), deployment signs (`POSITIVE`), the rig stations, display objects and resolutions, the eye point,
objects to drop, and the corrections measured against the Airbus documents (main gear track). A rebuild with the same
sources is byte-identical (checked on `engine_cfm56.glb` with `sha256sum`). `preview_pose.py` poses the exported parts
with the package's own bindings through `common/pose.py`: every surface at both extremes, gear up/transit/down and
compressed, reversers open, doors open.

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
- Measured after scaling to the published length (factor 1.0214): length 41.53 m (41.53), span 44.43 m
  (39.88), height 12.95 m (12.70). The source wings are ~11 % too long while the chords, the planform area
  ratio and the fuselage match: the trapezoidal reference area is 252 m² against 226 m² published, and a
  span-only correction gives exactly 226 m², 7.0° dihedral (7°) and 36° c/4 sweep (35°). Stage 2 therefore
  ends with `common/planform.stretch_span`: |x| outboard of the side of body (2.05 m) is mapped by
  K = 0.8873 on the wing structure (wing, flaps, ailerons, spoilers, root doors, the few wing-root pieces in
  the fuselage), hinge frames included; engines with their pylons and the main gear are translated rigidly
  with their attachment point (engines at ±9.18/±14.42 m, gear track 6.65 m). The tailplane keeps its
  modelled span. Final span 39.88 m; table in `data/aircraft/kc135r/README.md`.
- Removed: the HF antenna wire from the fin to the cabin roof and its fittings (17 pieces).
- No thrust reversers are created: the KC-135R's F108 (CFM56) installation has none. The separate
  lower leading-edge panels are kept static (no slats/Krueger flaps are animated).
- Spoilers: two outboard plates and one inboard plate per wing (`spoiler_R1..3`); a second inboard region
  only caught a 4-triangle sliver with a chordwise "hinge" and was dropped.

## E-3A notes

- Source: Sketchfab "Boeing E-3A Sentry AWACS" (Muhamad Mirza Arrafi, CC-BY-4.0), 14 meshes / 11
  textured materials, 7 008 loose pieces after welding, no antenna wires. Built by
  `tools/blender/e3a/build.sh` (`PREVIEW=1` adds the pose renders, a part-colour pass and the bent rig).
- Orientation: the source has the nose at -X and the right wing at +Y; stage 1 turns it +90 deg about
  Z (a rotation, no mirror: the roundel/"USAF" placement and the green right-wing lens confirm it).
  Centre line = mid-height of the fuselage skin at 30 % of the length (the double-lobe section is 3.82 m
  wide, 4.45 m tall).
- Scaled to the published length 46.61 m (factor 1.0038): span 44.67 m (published 44.42 m, +0.6 %:
  left as is, below the 1 % threshold; the planform is not stretched like the KC-135R's).
- Two dimensional errors in the source, corrected in stage 1 (`fixes.py`, values in `config.py`):
  * Rotodome 9.64 m across and 1.67 m thick: rescaled to 9.14 x 1.83 m (30 ft x 6 ft, USAF fact
    sheet), radially about its own axis and in height about its bottom so it stays on the struts.
  * Landing gear legs ~1 m too long: the extended-gear height was 13.83 m (published 12.60 m on the
    ground) with the fin and fuselage identical to the KC-135R model, whose height checks out; the
    main wheels hung 2.1 m below the fuselage bottom instead of ~1.2 m. Each leg is compressed along z
    between its trunnion and the wheels (main by 0.98 m, nose by 0.47 m; wheels and bogies move
    rigidly, the leg doors follow). Result: wheel bottoms at z = -3.39 m, extended-gear height 12.85 m,
    i.e. 12.60 m with ~0.25 m of static strut + tyre compression.
- Every movable surface except the Krueger flaps is already a separate piece; the regions only have
  to contain the piece centres (no cuts). Spoilers: one upper-surface plate ahead of each flap
  (`spoiler_R1` between the engines, `spoiler_R2` inboard). Ailerons: outboard (two segments + tab)
  and inboard (between the engines). Krueger flaps: the lower leading-edge strips in three spans
  (outboard, between the engines, inboard), hinged at their forward edge, positive = leading edge down.
  Large wing skins are claimed before leftovers are absorbed (the source layers skins over the
  surfaces, so a skin centre can lie on an aileron).
- Fans: both TF33 fan stages and the spinner. Rotodome: node `rotodome`, origin on the rotation axis
  at the dome centre (0, 30.36, 6.66), local X = +Z up, positive = counter-clockwise seen from above.
- The source's long aft-pointing wingtip probes (4.8 m) are kept static on the wing.


## Scale check across aircraft

`tools/blender/e3a/compare_scale.py` imports exported models side by side (noses aligned, 10 m ground
grid) and renders plan and front views, printing each model's length, span and height:

```bash
blender -b --python tools/blender/e3a/compare_scale.py -- /tmp/scale \
  "737 MAX 8=data/aircraft/b737-max8/model/model.glb" "KC-135R=data/aircraft/kc135r/model/model.glb" \
  "E-3A=data/aircraft/e3a/model/model.glb"
```

Current result (gear extended): 737 MAX 8 39.52 × 35.92 m (published 39.52 × 35.92 m incl. winglets),
KC-135R 41.53 × 39.88 m (41.53 × 39.88), E-3A 46.61 × 44.67 m (46.61 × 44.42). Every package states its
published dimensions in `package.json` (`dimensions`) and `tests/WingSim.Tests/AircraftScaleTests.cs` measures the
exported glb against them (±1 %; the height on the ground after the physics settle), so this script is now for
looking, not for checking.

The 737 source modelled the AT winglet's lower feather almost flat (24° below its root, tip at |x| 18.29 m: span
36.58 m, +1.8 %) while the wing and the upper feather are right. Stage 2 cants it down about its root
(`common/planform.cant_lower_tip_device`, ~27° more, ~51° below the horizontal as on the airplane) until the tip
is on the published half-span; `glb_compare.py` shows only the `wing_L/R` bounds moving (0.33 m).
