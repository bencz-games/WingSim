#!/usr/bin/env bash
# Rebuilds the Boeing 737 MAX 8 asset from the original Sketchfab source, fully reproducibly.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
src="$root/assets/aircraft/b737/source/boeing_737_max_8_free_3d_model.glb"
work="$root/assets/aircraft/b737/work"
mkdir -p "$work"

run() { blender -b "$@" 2>&1 | grep -E "^STAGE|Error|Traceback" | grep -v OpenColorIO || true; }

echo "== stage 1: import, flatten, scale, orient"
run --python "$here/stage1_normalize.py" -- "$src" "$work/stage1.blend"
echo "== stage 2: split into animated parts, pivots, hierarchy"
run "$work/stage1.blend" --python "$here/stage2_parts.py" -- "$work/stage2.blend"
echo "== stage 3: PBR materials, wing rig + skin, glTF export"
run "$work/stage2.blend" --python "$here/stage3_rig_export.py" -- "$work/stage3.blend" "$root/data/aircraft/b737-max8/model/model.glb"
