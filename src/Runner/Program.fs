module Runner.Program

open System
open System.Diagnostics
open System.IO
open System.Runtime.InteropServices
open System.Runtime.Loader
open System.Text

/// One test may run for this long.
let private testLimit = TimeSpan.FromSeconds 5.0

/// The platform stops the container after 20 seconds. We stop the tests before
/// then, so the student gets the results of the tests that did finish.
let private deadline = TimeSpan.FromSeconds 15.0

let private timing = not (isNull (Environment.GetEnvironmentVariable "RUNNER_TIMING"))

let private mark (clock: Stopwatch) (label: string) =
    if timing then
        Console.Error.WriteLine(string (int clock.Elapsed.TotalMilliseconds) + " ms  " + label)

/// Parses the tests' source files in this process. The compiler process does this
/// in a normal run, so this is only needed when that process did not report.
let private parseSources (inputDir: string) (project: Compiler.Project) =
    project.Sources
    |> List.map (fun source ->
        let path = Path.Combine(inputDir, source)

        if File.Exists path then
            TestSource.parse path (File.ReadAllText path)
        else
            [])

[<DllImport("libc.musl-x86_64.so.1", EntryPoint = "_exit")>]
extern void private exitNow(int code)

/// Leaves without the .NET runtime's shutdown work, which takes a few milliseconds.
/// Every file is already written and closed by now.
let private leave () =
    try
        exitNow 0
    with _ ->
        ()

    exit 0

/// Reads what the compiler wrote to the pipe. Reading the file descriptor
/// directly avoids setting up the console.
let private readReport () =
    use stdin =
        new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(nativeint 0, false), FileAccess.Read, 1, false)

    let buffer = new MemoryStream()
    stdin.CopyTo buffer
    Encoding.UTF8.GetString(buffer.GetBuffer(), 0, int buffer.Length)

let private journalPath (scratch: string) = Path.Combine(scratch, "journal")

let private runTests (clock: Stopwatch) (resultsPath: string) (scratch: string) (sources: TestSource.Binding list list) =
    Environment.CurrentDirectory <- scratch

    let assembly =
        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(scratch, Compiler.assemblyName))

    let tests = TestRun.discover (assembly.GetTypes()) sources
    mark clock "tests found"

    if tests.Length = 0 then
        Results.writeError resultsPath "The solution compiled, but it has no tests to run."
    else
        let results = TestRun.run tests (journalPath scratch) testLimit deadline clock
        mark clock "tests run"
        Results.writeTests resultsPath results
        mark clock "results written"

let private deleteScratch (scratch: string) =
    try
        Environment.CurrentDirectory <- "/"
        Directory.Delete(scratch, true)
    with _ ->
        ()

/// Compiles inside this process. This is the slow way. We use it when the
/// separate compiler process did not report a result.
let private compileHere (clock: Stopwatch) (inputDir: string) (resultsPath: string) (scratch: string) (project: Compiler.Project) =
    Directory.CreateDirectory scratch |> ignore

    let args =
        Compiler.arguments
            AppContext.BaseDirectory
            inputDir
            project
            (Path.Combine(scratch, Compiler.assemblyName))
            Compiler.Full

    let outcome = Compiler.compile inputDir args
    mark clock "compiled in the runner"

    match outcome with
    | Compiler.Failed message -> Results.writeError resultsPath message
    | Compiler.Compiled -> runTests clock resultsPath scratch (parseSources inputDir project)

let private run (clock: Stopwatch) (inputDir: string) (resultsPath: string) (scratch: string) =
    match Directory.GetFiles(inputDir, "*.fsproj") |> Array.tryHead with
    | None -> Results.writeError resultsPath "The solution has no .fsproj file, so the tests could not be compiled."
    | Some projectFile ->
        let project = Compiler.readProject projectFile

        // The compiler is running in its own process and takes longer than what
        // follows. So before reading its report, this process gets ready to run tests.
        match Environment.GetEnvironmentVariable "RUNNER_WARM" with
        | "none" -> ()
        | null -> Warmup.run "light"
        | level -> Warmup.run level

        mark clock "warm-up finished"
        let report = readReport ()
        mark clock "compiler reported"

        if report.StartsWith "OK\n" then
            runTests clock resultsPath scratch [ TestSource.decode report 3 ]
        elif report.StartsWith "ERRORS\n" && report.Length > 7 && not (report.Contains "native code") then
            Results.writeError resultsPath (report.Substring 7)
        else
            // The compiler process died, or it lacked a piece of itself. (A message
            // about native code means that: the natively compiled compiler holds
            // only the code that was known to be needed when it was built.)
            compileHere clock inputDir resultsPath scratch project

/// run.sh calls this after the runner process died during the tests.
let private recover (resultsPath: string) (scratch: string) =
    match TestRun.recover (journalPath scratch) with
    | Some results when results.Length > 0 -> Results.writeTests resultsPath results
    | _ -> Results.writeError resultsPath "The test run stopped unexpectedly before any test had finished."

[<EntryPoint>]
let main argv =
    let clock = Stopwatch.StartNew()

    if argv.Length < 4 then
        eprintfn "usage: runner <exercise-slug> <input-dir> <output-dir> <scratch-dir> [--recover]"
        exit 1

    let inputDir = Path.GetFullPath(argv[1]).TrimEnd('/')
    let outputDir = Path.GetFullPath(argv[2]).TrimEnd('/')
    let scratch = argv[3]
    let resultsPath = Path.Combine(outputDir, "results.json")

    try
        if argv.Length > 4 && argv[4] = "--recover" then
            recover resultsPath scratch
        else
            run clock inputDir resultsPath scratch
    with ex ->
        Results.writeError resultsPath $"The test runner failed.\n{ex}"

    deleteScratch scratch
    // A test that never ends is still running on its own thread, so we exit without waiting for it.
    leave ()
    0
