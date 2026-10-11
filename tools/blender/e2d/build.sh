#!/usr/bin/env bash
# Rebuilds the Grumman E-2D Advanced Hawkeye asset from the original Sketchfab source, fully reproducibly.
# Optional: PREVIEW=1 also renders the verification poses into assets/.../work/preview_*.png
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
src="$root/assets/aircraft/grumman_e-2d_advanced_hawkeye/grumman_e-2d_advanced_hawkeye.glb"
work="$root/assets/aircraft/grumman_e-2d_advanced_hawkeye/work"
mkdir -p "$work"

run() { blender -b "$@" 2>&1 | grep -E "^STAGE|^PREVIEW|Error|Traceback" | grep -v OpenColorIO || true; }

echo "== stage 1: import, weld, split loose parts, scale, orient, remove wires, size corrections"
run --python "$here/stage1_normalize.py" -- "$src" "$work/stage1.blend"
echo "== stage 2: props, rotodome, surfaces, wing fold, gear, doors, hook; hinge frames, hierarchy"
run "$work/stage1.blend" --python "$here/stage2_parts.py" -- "$work/stage2.blend"
echo "== stage 3: materials, glTF export"
run "$work/stage2.blend" --python "$here/stage3_rig_export.py" -- "$work/stage3.blend" "$root/data/aircraft/e2d/model/model.glb"
echo "== repair the tangents strict glTF loaders reject (degenerate UVs in the source)"
python3 -I "$here/../common/glb_tangents.py" "$root/data/aircraft/e2d/model/model.glb" --fix
if [[ "${PREVIEW:-0}" == "1" ]]; then
  echo "== preview renders"
  for pose in neutral deflected gear folded halffold; do
    run "$work/stage2.blend" --python "$here/preview_pose.py" -- "$work/preview_$pose" "$pose" texture
  done
fi
