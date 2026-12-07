/// Compiles the exercise's source files into one assembly with the F# compiler,
/// which runs inside this process.
module Runner.Compiler

open System
open System.Collections.Generic
open System.IO
open System.Text
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Diagnostics

type Project =
    { Sources: string list
      Packages: string list }

type Outcome =
    | Compiled
    | Failed of message: string

let assemblyName = "ExercismTests.dll"

/// Returns the value of every `<element Include="...">` in the project file, in order.
let private includes (xml: string) (element: string) =
    let marker = "<" + element
    let found = List<string>()
    let mutable pos = xml.IndexOf(marker, StringComparison.Ordinal)

    while pos >= 0 do
        let close = xml.IndexOf('>', pos)
        let attr = xml.IndexOf("Include=\"", pos, StringComparison.Ordinal)

        if attr >= 0 && close >= 0 && attr < close then
            let start = attr + 9
            let stop = xml.IndexOf('"', start)
            found.Add(xml.Substring(start, stop - start))

        pos <- xml.IndexOf(marker, pos + marker.Length, StringComparison.Ordinal)

    List.ofSeq found

/// We read the two lists we need straight from the project file. MSBuild would take
/// far longer to load than the whole compile takes.
let readProject (path: string) =
    let xml = File.ReadAllText path

    { Sources = includes xml "Compile" |> List.map (fun s -> s.Replace('\\', '/'))
      Packages = includes xml "PackageReference" }

/// The assemblies that every exercise compiles against.
let private baseLibraries =
    [ "FSharp.Core"
      "xunit.v3.core"
      "xunit.v3.common"
      "xunit.v3.assert"
      "FsUnit.Xunit"
      "NHamcrest" ]

/// The assemblies that an exercise gets when its project file names the package.
let private packageLibraries (package: string) =
    match package.ToLowerInvariant() with
    | "exercism.tests.xunit.v3" -> [ "Exercism.Tests.xunit.v3" ]
    | "fscheck.xunit.v3" -> [ "FsCheck"; "FsCheck.Xunit.v3" ]
    | "fakeiteasy" -> [ "FakeItEasy"; "Castle.Core" ]
    | "fparsec" -> [ "FParsec"; "FParsecCS" ]
    | "aether" -> [ "Aether" ]
    | _ -> []

type References =
    /// The few .NET assemblies that most solutions use. scripts/make-refs.fsx explains when this is safe.
    | Core
    /// Core, with Newtonsoft.Json. The track's projects get that library through
    /// Microsoft.NET.Test.Sdk, and rest-api's example uses it.
    | CoreWithJson
    | Full

let private isWordChar (c: char) = Char.IsLetterOrDigit c || c = '_'

/// Picks the smallest set of references that is certain to compile these sources
/// to the same result as the full set.
let chooseReferences (appDir: string) (sources: string list) =
    let words =
        HashSet<string>(File.ReadAllLines(Path.Combine(appDir, "ref-words.txt")), StringComparer.Ordinal)

    let mutable full = false
    let mutable json = false

    for text in sources do
        let mutable i = 0

        while not full && i < text.Length do
            if isWordChar text[i] then
                let start = i

                while i < text.Length && isWordChar text[i] do
                    i <- i + 1

                let word = text.Substring(start, i - start)

                if words.Contains word then full <- true
                elif word = "Newtonsoft" then json <- true
            else
                i <- i + 1

    if full then Full
    elif json then CoreWithJson
    else Core

let arguments (appDir: string) (inputDir: string) (project: Project) (outputPath: string) (references: References) =
    let args = List<string>()
    args.Add "fsc.exe"
    args.Add("-o:" + outputPath)
    args.Add "--target:library"
    args.Add "--noframework"
    args.Add "--simpleresolution"
    args.Add "--targetprofile:netcore"
    args.Add "--nologo"
    args.Add "--nowin32manifest"
    args.Add "--debug-"
    args.Add "--optimize-"
    args.Add "--tailcalls+"
    args.Add "--nointerfacedata"
    args.Add "--nooptimizationdata"
    args.Add "--nocopyfsharpcore"
    args.Add "--define:NET"
    args.Add "--define:NETCOREAPP"
    args.Add "--define:NET10_0"
    args.Add "--define:NET10_0_OR_GREATER"

    match Environment.GetEnvironmentVariable "RUNNER_FSC_FLAGS" with
    | null -> ()
    | extra -> args.AddRange(extra.Split(' ', StringSplitOptions.RemoveEmptyEntries))

    let refDir = if references = Full then "ref" else "ref-core"

    for dll in Directory.GetFiles(Path.Combine(appDir, refDir), "*.dll") do
        args.Add("-r:" + dll)

    let libraries =
        baseLibraries
        @ (if references = Core then [] else [ "Newtonsoft.Json" ])
        @ (project.Packages |> List.collect packageLibraries)
        |> List.distinct

    for name in libraries do
        args.Add("-r:" + Path.Combine(appDir, name + ".dll"))

    for source in project.Sources do
        args.Add(Path.Combine(inputDir, source))

    args.ToArray()

let private format (inputDir: string) (d: FSharpDiagnostic) =
    let file =
        if d.FileName.StartsWith(inputDir, StringComparison.Ordinal) then
            d.FileName.Substring(inputDir.Length).TrimStart('/')
        else
            Path.GetFileName d.FileName

    // An error such as a missing file has no place in the source.
    let place =
        if String.IsNullOrEmpty file || file = "unknown" || d.StartLine = 0 then
            ""
        else
            $"{file}({d.StartLine},{d.StartColumn + 1}): "

    $"{place}error {d.ErrorNumberText}: {d.Message}"

let compile (inputDir: string) (args: string[]) =
    let checker = FSharpChecker.Create()
    let diagnostics, failure = checker.Compile args |> Async.RunSynchronously

    let errors =
        diagnostics |> Array.filter (fun d -> d.Severity = FSharpDiagnosticSeverity.Error)

    if errors.Length = 0 && failure.IsNone then
        Compiled
    else
        let text = StringBuilder()

        for d in errors do
            text.Append(format inputDir d).Append('\n') |> ignore

        if errors.Length = 0 then
            text.Append(string failure.Value) |> ignore

        Failed(text.ToString().TrimEnd())
