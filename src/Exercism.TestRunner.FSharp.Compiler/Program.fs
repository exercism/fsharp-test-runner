/// The F# compiler as a native program. It takes the same arguments as the SDK's fsc.dll, and writes
/// each error to standard error in the same form: "file(line,column): error FS0001: message".
module Exercism.TestRunner.FSharp.Compiler.Program

open System
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Diagnostics

// F#'s printf functions build their formatting code at run time, which a native program can only do
// for the cases listed in rd.xml. Plain string concatenation has no such limit.
let private format (diagnostic: FSharpDiagnostic) =
    let location =
        // An error that isn't about a place in a source file, such as a missing reference.
        if diagnostic.StartLine = 0 || diagnostic.FileName = "unknown" then
            ""
        else
            diagnostic.FileName +
            "(" +
            string diagnostic.StartLine  +
            ","  +
            string (diagnostic.StartColumn + 1)  +
            "): "

    // fsc.dll writes each error on one line when it gets --flaterrors, as it does from MSBuild and from
    // the runner. It puts this character in place of each line break in the message.
    let lineBreak = "\u001D"

    let message =
        diagnostic.Message.Trim().Replace("\r\n", lineBreak).Replace("\n", lineBreak).Replace("\r", lineBreak)

    location + "error " + diagnostic.ErrorNumberText + ": " + message

[<EntryPoint>]
let main argv =
    // The first argument is the program's name, as it is for fsc.dll.
    let arguments = Array.append [| "fsc" |] argv
    let diagnostics, failure = FSharpChecker.Create().Compile(arguments) |> Async.RunSynchronously

    let errors =
        diagnostics
        |> Array.filter (fun diagnostic -> diagnostic.Severity = FSharpDiagnosticSeverity.Error)

    for error in errors do
        Console.Error.WriteLine(format error)

    match failure with
    | Some error when Array.isEmpty errors ->
        Console.Error.WriteLine(string error)
        1
    | Some _ -> 1
    | None when Array.isEmpty errors -> 0
    | None -> 1
