#!/bin/sh
# Runs the tests of one solution and writes results.json to the output folder.
# Arguments: the exercise's slug, the solution's folder and the output folder.

app=/opt/test-runner/app

# The compiled assembly and any files written by the tests go in a scratch folder.
# /tmp is a memory disk in production. If the container has no writable /tmp, we
# use /dev/shm, and then the output folder.
for dir in /tmp /dev/shm "$3"; do
    scratch="${dir%/}/exercism-run-$$"
    mkdir "$scratch" 2>/dev/null && break
done

# The compiler and the runner start at the same moment, one on each core. The
# compiler tells the runner how it went through the pipe.
#
# The compiler lives for a fraction of a second, so collecting garbage is wasted
# work. DOTNET_GCgen0size (a hexadecimal number, here 1 GB) lets it allocate that
# much before the first collection.
#
# If the runner dies during a test (a stack overflow cannot be caught), we start
# it again to write the results from the journal that it kept.
DOTNET_GCgen0size=40000000 $app/fsc-aot $app "$2" "$scratch" \
    | $app/runner "$1" "$2" "$3" "$scratch" \
    || $app/runner "$1" "$2" "$3" "$scratch" --recover

exit 0
