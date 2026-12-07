#!/usr/bin/env python3
"""Copies every exercise of the F# track into its own folder, with the exemplar
or example solution in place of the stub. Usage: prepare-solutions.py <track> <dest>"""
import json
import shutil
import sys
from pathlib import Path

track, dest = Path(sys.argv[1]), Path(sys.argv[2])
dest.mkdir(parents=True, exist_ok=True)

for kind in ("concept", "practice"):
    for exercise in sorted((track / "exercises" / kind).iterdir()):
        config = json.loads((exercise / ".meta" / "config.json").read_text())
        files = config["files"]
        target = dest / exercise.name
        if target.exists():
            shutil.rmtree(target)
        shutil.copytree(exercise, target)
        answers = files.get("exemplar") or files.get("example")
        for stub, answer in zip(files["solution"], answers):
            shutil.copyfile(exercise / answer, target / stub)
        print(exercise.name)
