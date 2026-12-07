#!/usr/bin/env python3
"""Prints a short view of every results.json under a folder written by run-all.sh.
Usage: show-results.py <results-dir>"""
import json
import sys
from pathlib import Path


def short(text, limit=160):
    text = (text or "").replace("\n", " | ")
    return text if len(text) <= limit else text[:limit] + "..."


for folder in sorted(Path(sys.argv[1]).iterdir()):
    file = folder / "results.json"
    if not file.exists():
        if folder.is_dir():
            print(f"{folder.name}: no results.json")
        continue
    results = json.loads(file.read_text())
    print(f"{folder.name}: version {results['version']}, status {results['status']}")
    if results.get("message"):
        print(f"    message: {short(results['message'], 400)}")
    for test in results.get("tests", []):
        line = f"    {test['status']:5} {test['name']}"
        if "task_id" in test:
            line += f" (task {test['task_id']})"
        print(line)
        if test.get("message"):
            print(f"          message: {short(test['message'])}")
        if test.get("output"):
            print(f"          output: {short(test['output'])}")
    leftovers = [p.name for p in folder.iterdir() if p.name not in ("results.json", "stdout.txt", "stderr.txt")]
    if leftovers:
        print(f"    left behind in the output folder: {leftovers}")
