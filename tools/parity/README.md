# tools/parity: reference captures and rendering regression checks

The acceptance rule of the move to Vulkan (`docs/research/12-monogame-backend.md` §9.3), kept after the switch-over for
every rendering change: every image matches the reference captures of the former DesktopGL build (tag
`desktopgl-reference`, binaries and captures under `data/cache/parity`) or is better, and "better" is measured.

```bash
# The reference (once, from the tag desktopgl-reference; binaries and captures under data/cache/parity of the main checkout):
tools/parity/capture.sh <desktopgl bin> /home/bencz/programming/WingSim/data/cache/parity/desktopgl-reference
# A candidate (all scenes, or some by name):
tools/parity/capture.sh src/WingSim.Game/bin/Release/net10.0 /tmp/…/vulkan bench-clear night
python3 -I tools/parity/compare.py <reference dir> <candidate dir>
```

## `capture.sh`

- Runs each scene under both locks (build and GPU) and writes `<scene>.png` and `<scene>.log`, plus the frame dumps
  of the temporal checks and the ColorChecker report.
- The Vulkan build keeps the window of every capture hidden (`--hidden-window` is the default for `--screenshot`,
  `--dump-frames` and `--ui-screenshot`; `--show-window` shows it), so runs never open over the owner's desktop.
  `glitches.sh` passes `--hidden-window` explicitly. The frozen DesktopGL reference binaries predate the flag and still
  show their window.
- The fixed date and `--no-hud` make runs comparable.
- **Scenes:**
  - the benchmark views by day and in fog, each twice, to measure the run-to-run noise;
  - night, with TAA and with SMAA;
  - dusk, rain, overcast;
  - a scattered-cumulus approach and a broken-cloud cruise, each with an SMAA twin (`-smaa`: the same clouds without
    the TAA, for `cloudedges.py`), and `cumulus-still` (scattered cumulus over SBGR from the parked aircraft, a frame
    dump for the clouds' temporal grain and `--check-flicker`);
  - close orbits of the aircraft by day and by night;
  - `ghosts-cloud` and `ghosts-fog`: `--check-ghosts` over a cloud base and in fog (`--ghost-background`: every pixel at
    least that far is judged, not only the sky); the cloud count is dominated by the clouds' own grain (backlog R-FIX
    item 4);
  - `terrain-pass` and `terrain-pass-smaa`: a 737 flying past the hills of Rio, where the TAA left a hatched curtain
    beside the silhouettes (`hatch.py`; compare.py prints the box);
  - the checks: `--check-flicker`, `--check-ghosts`, `--check-haze`, `--check-night-colour`, and `lamps` (the A320 parked
    at SBGR at night, seen from behind with runway lights behind the fin and wing: `--check-lamps 2` and
    `--check-flicker 200` with `--still-lights`; the reference binaries predate both, so the scene has no reference);
  - `sunrise-sea`: a 737 off Rio at sunrise without clouds, the sun ~1.5° up over the sea (R-FIX item 11: the disc
    flattened by refraction, the glint path, the haze of the aerial slices);
  - `landing-lights`: the A320 on the runway at night with its landing, taxi and turnoff lights on, seen from beside
    the nose: without a shadow map the landing lights' spill lit the forward fuselage through the wing-body fairing
    (R-FIX item 7);
  - `local-lights`: the A320 parked at SBGR at night, its fin lit by the logo lamps with strobes, beacon and the apron
    floodlights on (R-FIX item 2: the old budget of 12 local lights left the logo lamps out); the capture log prints the
    table and the lights per tile (`LocalLightGrid.Report`) and the `LightCulling` GPU time;
  - the ColorChecker scene;
  - three menu screens.

## `compare.py`

- **Per scene:** image difference (mean, p99, p99.9, % > 8 levels; amplified difference images in
  `<candidate>/diff/`) and the check values side by side: flicker ppm, ghosts, haze %, night K, EV100, ColorChecker
  mean ΔE00 of the measurement view and of the default transform.
- **GPU ms per section,** candidate − reference.
- **The noise floor** is the reference against itself (`bench-clear` vs `bench-clear-2`): a difference below it is "the
  same". Reference set of 2026-10-13: mean 0.66 level, p99 2.
- **The menu scenes animate** (clouds, the local clock), so they are compared by inspection.
- **night-colour is not comparable image for image** since the capture holds 150 warm-up frames under `--gpu-timing`
  (`WingSimGame.Capture.cs`, `GpuWarmupFrames`): the Vulkan build now meters the complete scene (EV100 0.2), the
  reference set holds the transient −6.3 of its 8-frame capture. Compare that scene in the steady state instead:
  `pair.sh OUT ncl -- <night-colour args> --frames 400` (both builds settle at EV100 0.24–0.33).

## `glitches.sh`

