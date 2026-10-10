#!/usr/bin/env bash
# Rebuilds the Boeing 737 MAX 8 asset from the original Sketchfab source, fully reproducibly.
#   SKIP_BAKE=1  reuse the textures already in work/tex (stage 5 takes ~15-30 min on a CPU)
#   PREVIEW=1    also render the Cycles look-dev views into work/preview_*.png
#   WINGSIM_AO_SAMPLES=N (default 128), WINGSIM_CYCLES_DEVICE=CPU to force the CPU
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
src="$root/assets/aircraft/b737/source/boeing_737_max_8_free_3d_model.glb"
work="$root/assets/aircraft/b737/work"
glb="$root/data/aircraft/b737-max8/model/model.glb"
mkdir -p "$work"
export PYTHONUNBUFFERED=1

run() { blender -b "$@" 2>&1 | grep -E "^STAGE|^LOOKDEV|Error|Traceback" | grep -v -E "OpenColorIO|nvcc" || true; }

echo "== stage 1: import, flatten, scale, orient"
run --python "$here/stage1_normalize.py" -- "$src" "$work/stage1.blend"
echo "== stage 2: split into animated parts, pivots, hierarchy"
run "$work/stage1.blend" --python "$here/stage2_parts.py" -- "$work/stage2.blend"
echo "== stage 3: material families, wing rig + skin"
run "$work/stage2.blend" --python "$here/stage3_rig_export.py" -- "$work/stage3.blend"
echo "== stage 4: physical material roles, lightmap UV atlases"
run "$work/stage3.blend" --python "$here/stage4_surface.py" -- "$work/stage4.blend"
if [[ "${SKIP_BAKE:-0}" != "1" || ! -f "$work/tex/fuselage_orm.png" ]]; then
  echo "== stage 5: bake AO, structure normal maps, weathering (Cycles)"
  run "$work/stage4.blend" --python "$here/stage5_bake.py" -- "$work/tex"
fi
echo "== stage 6: textured materials, glTF export"
run "$work/stage4.blend" --python "$here/stage6_export.py" -- "$work/tex" "$glb" "$work/stage6.blend"
if [[ "${PREVIEW:-0}" == "1" ]]; then
  echo "== preview: Cycles look-dev renders of the exported GLB"
  run --python "$here/preview_lookdev.py" -- "$glb" "$work/preview"
fi
