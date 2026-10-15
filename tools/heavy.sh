#!/bin/bash
# Runs a heavy command (build, test, game capture, Blender) the way the owner's machine can take it. His i9-11900K
# reached 94 °C and the PC hard-froze under load (data/cache/thermal/thermal.log, 2026-10-15). So:
#   - both locks, so builds, tests and GPU runs never overlap;
#   - at most 4 physical cores with their hyper-threads (8 logical CPUs), at low priority. Linux numbers the first
#     thread of every core before the siblings (0-7 = cores 0-7 on the 11900K), so "CPUs 0-7" ran on all eight
#     cores at full turbo: 99 °C peaks at a load of 8 (thermal.log, 2026-10-15). The cores are picked from the
#     topology, leaving out the favoured Turbo Boost Max cores (the highest MAXMHZ: 5.3 GHz, the hottest);
#   - no AVX-512 in the .NET runtime (DOTNET_EnableAVX512F=0): AVX-512 raises the 11900K's power and heat sharply.
#
#   tools/heavy.sh dotnet build WingSim.sln -m:2 -nodeReuse:false -p:UseSharedCompilation=false
#   tools/heavy.sh dotnet test WingSim.sln --no-build -- RunConfiguration.MaxCpuCount=2
#   HEAVY_NO_LOCK=1 tools/heavy.sh tools/parity/glitches.sh …   # scripts that take the locks themselves
set -u
# Logical CPUs of up to 4 cores (all their threads), the cores with the lowest maximum clock first. Without lscpu, the
# first 8 logical CPUs.
cpus=$(lscpu -p=CPU,CORE,MAXMHZ 2>/dev/null | awk -F, '!/^#/ { c[$2] = c[$2] (c[$2] == "" ? "" : ",") $1; m[$2] = $3 }
  END { for (k in c) print m[k], k, c[k] }' | sort -n -k1,1 -k2,2 | head -4 | awk '{ print $3 }' | paste -sd, -)
[ -n "$cpus" ] || cpus="0-$(( $(nproc) < 8 ? $(nproc) - 1 : 7 ))"
export DOTNET_EnableAVX512F=0
if [ "${HEAVY_NO_LOCK:-0}" = 1 ]; then
  exec nice -n 10 taskset -c "$cpus" "$@"
fi
exec flock /tmp/claude-1000/wingsim-build.lock flock /tmp/claude-1000/wingsim-gpu.lock \
  nice -n 10 taskset -c "$cpus" "$@"