- `tools/parity/glitches.sh BIN OUTDIR [scene…]` runs `--check-glitches` on three scenes:
  - the setup-screen preview zoomed in on the A320 (60 → 12 m);
  - the same on the 737;
  - the A320 flight deck in flight.
- Each scene records 300–600 presented frames without synchronising (the runtime's asynchronous capture). The frames
  in flight overlap as in normal play.
- It fails on black or undrawn frames, and on regions (16 × 9 blocks) that jump by more than 8 levels and come back
  within four frames.
- The exit status is the number of failed scenes; frames are dumped as PPM under `OUTDIR/<scene>/`.
- Why: every check above reads frames with `GetData`, which waits for each frame. The races of research 12
  ("Corridas entre quadros em voo") showed only in normal play: the owner's video and the zoom runs.
- Closer than about 10 m the fuselage lettering crosses a block in fewer than four frames and counts as an excursion.
  The scenes stop at 12 m for that reason.

## Ad-hoc tools

- `pair.sh OUTDIR NAME [validate] -- ARGS…`: one scene with any command line on the reference binaries and on the
  Vulkan build of this checkout (`validate`: under the Khronos validation layers, VUIDs listed).
- `flickmap.py REF_FRAMES CAND_FRAMES [map.png]`: where a candidate flickers more than the reference (per band, block
  and row), from the frame dumps of two `--check-flicker` runs.
- `crop.py PAIR_DIR NAME X0 Y0 X1 Y1 [SCALE]`: a region of a `pair.sh` scene enlarged, DesktopGL over Vulkan over their
  signed difference.
- `cloudstats.py IMAGE BIAS [ROW0 ROW1]`: apparent reflectance πL/E of clouds and clear sky in a measurement-view
  screenshot (`--tonemap measurement --white-balance illuminant --exposure EV`): percentiles of the cloud pixels and
  their colour, for the cloud look audit (research 12).
- `tiling.py IMAGE [X0 Y0 X1 Y1] [MIN_LAG]`: repetition in a cloud field, the strongest autocorrelation peak of a
  straight-down view beyond one cloud (the command line is in the script): ≈ 0.43 with the old repeating shape
  lattice, ≈ 0.04 (noise floor) for a non-repeating field.
- `hatch.py IMAGE X0 Y0 X1 Y1 [MORE...]`: row and column alternation energy in a box (the hatched curtain a sliding
  silhouette left in the TAA history); the terrain-pass box is in the script.
- `lampstab.py FRAMES_DIR [LIMIT_PERCENT] [--skip N]`: every lamp's energy frame to frame from a frame dump in the
  measurement view (`--tonemap measurement --exposure 4`), for any build, the reference binaries included (which have no
  `--check-lamps`); the command line is in the script.
- `banding.py IMAGE X0 Y0 X1 Y1 [PERIOD_MIN PERIOD_MAX]`: fine banding in a region, the RMS of the luminance in the
  band of periods 3–8 px (radial FFT) and its share of the variance; compare the same region of the same scene
  between a candidate and the reference capture (backlog 08 §9.5: thin parallel bands on near cloud tops).
- `cloudedges.py --scenes DIR [TRUTH]` (also `IMAGE [BOX]`, `--frames DIR [BOX]`, `--self-test`): the cloud edges and
  grain of a capture set (R-FIX item 4), in each cloud scene's box: **stairs** (how much the edges snap to the pixel
  axes: cos 4θ of the local gradient minus that of the edge's course; compare one scene across builds, or a TAA capture
  with its `-smaa` twin, which shows the same clouds without the TAA), **width** (10–90 % edge width), **grain**
  (high-pass RMS on flat cloud pixels), **temporal** (frame-to-frame RMS on the flat pixels of a still camera's dump) and,
  against TRUTH, the **edge and flat error** to a supersampled reference of the same scenes:
  `CAPTURE_EXTRA="--cloud-reference 225 --size 3200x1800 --aa smaa" capture.sh BIN TRUTH broken-cruise
  scattered-approach` and `CAPTURE_EXTRA="--cloud-reference 225:history --size 3200x1800 --aa smaa" … cumulus-still`
  (`--cloud-reference ROWS[:history]`: the clouds marched for every pixel with the game's noise level of detail for ROWS
  rows; the history only for a still camera, where it does not lag). The cruise differs by about 0.2 level from run to
  run on the edge error: compare means of three runs. `CAPTURE_EXTRA` is appended to every scene of `capture.sh`.
- `mgfx_compare.py DIR_A DIR_B`: the shaders of two builds of the same effects (the `Shaders/*.xnb` of two content
  builds, MGFX 11 or 12): per effect the shader count, and per shader its stage, entry point, SPIR-V with the
  runtime's binding header, samplers, constant buffers and attributes, then the parameters and techniques. Used when the
  effect processor changes (`monogame/issues/007`: the fork's processor against upstream's, 142 shaders identical) and
  for a MonoGame update; exit status 1 on any difference.
