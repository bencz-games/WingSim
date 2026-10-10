#!/usr/bin/env bash
# Rebuilds the Boeing E-3A Sentry asset from the original Sketchfab source, fully reproducibly.
# Optional: PREVIEW=1 also renders the verification poses into assets/.../work/{preview,parts}_*.png
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
src="$root/assets/aircraft/e-3a_sentry/boeing_e-3a_sentry_awacs.glb"
work="$root/assets/aircraft/e-3a_sentry/work"
mkdir -p "$work"

run() { blender -b "$@" 2>&1 | grep -E "^STAGE|^PREVIEW|Error|Traceback" | grep -v OpenColorIO || true; }

echo "== stage 1: import, weld, split loose parts, orient, scale, fix rotodome and gear legs"
run --python "$here/stage1_normalize.py" -- "$src" "$work/stage1.blend"
echo "== stage 2: select parts, hinge frames, hierarchy"
run "$work/stage1.blend" --python "$here/stage2_parts.py" -- "$work/stage2.blend"
echo "== stage 3: PBR materials, wing rig + skin, glTF export"
run "$work/stage2.blend" --python "$here/stage3_rig_export.py" -- "$work/stage3.blend" "$root/data/aircraft/e3a/model/model.glb"
if [[ "${PREVIEW:-0}" == "1" ]]; then
  echo "== preview renders"
  for pose in neutral deflected gear; do
    run "$work/stage2.blend" --python "$here/preview_pose.py" -- "$work/preview_$pose" "$pose" texture
  done
  run "$work/stage2.blend" --python "$here/preview_pose.py" -- "$work/parts_deflected" deflected parts
  run "$work/stage3.blend" --python "$here/preview_pose.py" -- "$work/preview_bend" bend texture
fi
