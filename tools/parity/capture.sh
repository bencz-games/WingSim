#!/bin/bash
# Captures scenes with one build of the game: the regression scenes and the owner's-path scene matrix.
#
#   tools/parity/capture.sh BINDIR OUTDIR [NAME... | @GROUP...]
#
# BINDIR holds the WingSim executable; OUTDIR receives one PNG and one log per scene (plus the frame dumps of the
# temporal checks and the ColorChecker report). Without NAMEs the regression scenes run (@regression). Groups:
#   @regression  the checks kept from the move to Vulkan (benchmark views, night, clouds, ghosts, lamps, terrain pass…)
#   @core        the owner's paths with an open defect (FECHA 4.11–4.16, 5.1): run on every rendering increment
#   @matrix      the whole matrix: views {p preview, c cockpit, f flight orbit, x chase} × conditions {clear, scattered,
#                overcast, rain, storm, fog, realwx (the frozen SBRJ weather of 2026-10-16)} × times {day, lowsun, dusk,
#                night}: run before a report
# What a capture is compared with: the real reference photographs of the same condition (data/cache/reference-photos,
# tools/parity/refphoto.py) are the target; a capture set of the previous main is only the no-regression check
# (tools/parity/compare.py). Each run holds the build and GPU locks, so nothing else times the GPU meanwhile.
# CAPTURE_EXTRA is appended to every scene's arguments (CAPTURE_EXTRA=--cloud-reference: the clouds' full-resolution
# reference, cloudedges.py).
set -u
bin="$(cd "$1" && pwd)"; mkdir -p "$2"; out="$(cd "$2" && pwd)"; shift 2
exe="$bin/WingSim"
[ -x "$exe" ] || { echo "no executable at $exe" >&2; exit 2; }
mkdir -p "$out"
here="$(cd "$(dirname "$0")" && pwd)"
# The data of the checkout this script belongs to (scenery comes from the main checkout, see DataPaths).
export WINGSIM_DATA_ROOT="${WINGSIM_DATA_ROOT:-$(cd "$here/../../data" && pwd)}"
# The frozen real weather of the owner's cloud video (FECHA 4.13), outside git; the main checkout's copy.
SNAPSHOT="${WINGSIM_WEATHER_SNAPSHOT:-/home/bencz/programming/WingSim/data/cache/parity/weather/sbrj-2026-10-16T0609Z}"
DATE="--date 2026-10-11"

# ---- Regression scenes: name | arguments. Fixed date; --no-hud on every flight scene; --gpu-timing where the scene is
# not a --benchmark (which implies it).
regression=(
  "bench-clear|--benchmark clear"
  "bench-clear-2|--benchmark clear"
  "bench-fog|--benchmark fog"
  "bench-fog-2|--benchmark fog"
  "night|--benchmark clear --time 21:00"
  "night-smaa|--benchmark clear --time 21:00 --aa smaa"
  "dusk|--benchmark clear --time 18:30"
  "rain|--benchmark clear --weather rain --time 14:00"
  "overcast|--benchmark clear --weather overcast --time 10:00"
  "scattered-approach|--start approach --weather scattered --time 15:00 --no-hud --gpu-timing --frames 240 $DATE"
  "scattered-approach-smaa|--start approach --weather scattered --time 15:00 --no-hud --gpu-timing --frames 240 --aa smaa $DATE"
  "broken-cruise|--start cruise --weather broken --time 12:00 --no-hud --gpu-timing --frames 240 $DATE"
  "broken-cruise-smaa|--start cruise --weather broken --time 12:00 --no-hud --gpu-timing --frames 240 --aa smaa $DATE"
  "cumulus-still|--benchmark clear --weather scattered --time 14:00 --frames 60 --dump-frames {out}/cumulus-still-frames --check-flicker 200"
  "aircraft-close|--benchmark clear --camera orbit --orbit 210,8,45"
  "aircraft-night-close|--benchmark clear --time 21:00 --camera orbit --orbit 160,6,40"
  "cockpit-roll|--aircraft a320-214 --position -23.50,-46.55,900,60 --camera cockpit --set controls.roll=0.35 --sim-seconds 1 --frames 90 --time 13:00 --no-hud $DATE"
  "cockpit-roll-smaa|--aircraft a320-214 --position -23.50,-46.55,900,60 --camera cockpit --set controls.roll=0.35 --sim-seconds 1 --frames 90 --time 13:00 --aa smaa --no-hud $DATE"
  "flicker|--benchmark clear --frames 60 --dump-frames {out}/flicker-frames --check-flicker 200"
  "ghosts|--aircraft b737-max8 --position -23.0,-45.0,10000,90 --clouds none --set controls.roll=1 --camera orbit --orbit 200,-12,70 --sim-seconds 2 --dump-frames {out}/ghosts-frames --frames 80 --check-ghosts 50 --no-hud $DATE"
  "ghosts-cloud|--aircraft b737-max8 --position -23.0,-45.0,10000,90 --clouds sc:8:3400:4000 --set controls.roll=1 --camera orbit --orbit 200,-40,70 --orbit-rate 45 --sim-seconds 2 --dump-frames {out}/ghosts-cloud-frames --frames 80 --check-ghosts 250 --ghost-background 500 --no-hud $DATE"
  "ghosts-fog|--aircraft b737-max8 --start runway --weather fog --time 08:00 --camera orbit --orbit 200,4,60 --orbit-rate 60 --dump-frames {out}/ghosts-fog-frames --frames 80 --check-ghosts 30 --ghost-background 200 --no-hud $DATE"
  "terrain-pass|--aircraft b737-max8 --position -22.953,-43.196,900,270 --camera orbit --orbit 160,4,70 --time 17:30 --frames 90 --no-hud --date 2026-10-15"
  "terrain-pass-smaa|--aircraft b737-max8 --position -22.953,-43.196,900,270 --camera orbit --orbit 160,4,70 --time 17:30 --frames 90 --aa smaa --no-hud --date 2026-10-15"
  "haze|--check-haze --aircraft b737-max8 $DATE"
  "lamps|--aircraft a320-214 --start runway --time 22:00 --camera orbit --orbit 90,3,45 --still-lights --sim-seconds 60 --frames 60 --dump-frames {out}/lamps-frames --check-flicker 200 --check-lamps 2 --gpu-timing --no-hud $DATE"
  "local-lights|--aircraft a320-214 --start runway --time 22:00 --camera orbit --orbit 150,8,55 --set lights.logo=1,lights.strobe=1,lights.beacon=1,lights.nav=1 --sim-seconds 60 --frames 150 --gpu-timing --no-hud $DATE"
  "landing-lights|--aircraft a320-214 --start runway --time 22:00 --camera orbit --orbit 200,-3,18 --set lights.landing.L=1,lights.landing.R=1,lights.taxi=1,lights.turnoff.L=1,lights.turnoff.R=1,lights.strobe=0,lights.beacon=0 --sim-seconds 30 --frames 60 --gpu-timing --no-hud $DATE"
  "sunrise-sea|--aircraft b737-max8 --position -22.95,-43.15,900,95 --camera orbit --orbit 90,3,45 --clouds none --time 05:35 --frames 90 --gpu-timing --no-hud --date 2026-10-15"
  "night-colour|--position -23.62,-46.85,5000,65 --time 21:00 --check-night-colour 4000 --no-hud --gpu-timing $DATE"
  "colorchecker|--scene colorchecker $DATE"
  "ui-aircraft|--ui-screenshot setup-aircraft"
  "ui-graphics|--ui-screenshot settings-graphics"
  "ui-pause|--ui-screenshot pause"
)

