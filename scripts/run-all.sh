#!/bin/bash
# Runs every prepared solution in a fresh container, the way production does,
# and records the status and the wall time of each run.
# Usage: run-all.sh <image> <solutions-dir> <results-dir> [extra docker args...]
set -u
image=$1
solutions=$2
results=$3
shift 3
mkdir -p "$results"
: > "$results/times.tsv"

for dir in "$solutions"/*/; do
    slug=$(basename "$dir")
    out="$results/$slug"
    rm -rf "$out" && mkdir -p "$out"
    start=$(date +%s%N)
    docker run --rm --network none --read-only \
        --mount type=bind,src="$dir",dst=/solution \
        --mount type=bind,src="$out",dst=/output \
        --tmpfs /tmp:rw "$@" \
        "$image" "$slug" /solution/ /output/ > "$out/stdout.txt" 2> "$out/stderr.txt"
    code=$?
    end=$(date +%s%N)
    status=$(python3 -c "import json,sys; print(json.load(open(sys.argv[1]))['status'])" "$out/results.json" 2>/dev/null || echo missing)
    printf '%s\t%s\t%s\t%s\n' "$slug" "$status" "$(( (end - start) / 1000000 ))" "$code" >> "$results/times.tsv"
done

python3 - "$results/times.tsv" <<'PY'
import sys, statistics
rows = [l.rstrip("\n").split("\t") for l in open(sys.argv[1])]
times = sorted(int(r[2]) for r in rows)
p95 = times[min(len(times) - 1, int(round(0.95 * len(times))) - 1)]
print(f"solutions: {len(rows)}  pass: {sum(r[1] == 'pass' for r in rows)}")
print(f"median: {statistics.median(times):.0f} ms  p95: {p95} ms  mean: {statistics.mean(times):.0f} ms  max: {times[-1]} ms")
for r in rows:
    if r[1] != "pass":
        print("not passing:", r[0], r[1])
PY
