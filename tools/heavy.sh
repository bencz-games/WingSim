#!/bin/bash
# Runs a heavy command (build, test, game capture, Blender) the way the owner's machine can take it. His i9-11900K
# reached 94 °C and the PC hard-froze under load (data/cache/thermal/thermal.log, 2026-10-15). So:
#   - both locks, so builds, tests and GPU runs never overlap;
#   - at most 8 logical CPUs (4 cores), at low priority;
#   - no AVX-512 in the .NET runtime (DOTNET_EnableAVX512F=0): AVX-512 raises the 11900K's power and heat sharply.
#
#   tools/heavy.sh dotnet build WingSim.sln -m:2 -nodeReuse:false -p:UseSharedCompilation=false
#   tools/heavy.sh dotnet test WingSim.sln --no-build -- RunConfiguration.MaxCpuCount=2
#   HEAVY_NO_LOCK=1 tools/heavy.sh tools/parity/glitches.sh …   # scripts that take the locks themselves
set -u
cpus="0-$(( $(nproc) < 8 ? $(nproc) - 1 : 7 ))"
export DOTNET_EnableAVX512F=0
if [ "${HEAVY_NO_LOCK:-0}" = 1 ]; then
  exec nice -n 10 taskset -c "$cpus" "$@"
fi
exec flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock \
  nice -n 10 taskset -c "$cpus" "$@"
