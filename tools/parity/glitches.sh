#!/bin/bash
# Frame-glitch regression check WITHOUT synchronising read-back (--check-glitches: the runtime's asynchronous frame
# capture, frames in flight overlapping as in normal play). Fails on black or undrawn frames and on regions that jump
# and come back within four frames (a pavement layer missing for a frame, the top of the screen flickering).
#
#   tools/parity/glitches.sh BIN OUTDIR [scene…]
#
# BIN is the directory of the WingSim executable (e.g. src/WingSim.Game/bin/Release/net10.0). Each scene writes
# OUTDIR/<scene>.log and its frames as OUTDIR/<scene>/frame_NNNN.ppm. Exit status: the number of failed scenes.
# Every run holds both locks (a build never overlaps a capture on the owner's machine).
set -u
bin="$1"; out="$2"; shift 2
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
export WINGSIM_DATA_ROOT="${WINGSIM_DATA_ROOT:-$root/data}"
COMMON="--airport SBGL --time 14:00 --weather clear --aa smaa --quality ultra --size 1920x1024"
declare -A SCENES=(
  # The owner's report (2026-10-14): the setup-screen preview zoomed in on the A320 flickered.
  [setup-zoom-a320]="--aircraft a320-214 $COMMON --glitch-zoom 60,12 --check-glitches 600"
  [setup-zoom-737]="--aircraft b737-max8 $COMMON --glitch-zoom 60,12 --check-glitches 600"
  [flight-cockpit-a320]="--fly --aircraft a320-214 $COMMON --camera cockpit --check-glitches 300"
)
ORDER=(setup-zoom-a320 setup-zoom-737 flight-cockpit-a320)
[ $# -gt 0 ] && ORDER=("$@")
mkdir -p "$out"
failed=0
for scene in "${ORDER[@]}"; do
  args="${SCENES[$scene]:-}"
  if [ -z "$args" ]; then echo "unknown scene $scene" >&2; failed=$((failed + 1)); continue; fi
  rm -rf "${out:?}/$scene"; mkdir -p "$out/$scene"
  # shellcheck disable=SC2086
  (cd "$bin" && timeout 1500 flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock \
    ./WingSim $args --hidden-window --glitch-dump "$out/$scene") > "$out/$scene.log" 2>&1
  status=$?
  echo "$scene: exit $status"
  grep -A6 "Glitch check" "$out/$scene.log" | head -7
  [ $status -eq 0 ] || failed=$((failed + 1))
done
exit $failed
