---
title: F# test runner written from scratch for speed
summary: A prototype Exercism F# test runner, built without reference to the existing one, that runs a solution in a median of 0.58 seconds on a t3.medium (container start included). Covers the design, how to build and run it, and the timing results against the production image.
---

This prototype is an Exercism test runner for F#, written from scratch with one goal: to run a solution as fast as possible while following version 3 of the [test runner interface](https://exercism.org/docs/building/tooling/test-runners/interface). The existing F# test runner was not read at any point. It was only run as a closed box at the end, to get comparison numbers.

## Results

Each solution ran in a fresh container on a t3.medium (2 vCPUs, 4 GB), with `docker run --rm --network none --read-only --tmpfs /tmp:rw` and the solution and output folders mounted. The times include starting the container, which takes about 290 ms on that machine for any image. The solutions are the 17 exemplars and 139 examples of [exercism/fsharp](https://github.com/exercism/fsharp).

| | Passing | Median | p95 | Image size |
| --- | --- | --- | --- | --- |
| This prototype | 156 of 156 | 578 ms | 980 to 1,174 ms | 256 MB |
| `exercism/fsharp-test-runner` (Docker Hub, `latest`) | 156 of 156 | 3,836 ms | 4,754 to 4,799 ms | 1.19 GB |

The p95 is a range because it moved between full runs (four runs of the prototype, two of the production image). The median stayed within 576 to 580 ms. The slowest solutions are the ones where the tests themselves take long to run: book-store (2.6 s), alphametics (2.4 s) and pythagorean-triplet (2.0 s).

Inside an already running container, bob takes about 270 ms from start to `results.json`, so container start is now half of the median.

Sixteen broken solutions (made by `scripts/make-fixtures.py`) gave these results:

- A syntax error, an empty file or a missing function gives the top-level status `error`, with the compiler's messages as the message.
- Failing assertions give `fail` on those tests and `fail` at the top level.
- A stub that throws gives `error` on each test and `fail` at the top level.
- A test with an endless loop is stopped after 5 seconds and gets `error`. The other tests still run. If every test loops, the run ends after 15 seconds with a result for every test.
- After a stack overflow or a call to `exit`, the tests that had finished keep their results, the test that was running gets `error`, and the later tests get `error` with a message that they did not run.

## Design

A normal F# test run goes through `dotnet test`: MSBuild loads, restores packages, starts the compiler, then starts a test host that loads xUnit and finds the tests. Nearly all of that time is start-up. This runner keeps the two parts that do real work, the compiler and the tests, and starts both at the same moment.

1. `bin/run.sh` starts two programs joined by a pipe: the compiler and the runner. The machine has two CPUs, so each gets one.
2. `fsc-aot` (`src/Fsc`) is the F# compiler (the FSharp.Compiler.Service package) built ahead of time into one native program with NativeAOT. It needs no .NET runtime and no JIT, so it starts in a few milliseconds. It compiles the solution and the tests file into one assembly in a scratch folder on `/tmp`. If the compile succeeds, it parses the source files with the compiler's parser to find each test's code, and writes `OK` and that code to the pipe. Otherwise it writes the error messages. For bob the compile takes about 160 ms. Across the 156 solutions the parse takes a median of 8 ms.
3. `runner` (`src/Runner`) is a normal .NET program, published self-contained with ReadyToRun code. While the compiler works, the runner starts .NET and runs a few sample tests so that FsUnit, xUnit's assertions and the JSON writer are loaded and compiled. Then it reads the compiler's report from the pipe.
4. The runner loads the new assembly, finds the tests by reflection (every method with an attribute that inherits `Xunit.FactAttribute`), calls them one at a time itself, and writes `results.json`. It uses xUnit's assertion library and no xUnit runner.

These choices each saved a measurable amount:

- **No MSBuild, no NuGet.** The runner reads the two lists it needs (source files and packages) from the `.fsproj` with a string scan. The packages used by the track are in the image.
- **Fewer references.** Importing all 167 .NET reference assemblies costs the compiler about 100 ms. `scripts/make-refs.fsx` builds a set of 17 that most solutions need, and a list of 824 words (namespace parts, type names and extension method names that only exist outside the 17). If a solution contains none of those words, it compiles against the 17. If that compile fails for any reason, the compiler runs again with all 167, so a solution can never fail because of the smaller set. Seven of the 156 solutions use the full set.
- **No garbage collection in the compiler.** The compiler lives for a fraction of a second, so `run.sh` lets it allocate 1 GB before the first collection.
- **Cheaper memory for the compiler.** It asks the kernel for 2 MB pages for its heap, which cut its page faults from 35,000 to 4,000. If the machine has huge pages turned off, the request does nothing.
- **Faster start of the native compiler.** It is linked for a fixed address with its data stored unpacked, so the loader has nothing to unpack or adjust (1.6 million addresses before, 234 after).
- **Compiler flags.** `--optimize-`, `--debug-`, `--nointerfacedata`, `--nooptimizationdata` and `--tailcalls+`. Tail calls stay on so that deep recursive solutions behave as they do in a release build.
- **A journal for crashes.** A stack overflow kills the process and cannot be caught. The runner writes each result to a small file on `/tmp` as the test finishes. If the runner dies, `run.sh` starts it again with `--recover` to write `results.json` from that file. This costs under a millisecond in a normal run.
- **A slow fallback.** If the native compiler crashes, the runner compiles the solution in its own process with the same compiler library. This path takes about 2 seconds and was never needed for the 156 solutions.

### What the runner implements from the interface

- **Top-level `status`.** `pass` if every test passed, `fail` if tests ran and any did not pass, and `error` (with `message`) if the solution did not compile or had no tests.
- **Per-test `status`.** `pass`, `fail` for a failed assertion (with xUnit's message), and `error` for any other exception, a timeout or a crash.
- **`task_id`.** The runner reads it from the `[<Task(n)>]` attribute on each test of a concept exercise. Practice exercises have none, so the key is left out.
- **`test_code`.** The compiler process parses the source files with FCS's parser (`src/Runner/TestSource.fs`). It finds each attributed `let` or `member` and takes its body, with the indentation removed, and sends the bodies to the runner through the pipe. All 2,348 tests of the 156 exercises get their code. If the compiler process dies, the runner parses the files itself.
- **`output`.** The runner captures what each test writes to stdout and stderr. It cuts it at 500 characters and adds "Output was truncated. Please limit to 500 chars".
- **Test order.** The results are in the order of the tests file.
- **Skipped tests.** The runner ignores `Skip = "..."`, so every test runs.
- **Other test features.** `[<UseCulture>]` (and any other before/after attribute), FsCheck `[<Property>]` tests (diamond), tests in classes (grep), and tests that return an `Async` or a `Task`.
- **Runtime rules.** The runner works with a read-only file system and no network. It writes only to the output folder and to `/tmp`. If `/tmp` is read-only, it uses `/dev/shm`, and then the output folder, and removes its scratch folder at the end.

### How unclear parts of the spec were read

- The spec says the top-level `error` is for when no test could run. A stub that throws in every test did run its tests, so the top level is `fail` and each test is `error`.
- The spec's examples use `error` on a test for an unexpected exception and `fail` for a failed expectation. A timeout and a crash are treated as `error`.
- The spec gives the whole run about 20 seconds. The runner stops one test after 5 seconds and the whole run after 15, so that it always writes a `results.json` itself.

### Limits of the prototype

- The packages are fixed to the ones the track uses today (xunit.v3, FsUnit.xUnit, FsCheck.Xunit.v3, FakeItEasy, FParsec, Aether, Exercism.Tests, Newtonsoft.Json). A new package in an exercise needs a change to `Compiler.fs` and the runner's project file.
- xUnit features that the track does not use (`[<Theory>]`, fixtures, test output helpers) are not implemented.
- A stuck test's thread is left running until the process exits, because .NET cannot stop a thread.
- The code was written for speed only.

## How to build and run

Build the image on a Linux x64 machine. The native compiler step needs about 6 GB of memory (RAM and swap together) and takes about 6 minutes on a t3.medium.

```
docker build -t fsharp-from-scratch .
```

Run one solution the way production does:

```
docker run --rm --network none --read-only \
  --mount type=bind,src=/path/to/solution,dst=/solution \
  --mount type=bind,src=/path/to/output,dst=/output \
  --tmpfs /tmp:rw \
  fsharp-from-scratch bob /solution/ /output/
```

To time every exemplar and example:

```
git clone https://github.com/exercism/fsharp track
scripts/prepare-solutions.py track solutions      # copies each exercise with its exemplar or example in place
scripts/run-all.sh fsharp-from-scratch "$PWD/solutions" "$PWD/out"   # prints passes, median and p95
scripts/make-fixtures.py track fixtures           # the broken solutions
scripts/run-all.sh fsharp-from-scratch "$PWD/fixtures" "$PWD/out-fixtures"
scripts/show-results.py out-fixtures
```

`scripts/gen-rdxml.py` writes `src/Fsc/rd.xml`, which lists the generic code that the F# `printf` functions build at run time and that NativeAOT has to include in advance.
