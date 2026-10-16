#!/bin/bash
# One ad-hoc scene with any command line on a build of the game (default: this checkout's Release build).
#
#   tools/parity/run.sh OUTDIR NAME [validate] -- GAME ARGS…
#
# Writes OUTDIR/NAME.{png,log}; "validate" runs it under the Khronos validation layers and lists the VUIDs they
# reported. WINGSIM_BIN picks another build (e.g. the previous main's, for a no-regression pair). Holds both locks.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
out="$1"; name="$2"; shift 2
val=""
if [ "${1:-}" = "validate" ]; then val=1; shift; fi
[ "${1:-}" = "--" ] && shift
bin="${WINGSIM_BIN:-$root/src/WingSim.Game/bin/Release/net10.0}"
export WINGSIM_DATA_ROOT="${WINGSIM_DATA_ROOT:-$root/data}"
mkdir -p "$out"
(
  [ -n "$val" ] && export VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation
  cd "$bin" && timeout 900 flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock ./WingSim "$@" --screenshot "$out/$name.png"
) > "$out/$name.log" 2>&1
echo "$name: exit $?"
grep -o "VUID-[A-Za-z0-9_-]*" "$out/$name.log" | sort | uniq -c
grep -E "Unhandled|Exception" "$out/$name.log" | head -3
exit 0
