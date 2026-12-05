#!/usr/bin/env bash
# tools/warmup-check.sh OUTDIR [game args]: the effects rehearsal behind the loading card leaves nothing behind.
# Starts the mission twice with the same seed, with the rehearsal (default) and without it (I76_NO_WARMUP=1), and compares
# I76_WARM_CHECK's lines at the first picture (the rehearsal's nodes left: 0; every node, light, particle system and sound
# player in the tree; the smoke's random streams) and the first pictures themselves. Exit status 0 when the lines match.
#   e.g. tools/warmup-check.sh /tmp/wc --melee --mission m01 --drive vppt15.vcf
# Godot's own random stream is left out of the comparison: other threads draw from it, so it differs between two starts anyway.
# The pictures differ where something moves with the frame count (plants in the wind): the rehearsal's frames come first.
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd)
out=$1; shift
mkdir -p "$out"
: "${I76_SHOT_FRAMES:=60}" "${I76_SHOT_FPS:=30}"
export I76_SHOT_FRAMES I76_SHOT_FPS I76_WARM_CHECK=1 I76_WARM_CHECK_LIST=all
for w in on off; do
    nw=0; [ $w = off ] && nw=1
    I76_NO_WARMUP=$nw I76_WARM_CHECK_SHOT="$out/first-$w.png" "$here/tools/shot.sh" "$out/last-$w.png" --seed 7 "$@" >"$out/$w.log" 2>&1 || true
    grep -a '^warm check' "$out/$w.log" | grep -v 'a second in' | sed 's/@[A-Za-z0-9]*@[0-9]*/@N/g; s/godot rand [0-9]*,//; s/; up .*//' | sort >"$out/$w.txt"
done
grep -a 'effects warm-up:' "$out/on.log" || true
if [ ! -s "$out/on.txt" ]; then echo "warmup-check: no warm check lines (see $out/on.log)"; exit 2; fi
if diff "$out/on.txt" "$out/off.txt" >"$out/diff.txt"; then echo "warmup-check: the same with the rehearsal and without"; else echo "warmup-check: DIFFERENT (see $out/diff.txt)"; exit 1; fi