# ---- The owner's paths (CLAUDE.md, FECHA 4.11–4.16): the A320 at Santos Dumont (SBRJ) and over São Paulo, as he flies
# it, on the 2026-10-16 of his reports (SBRJ sunrise 05:19, sunset 17:57 local), at the local times his screenshots and
# HUD show (--time; each log prints the sun elevation). Views:
#   p  the setup-menu preview in orbit (the screen he looks at most), with its panels: --ui-screenshot setup-weather
#   c  the flight deck on final to SBRJ 20L over Guanabara Bay, 1 300 ft, looking at the panel and out of the windscreen
#   f  the aircraft in flight at 1 456 ft past Sugarloaf, orbit camera (his rain flight, owner-164/166/167)
#   x  chase camera in the climb at 13 700 ft out of SBRJ (owner-170: above and through the deck)
OWNER="--aircraft a320-214 --date 2026-10-16 --quality high --size 1600x900"
view_args() {
  case "$1" in
    p) echo "$OWNER --airport SBRJ --runway 20L --ui-screenshot setup-weather" ;;
    c) echo "$OWNER --position -22.858,-43.140,1300,200 --camera cockpit --head 0,-12,1 --no-hud --gpu-timing --frames 120" ;;
    f) echo "$OWNER --position -22.955,-43.165,1456,185 --camera orbit --orbit 160,4,70 --no-hud --gpu-timing --frames 120" ;;
    x) echo "$OWNER --position -23.02,-43.18,13700,182 --camera chase --no-hud --gpu-timing --frames 120" ;;
  esac
}
cond_args() {
  case "$1" in
    clear) echo "--weather clear" ;;
    scattered) echo "--weather scattered" ;;
    overcast) echo "--weather overcast" ;;
    rain) echo "--weather rain" ;;
    storm) echo "--weather thunderstorms" ;;
    fog) echo "--weather fog" ;;
    realwx) echo "--weather-snapshot $SNAPSHOT" ;;
  esac
}
time_args() {
  case "$1" in
    day) echo "--time 11:00" ;;      # sun ≈ 70°
    lowsun) echo "--time 06:15" ;;   # sun ≈ 12° (FECHA 4.12: the overcast at low sun)
    dusk) echo "--time 18:20" ;;     # sun ≈ −4°, civil twilight (FECHA 4.16: the cockpit at dusk)
    night) echo "--time 22:00" ;;
  esac
}
matrix=()
for v in p c f x; do
  for c in clear scattered overcast rain storm fog realwx; do
    for t in day lowsun dusk night; do
      matrix+=("m-$v-$c-$t|$(view_args $v) $(cond_args $c) $(time_args $t)")
    done
  done
