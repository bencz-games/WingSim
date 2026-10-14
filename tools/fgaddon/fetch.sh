#!/bin/bash
# Downloads every FGAddon aircraft (FlightGear's official aircraft repository, trunk/Aircraft/<name>) into
# assets/aircraft/FlightGear/<name> (git-ignored source art), one `svn export` per aircraft:
#   - no .svn copy of every file (half the disk of a checkout);
#   - resumable: an aircraft is marked complete with a `.complete` file, and a re-run skips it;
#   - a folder that already exists without that marker is the owner's own copy (for example the git checkouts that the
#     A320 package is converted from) and is never overwritten;
#   - low CPU and I/O priority (the owner's machine freezes under sustained load).
#
#   tools/fgaddon/fetch.sh [LIST]     # LIST: a file of FGAddon folder names (e.g. tools/fgaddon/selection.txt);
#                                     # without it, every aircraft. Progress in assets/aircraft/FlightGear/_fgaddon_fetch.log
set -u
BASE=https://svn.code.sf.net/p/flightgear/fgaddon/trunk/Aircraft
LIST="${1:-}"
[ -n "$LIST" ] && LIST="$(cd "$(dirname "$LIST")" && pwd)/$(basename "$LIST")"
OUT="$(cd "$(dirname "$0")/../.." && pwd)/assets/aircraft/FlightGear"
LOG=$OUT/_fgaddon_fetch.log
mkdir -p "$OUT"
cd "$OUT"
if [ -n "$LIST" ]; then
  sed 's/#.*//; s/[[:space:]]*$//; /^$/d' "$LIST" > _fgaddon_list.txt
else
  curl -s "$BASE/" | grep -o 'href="[^"./][^"]*/"' | sed 's/href="//; s/\/"$//' > _fgaddon_list.txt
fi
total=$(wc -l < _fgaddon_list.txt)
n=0
echo "$(date) start: $total aircraft" >> "$LOG"
while read -r name; do
  n=$((n + 1))
  [ -f "$name/.complete" ] && continue
  if [ -d "$name" ]; then
    echo "$(date +%T) [$n/$total] $name exists (owner's copy), kept" >> "$LOG"
    continue
  fi
  rm -rf "$name.partial"   # an interrupted earlier run
  for try in 1 2 3; do
    if nice -n 15 ionice -c3 svn export -q --non-interactive "$BASE/$name" "$name.partial" 2>>"$LOG"; then
      mv "$name.partial" "$name"
      touch "$name/.complete"
      echo "$(date +%T) [$n/$total] $name $(du -sh "$name" | cut -f1)" >> "$LOG"
      break
    fi
    echo "$(date +%T) [$n/$total] $name failed (try $try)" >> "$LOG"
    rm -rf "$name.partial"
    sleep 30
  done
done < _fgaddon_list.txt
echo "$(date) done" >> "$LOG"
