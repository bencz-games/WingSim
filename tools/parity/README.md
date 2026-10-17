# tools/parity: scene captures, the owner's-path matrix and the no-regression check

What a rendering change is accepted against (`CLAUDE.md`, owner 2026-10-16): **real reference photographs of the same
condition** (`data/cache/reference-photos/<condition>/`, kept out of version control, sources in its `SOURCES.md`;
measured with `refphoto.py`), on **the owner's paths** (the scene matrix below). A capture set of the previous `main` is
only the no-regression check (`compare.py`), never the target. The former DesktopGL build is not a reference for
anything.

```bash
# The owner's paths with an open defect (every rendering increment), then the whole matrix (before a report):
HEAVY_NO_LOCK=1 tools/heavy.sh tools/parity/capture.sh src/WingSim.Game/bin/Release/net10.0 OUT @core
HEAVY_NO_LOCK=1 tools/heavy.sh tools/parity/capture.sh src/WingSim.Game/bin/Release/net10.0 OUT @matrix
# The regression scenes (the default), and the no-regression comparison with the previous main's set:
HEAVY_NO_LOCK=1 tools/heavy.sh tools/parity/capture.sh <previous main bin> BASE
HEAVY_NO_LOCK=1 tools/heavy.sh tools/parity/capture.sh src/WingSim.Game/bin/Release/net10.0 CAND
HEAVY_NO_LOCK=1 tools/heavy.sh python3 -I tools/parity/compare.py BASE CAND
```

## `capture.sh`

- `capture.sh BINDIR OUTDIR [NAME… | @regression | @core | @matrix]` runs each scene under both locks (build and GPU)
  and writes `<scene>.png` and `<scene>.log`, plus the frame dumps of the temporal checks and the ColorChecker report.
  Every capture keeps its window hidden (`--hidden-window` is the default for `--screenshot`, `--dump-frames` and
  `--ui-screenshot`).