done

# ---- Core: the defects of the owner's reports, with the metric each one is accepted on.
core=(
  # 4.12: the overcast at low sun glows orange (environment light of a sunrise sky); SBGR as reported, then SBRJ in rain
  # near sunrise (05:39 civil, sun 4°: "uma grande faixa amarela") and the storm (sun disc through the Cb, metal runway).
  "core-p-overcast-lowsun-sbgr|$OWNER --airport SBGR --runway 10L --ui-screenshot setup-weather --weather overcast --time 06:15"
  "core-p-rain-sunrise-sbrj|$(view_args p) --weather rain --time 05:39"
  "core-p-storm-lowsun-sbrj|$(view_args p) --weather thunderstorms --time 06:15"
  # 4.12, the sun's disc behind the storm: the flight orbit turned towards the sun (azimuth ≈ 100°, 12° up).
  "core-f-storm-sun-sbrj|$OWNER --position -22.955,-43.165,1456,185 --camera orbit --orbit 100,4,70 --no-hud --gpu-timing --frames 120 --weather thunderstorms --time 06:15"
  # 4.13: the owner's cloud video, frozen weather, the preview still: flicker (owner 774 ppm, criterion 46), stairs and
  # blocks at the skyline, arcs, sunlit Cu under the OVC050.
  "core-p-realwx-sbrj|$(view_args p) $(cond_args realwx) --time 09:39 --frames 90 --dump-frames {out}/core-p-realwx-sbrj-frames --check-flicker 46"
  # 4.14 and 4.15: the rain flight (flat grey, the white stripe and dark dashes on the horizon) and the climb through it.
  "core-f-rain-sbrj|$(view_args f) --weather rain --time 11:06"
  "core-x-rain-climb-sbrj|$(view_args x) --weather rain --time 11:08"
  # 4.11 and 4.16: the flight deck by day (grain in the sunlit penumbra, the owner's pose), at dusk and at night.
  "core-c-day-sp|$OWNER --position -23.43,-46.47,8500,122 --camera cockpit --head -30,-18,1 --time 14:05 --no-hud --gpu-timing --frames 120 --dump-frames {out}/core-c-day-sp-frames --check-flicker 200"
  "core-c-dusk-sbrj|$(view_args c) --weather clear --time 18:20"
  "core-c-night-sbrj|$(view_args c) --weather clear --time 22:00"
  # 5.1: the flight deck over São Paulo (research 12, the owner's video): GPU time at 1600x900 High.
  "core-c-city-perf|$OWNER --position -23.47,-46.56,3300,75 --camera cockpit --head 0,-26,0.8 --time 10:30 --weather clear --no-hud --gpu-timing --frames 240"
  # In motion: the flight orbit turning, scattered Cu (flicker and ghosts over the clouds).
  "core-f-scattered-motion|$(view_args f) --weather scattered --time 11:00 --orbit-rate 20 --frames 90 --dump-frames {out}/core-f-scattered-motion-frames --check-flicker 200 --check-ghosts 250 --ghost-background 500"
  # 4.6: the owner's video (2026-10-16 05:31): over São Paulo at dusk in dry haze, the orbit camera turning, a tall
  # silhouette left a comb of copies of itself in the haze behind it. Here the fin and the wing sweep across the haze
  # (the ghost check judges every pixel beyond 2 km, not only the sky).
  "core-f-haze-dusk-trail|$OWNER --position -23.50,-46.62,3000,90 --camera orbit --orbit 250,2,38 --orbit-rate 30 --time 17:45 --weather clear --no-hud --gpu-timing --frames 90 --dump-frames {out}/core-f-haze-dusk-trail-frames --check-ghosts 30 --ghost-background 2000"
)

all=("${regression[@]}" "${core[@]}" "${matrix[@]}")
want=()
for arg in "$@"; do
  case "$arg" in
    @regression) for e in "${regression[@]}"; do want+=("${e%%|*}"); done ;;
    @core) for e in "${core[@]}"; do want+=("${e%%|*}"); done ;;
    @matrix) for e in "${matrix[@]}"; do want+=("${e%%|*}"); done ;;
    *) want+=("$arg") ;;
  esac
done
[ ${#want[@]} -eq 0 ] && for e in "${regression[@]}"; do want+=("${e%%|*}"); done
list=" ${want[*]} "

for entry in "${all[@]}"; do
  name="${entry%%|*}"
  args="${entry#*|}"
  [[ "$list" != *" $name "* ]] && continue
  args="${args//\{out\}/$out}"
  args="$args ${CAPTURE_EXTRA:-}"
  # The simulator has no default aircraft type (the first installed package is used), so every scene names it.
  [[ "$args" == *--aircraft* ]] || args="--aircraft b737-max8 $args"
  start=$(date +%s)
  # shellcheck disable=SC2086  # the scene arguments are word-split on purpose
  (cd "$bin" && flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock "$exe" $args --screenshot "$out/$name.png") > "$out/$name.log" 2>&1
  code=$?
  echo "$name: exit $code, $(( $(date +%s) - start )) s"
done
