#!/bin/bash
# Captures the backend parity reference set (docs/research/12-monogame-backend.md §9.3) with one build of the game.
#
#   tools/parity/capture.sh BINDIR OUTDIR [NAME...]
#
# BINDIR holds the WingSim executable (this checkout's build, or the DesktopGL reference binaries); OUTDIR receives one PNG and one log per scene
# (plus the frame dumps of the temporal checks). Without NAMEs every scene runs. Each run holds the GPU lock, so
# nothing else times the GPU meanwhile. Compare two capture sets with tools/parity/compare.py. CAPTURE_EXTRA is appended
# to every scene's arguments (CAPTURE_EXTRA=--cloud-reference: the clouds' full-resolution reference, cloudedges.py).
set -u
bin="$1"; out="$2"; shift 2
exe="$bin/WingSim"
[ -x "$exe" ] || { echo "no executable at $exe" >&2; exit 2; }
mkdir -p "$out"
# The data of the checkout this script belongs to (scenery comes from the main checkout, see DataPaths).
export WINGSIM_DATA_ROOT="${WINGSIM_DATA_ROOT:-$(cd "$(dirname "$0")/../../data" && pwd)}"
DATE="--date 2026-10-11"

# name | arguments. Fixed date everywhere; --no-hud on every flight scene; --gpu-timing where the scene is not a
# --benchmark (which implies it).
scenes=(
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

want=" $* "
for entry in "${scenes[@]}"; do
  name="${entry%%|*}"
  args="${entry#*|}"
  [ $# -gt 0 ] && [[ "$want" != *" $name "* ]] && continue
  args="${args//\{out\}/$out}"
  args="$args ${CAPTURE_EXTRA:-}"
  # The reference set was captured with the 737 MAX 8, then the default aircraft; the simulator no longer has a
  # default type (the first installed package is used), so every scene names it.
  [[ "$args" == *--aircraft* ]] || args="--aircraft b737-max8 $args"
  start=$(date +%s)
  # shellcheck disable=SC2086  # the scene arguments are word-split on purpose
  (cd "$bin" && flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock "$exe" $args --screenshot "$out/$name.png") > "$out/$name.log" 2>&1
  code=$?
  echo "$name: exit $code, $(( $(date +%s) - start )) s"
done