- **The owner's paths** (`@matrix`, 112 scenes `m-<view>-<condition>-<time>`): the A320 on the 2026-10-16 of his reports,
  1600×900, High:
  - views: `p` the setup-menu preview in orbit at SBRJ 20L with its panels (`--ui-screenshot setup-weather`, the screen he
    looks at most), `c` the flight deck on final to SBRJ over Guanabara Bay at 1 300 ft, `f` the aircraft at 1 456 ft
    past Sugarloaf seen by the orbit camera (his rain flight), `x` the chase camera at 13 700 ft (his climb through the
    deck);
  - conditions: `clear`, `scattered`, `overcast`, `rain`, `storm` (the thunderstorm preset), `fog`, and `realwx`: the
    real weather of his cloud video **frozen** in `data/cache/parity/weather/sbrj-2026-10-16T0609Z` (GFS 00Z f004–f015
    subsets, METARs, TAFs), replayed offline by `--weather-snapshot` (the weather sources' requests all fail through
    `Simulation/Weather/OfflineHttpHandler` and they read the snapshot's cache; their clock is the simulated time, so
    the cache trim never touches it; `WINGSIM_WEATHER_SNAPSHOT` overrides the path);
  - times: `day` 11:00, `lowsun` 06:15, `dusk` 18:20, `night` 22:00 (local; each log prints the sun's elevation).
- **Core** (`@core`): the defects of his reports, each scene with the metric it is accepted on (FECHA 4.6, 4.11–4.16,
  5.1): the overcast at low sun at SBGR, rain near sunrise and the storm at SBRJ (4.12); the frozen real weather in the
  preview with a 90-frame dump and `--check-flicker 46` (4.13: his video measured 774 ppm; this scene measures 781 ppm
  in the sky above the horizon, 2026-10-16); his rain flight and climb (4.14, 4.15); the flight deck by day with a frame
  dump (4.11), at dusk and at night (4.16); the flight deck over São Paulo for GPU time (5.1); the flight orbit turning
  through scattered cumulus and past a tall silhouette in the dusk haze of São Paulo (flicker and ghosts in motion, 4.6).
- **Menu screens record like flights:** `--ui-screenshot SCREEN --dump-frames DIR --frames N` waits until the
  preview's terrain and city have streamed in (at most `--terrain-wait`), lets 120 frames converge, records N frames
  as the user sees them (the preview runs in real time, not on the capture's fixed step) and reports the same
  `--check-flicker` metric (the whole frame, panels included). The rain falling and the wet runway are part of what is
  measured: compare regions with `flickmap.py`.
- **Regression scenes** (`@regression`, the default): the benchmark views by day and in fog (twice each, the
  run-to-run noise), night with TAA and SMAA, dusk, rain, overcast; a scattered-cumulus approach and a broken-cloud
  cruise, each with an SMAA twin (`-smaa`: the same clouds without the TAA, for `cloudedges.py`); `cumulus-still`;
  close orbits by day and night; `ghosts`, `ghosts-cloud`, `ghosts-fog` (`--check-ghosts` over the sky, a cloud base and
  fog); `terrain-pass` and its SMAA twin (`hatch.py`); `haze`, `night-colour`, `lamps` (`--check-lamps`), `sunrise-sea`,
  `landing-lights`, `local-lights`, the ColorChecker scene and three menu screens.
- `CAPTURE_EXTRA` is appended to every scene (e.g. `--cloud-reference`, below).
- Every capture log has the light audit: a `Light:` line (sun, clear sky, the diffuse light at the camera and the
  ground, lux and xy) and an `Environment` line, the image-based lighting environment's luminance (cd/m²) by elevation
  over every azimuth and ±15° about the view, against the sky at the camera (E/π): what wet and glossy surfaces reflect.
  With `--tonemap measurement --exposure EV` a pixel's linear value × 2.5·2^EV/π is its luminance (cd/m²), so the
  rendered sky can be set against it. In the setup preview, boxes above y = 0.1 lie under the menu bar.

## `compare.py`

- **Per scene:** image difference (mean, p99, p99.9, % > 8 levels; amplified difference images in
  `<candidate>/diff/`) and the check values side by side: flicker ppm, ghosts, haze %, night K, EV100, ColorChecker
  mean ΔE00 of the measurement view and of the default transform.
- **GPU ms per section,** candidate − baseline.
- **The noise floor** is the baseline against itself (`bench-clear` vs `bench-clear-2`): a difference below it is "the
  same".
- **The menu scenes animate** (clouds, the local clock), so they are compared by inspection.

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

## Against reality: `refphoto.py` and `sheet.py`

- `refphoto.py measure IMAGE NAME=X0,Y0,X1,Y1 … [--json OUT]`: named regions of a photograph or a capture, measured
  the same way in linear light: luminance mean, median, p5, p95, contrast, chromaticity x, y and CCT, blue/red, and a
  "structure" figure (high-frequency RMS over the mean: fractus and density variation on a cloud base against a flat
  band); and the ratios between the regions' means.
- `refphoto.py check CAPTURE_JSON PHOTO_JSON… [--ratio A/B …] [--tolerance 0.15]`: the capture's ratios against the
  range the photographs of its condition span (exit 1 outside), and the chromaticities side by side. Only ratios inside
  one image and chromaticities are compared (a JPEG's tone curve is not linear); the photographs' EXIF exposure, when
  they have it, is kept in their JSON for the absolute level.
- The photographs and their measurements live in `data/cache/reference-photos/<condition>/` (kept out of version
  control; each source in `SOURCES.md`, the regions and values in `MEASUREMENTS.md` and `measurements.json`).
- `sheet.py OUT.png BEFORE.png AFTER.png X0,Y0,X1,Y1 [--scale 2] [PHOTO…]`: the review sheet of an increment, the same
  region before and after ×2 beside the reference photographs.

## Ad-hoc tools

- `run.sh OUTDIR NAME [validate] -- ARGS…`: one scene with any command line on this checkout's Release build, or on
  `WINGSIM_BIN` (`validate`: under the Khronos validation layers, VUIDs listed).
- `flickmap.py REF_FRAMES CAND_FRAMES [map.png]`: where a candidate flickers more than a baseline (per band, block
  and row), from the frame dumps of two `--check-flicker` runs.
- `cloudstats.py IMAGE BIAS [ROW0 ROW1]`: apparent reflectance πL/E of clouds and clear sky in a measurement-view
  screenshot (`--tonemap measurement --white-balance illuminant --exposure EV`): percentiles of the cloud pixels and
  their colour, for the cloud look audit (research 12).
- `tiling.py IMAGE [X0 Y0 X1 Y1] [MIN_LAG]`: repetition in a cloud field, the strongest autocorrelation peak of a
  straight-down view beyond one cloud (the command line is in the script): ≈ 0.43 with the old repeating shape
  lattice, ≈ 0.04 (noise floor) for a non-repeating field.
- `hatch.py IMAGE X0 Y0 X1 Y1 [MORE...]`: row and column alternation energy in a box (the hatched curtain a sliding
  silhouette left in the TAA history); the terrain-pass box is in the script.
- `lampstab.py FRAMES_DIR [LIMIT_PERCENT] [--skip N]`: every lamp's energy frame to frame from a frame dump in the
  measurement view (`--tonemap measurement --exposure 4`), for any build (also one older than `--check-lamps`); the
  command line is in the script.
- `banding.py IMAGE X0 Y0 X1 Y1 [PERIOD_MIN PERIOD_MAX]`: fine banding in a region, the RMS of the luminance in the
  band of periods 3–8 px (radial FFT) and its share of the variance; compare the same region of the same scene
  between a candidate and the baseline capture (backlog 08 §9.5: thin parallel bands on near cloud tops).
- `cloudedges.py --scenes DIR [TRUTH]` (also `IMAGE [BOX]`, `--frames DIR [BOX]`, `--self-test`): the cloud edges and
  grain of a capture set (R-FIX item 4), in each cloud scene's box: **stairs** (how much the edges snap to the pixel
  axes: cos 4θ of the local gradient minus that of the edge's course; compare one scene across builds, or a TAA capture
  with its `-smaa` twin, which shows the same clouds without the TAA), **width** (10–90 % edge width), **grain**
  (high-pass RMS on flat cloud pixels), **temporal** (frame-to-frame RMS on the flat pixels of a still camera's dump) and,
  against TRUTH, the **edge and flat error** to a supersampled reference of the same scenes:
  `CAPTURE_EXTRA="--cloud-reference 450 --size 3200x1800 --aa smaa" capture.sh BIN TRUTH broken-cruise
  scattered-approach` and `CAPTURE_EXTRA="--cloud-reference 450:history --size 3200x1800 --aa smaa" … cumulus-still`
  (`--cloud-reference ROWS[:history]`: the clouds marched for every pixel with the game's noise level of detail for ROWS
  rows; the history only for a still camera, where it does not lag). The cruise differs by about 0.2 level from run to
  run on the edge error: compare means of three runs. `CAPTURE_EXTRA` is appended to every scene of `capture.sh`.
- `mgfx_compare.py DIR_A DIR_B`: the shaders of two builds of the same effects (the `Shaders/*.xnb` of two content
  builds, MGFX 11 or 12): per effect the shader count, and per shader its stage, entry point, SPIR-V with the
  runtime's binding header, samplers, constant buffers and attributes, then the parameters and techniques. Used when the
  effect processor changes (`monogame/issues/007`: the fork's processor against upstream's, 142 shaders identical) and
  for a MonoGame update; exit status 1 on any difference.
