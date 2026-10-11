#!/usr/bin/env bash
# Rebuilds the Lockheed P-3C Orion asset from the original Sketchfab source, fully reproducibly.
# Optional: PREVIEW=1 also renders the verification poses into assets/.../work/preview_*.png
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
src="$root/assets/aircraft/lockheed_p-3_orion_vp-11/lockheed_p-3_orion_vp-11.glb"
work="$root/assets/aircraft/lockheed_p-3_orion_vp-11/work"
mkdir -p "$work"

run() { blender -b "$@" 2>&1 | grep -E "^STAGE|^PREVIEW|Error|Traceback" | grep -v OpenColorIO || true; }

echo "== stage 1: import, weld, split loose parts, remove wires, scale, orient, size corrections"
run --python "$here/stage1_normalize.py" -- "$src" "$work/stage1.blend"
echo "== stage 2: select parts, hinge frames, hierarchy"
run "$work/stage1.blend" --python "$here/stage2_parts.py" -- "$work/stage2.blend"
echo "== stage 3: PBR materials, glTF export"
run "$work/stage2.blend" --python "$here/stage3_export.py" -- "$work/stage3.blend" "$root/data/aircraft/p3c/model/model.glb"
if [[ "${PREVIEW:-0}" == "1" ]]; then
  echo "== preview renders"
  for pose in neutral deflected gear; do
    run "$work/stage2.blend" --python "$here/preview_pose.py" -- "$work/preview_$pose" "$pose" texture
  done
fi
