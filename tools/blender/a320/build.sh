#!/usr/bin/env bash
# Converts the FlightGear A320 family (assets/aircraft/FlightGear/A320-family, GPL-2.0-only) into the WingSim package
# data/aircraft/a320-214, reproducibly (research 14 E1 §7):
#   stage 0  fg_xml.py         model XML of each engine variant -> scene tree + animations (work/scene_<variant>.json)
#   stages 2-5 run_part.py     Blender headless, one part at a time: airframe (with the wing rig), engines of every
#                              variant, flight deck -> data/aircraft/a320-214/model/*.glb + work/out/*.part.json
#   stage 5b assemble.py       animations.json, model/engine_<variant>.animations.json, cockpit.json, model/CONVERT.md
# PREVIEW=1 also renders the pose checks (preview_pose.py) into work/preview_*.png.
# PARTS="airframe engines flightdeck" and VARIANTS="cfm56 v2500 leap1a pw1100g" narrow a rebuild.
# Blender runs headless with 4 threads, one instance at a time (the owner's machine freezes under full load).
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../../.." && pwd)"
fg="$root/assets/aircraft/FlightGear/A320-family"
work="$root/assets/aircraft/a320/work"
pkg="$root/data/aircraft/a320-214"
conv="$root/tools/blender/fgconvert"
cfg="$here/config.py"
variants="${VARIANTS:-cfm56 v2500 leap1a pw1100g}"
parts="${PARTS:-airframe engines flightdeck}"
mkdir -p "$work/out" "$pkg/model"
export PYTHONUNBUFFERED=1

if [[ ! -d "$fg" ]]; then
  echo "missing $fg (git-ignored source: clone https://github.com/legoboyvdlp/A320-family at revision $(cat "$pkg/import/A320-family.revision" 2>/dev/null || echo 2509))" >&2
  exit 1
fi

blend() { blender -b -t 4 --python "$@" 2>&1 | grep -E "^STAGE|^PREVIEW|Error|Traceback|^  File|line [0-9]+" | grep -v -E "OpenColorIO" || true; }
xml_of() { python3 -I -c "import importlib.util,sys; s=importlib.util.spec_from_file_location('c','$cfg'); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.VARIANTS['$1']['xml'])"; }

echo "== stage 0: model XML -> scene trees"
for v in $variants; do
  python3 -I "$conv/fg_xml.py" "$fg" "$(xml_of "$v")" "$work/scene_$v.json" --alias-from A320-main.xml \
    --skip 'Models/(Services|Autopush)/' --skip 'A320-groundservices' --skip 'Models/Effects/Particles/'
done

for part in $parts; do
  case "$part" in
    airframe)   echo "== airframe (cfm56 scene): parts, pivots, materials, wing rig, export"
                blend "$conv/run_part.py" -- "$cfg" airframe cfm56 "$work/scene_cfm56.json" "$pkg/model/airframe.glb" "$work/out/airframe.part.json" ;;
    engines)    for v in $variants; do
                  echo "== engines $v"
                  blend "$conv/run_part.py" -- "$cfg" engines "$v" "$work/scene_$v.json" "$pkg/model/engine_$v.glb" "$work/out/engines_$v.part.json"
                done ;;
    flightdeck) echo "== flight deck: merged static geometry, controls, light IDs, pick volumes"
                blend "$conv/run_part.py" -- "$cfg" flightdeck cfm56 "$work/scene_cfm56.json" "$pkg/model/flightdeck.glb" "$work/out/flightdeck.part.json" ;;
  esac
done

echo "== assemble: animations, model manifest, cockpit, report"
python3 -I "$conv/assemble.py" "$cfg"

if [[ "${PREVIEW:-0}" == "1" ]]; then
  echo "== preview: pose renders"
  blend "$here/preview_pose.py" -- "$cfg" "$work/preview"
fi
ls -l "$pkg/model"/*.glb
