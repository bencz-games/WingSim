#!/bin/bash
# One ad-hoc scene on both builds: the frozen DesktopGL reference binaries and the Vulkan build of this checkout.
#
#   tools/parity/pair.sh OUTDIR NAME [validate] -- GAME ARGS…
#
# Writes OUTDIR/gl/NAME.{png,log} and OUTDIR/vk/NAME.{png,log}; "validate" runs the Vulkan side under the Khronos
# validation layers and lists the VUIDs it reported. Each run holds the GPU lock.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"
out="$1"; name="$2"; shift 2
val=""
if [ "${1:-}" = "validate" ]; then val=1; shift; fi
[ "${1:-}" = "--" ] && shift
gl="${WINGSIM_GL_BIN:-/home/bencz/programming/WingSim/data/cache/parity/desktopgl-reference-bin}"
vk="$root/src/WingSim.Game/bin/Release/net10.0"
export WINGSIM_DATA_ROOT="${WINGSIM_DATA_ROOT:-$root/data}"
mkdir -p "$out/gl" "$out/vk"
(cd "$gl" && timeout 600 flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock ./WingSim "$@" --screenshot "$out/gl/$name.png") > "$out/gl/$name.log" 2>&1
echo "gl: $?"
(
  [ -n "$val" ] && export VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation
  cd "$vk" && timeout 600 flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock ./WingSim "$@" --screenshot "$out/vk/$name.png"
) > "$out/vk/$name.log" 2>&1
echo "vk: $?"
grep -o "VUID-[A-Za-z0-9_-]*" "$out/vk/$name.log" | sort | uniq -c
grep -E "Unhandled|Exception" "$out/vk/$name.log" | head -3
exit 0
