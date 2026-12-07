#!/usr/bin/env python3
"""Builds broken solutions from two exercises of the track, to check that the
runner reports them correctly. Usage: make-fixtures.py <track> <dest>"""
import shutil
import sys
from pathlib import Path

track, dest = Path(sys.argv[1]), Path(sys.argv[2])
leap = track / "exercises/practice/leap"
lasagna = track / "exercises/concept/lucians-luscious-lasagna"


def make(name, exercise, solution_file, code):
    target = dest / name
    if target.exists():
        shutil.rmtree(target)
    shutil.copytree(exercise, target)
    if code is not None:
        (target / solution_file).write_text(code)


# name -> (exercise, file, code, expected status)
fixtures = {
    "leap-stub": (leap, "Leap.fs", None),
    "leap-some-fail": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) = year % 4 = 0\n"),
    "leap-all-fail": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) = year % 2 = 1 && year % 2 = 0 || year = 7\n"),
    "leap-syntax-error": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) = year % 4 = = 0 &&\n"),
    "leap-type-error": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) = \"yes\"\n"),
    "leap-missing-function": (leap, "Leap.fs", "module Leap\n\nlet isLeap (year: int) = year % 4 = 0\n"),
    "leap-empty-file": (leap, "Leap.fs", ""),
    "leap-infinite-loop": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) =\n    let mutable n = year\n    while n <> -1 do\n        n <- (n + 1) % 1000\n    true\n"),
    "leap-loop-in-one-test": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) =\n    let mutable n = year\n    while year = 1970 && n <> -1 do\n        n <- (n + 1) % 1000\n    year % 4 = 0 && (year % 400 = 0 || year % 100 <> 0)\n"),
    "leap-stack-overflow": (leap, "Leap.fs", "module Leap\n\nlet rec depth (n: int) : int = if n < 0 then 0 else 1 + depth (n + 1)\n\nlet leapYear (year: int) = if year = 1996 then depth year > 0 else year % 4 = 0 && (year % 400 = 0 || year % 100 <> 0)\n"),
    "leap-output": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) =\n    printfn \"checking %d\" year\n    eprintfn \"on stderr\"\n    year % 4 = 0 && (year % 400 = 0 || year % 100 <> 0)\n"),
    "leap-long-output": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) =\n    for i in 1 .. 200 do printfn \"line %d\" i\n    year % 4 = 0 && (year % 400 = 0 || year % 100 <> 0)\n"),
    "leap-exit": (leap, "Leap.fs", "module Leap\n\nlet leapYear (year: int) : bool = exit 3\n"),
    "leap-top-level-throw": (leap, "Leap.fs", "module Leap\n\nlet table : int list = failwith \"broken at load\"\n\nlet leapYear (year: int) = List.contains year table\n"),
    "lasagna-stub": (lasagna, "LuciansLusciousLasagna.fs", None),
    "lasagna-one-task-wrong": (lasagna, "LuciansLusciousLasagna.fs", (lasagna / ".meta/Exemplar.fs").read_text().replace("numberOfLayers * 2", "numberOfLayers * 3")),
}

for name, (exercise, file, code) in fixtures.items():
    make(name, exercise, file, code)
    print(name)
