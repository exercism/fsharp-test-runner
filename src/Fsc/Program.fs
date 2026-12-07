module Fsc.Program

open System
open System.Globalization
open System.IO
open System.Runtime.InteropServices
open Runner

[<DllImport("libc", EntryPoint = "madvise")>]
extern int private madvise(nativeint address, unativeint length, int advice)

[<DllImport("libc", EntryPoint = "mprotect")>]
extern int private mprotect(nativeint address, unativeint length, int protection)

/// The compiler allocates about 180 MB, and run.sh sets the collector's budget so
/// high that it never collects. Then the cost that is left is the kernel handing
/// out that memory 4 KB at a time. Here we ask for 2 MB pages instead, in the part
/// of the address space that the collector has reserved for its heap, and make the
/// first gigabyte of it usable now so that a whole 2 MB page fits wherever the
/// collector goes next. Memory is still only used once it is written to. On a
/// machine with huge pages turned off, this changes nothing.
let private useHugePages () =
    try
        for line in File.ReadAllLines "/proc/self/maps" do
            let parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries)

            // The reserved heap is the one unnamed mapping of more than a gigabyte.
            if parts.Length = 5 && parts[1] = "---p" then
                let range = parts[0].Split '-'
                let first = Int64.Parse(range[0], NumberStyles.HexNumber)
                let last = Int64.Parse(range[1], NumberStyles.HexNumber)
                let gigabyte = 1L <<< 30
                let hugePage = 1L <<< 21

                if last - first > 2L * gigabyte then
                    let start = (first + hugePage - 1L) &&& ~~~(hugePage - 1L)
                    madvise (nativeint start, unativeint gigabyte, 14) |> ignore // MADV_HUGEPAGE
                    mprotect (nativeint start, unativeint gigabyte, 3) |> ignore // read and write
                    // The collector marks memory as "include in core dumps" when it starts to use
                    // it. Doing the same now keeps the gigabyte one mapping. A 2 MB page cannot
                    // cross from one mapping into the next.
                    madvise (nativeint start, unativeint gigabyte, 17) |> ignore // MADV_DODUMP
    with _ ->
        ()

/// Usage: fsc-aot <app-dir> <input-dir> <scratch-dir>
///
/// Compiles the solution and its tests into the scratch folder, and tells the
/// runner (which reads our standard output) how it went:
///   OK, if the assembly was written, then the tests' bindings (see TestSource)
///   ERRORS, then the compiler's messages
/// If this process dies, the runner sees neither word and compiles the solution itself.
[<EntryPoint>]
let main argv =
    useHugePages ()
    let appDir = argv[0]
    let inputDir = Path.GetFullPath(argv[1]).TrimEnd('/')
    let scratch = argv[2]
    let out = Console.Out

    match Directory.GetFiles(inputDir, "*.fsproj") |> Array.tryHead with
    | None -> 2
    | Some projectFile ->
        Directory.CreateDirectory scratch |> ignore
        let project = Compiler.readProject projectFile
        let assembly = Path.Combine(scratch, Compiler.assemblyName)

        let sources =
            project.Sources
            |> List.map (fun source ->
                let path = Path.Combine(inputDir, source)
                if File.Exists path then File.ReadAllText path else "")

        let compile references =
            Compiler.compile inputDir (Compiler.arguments appDir inputDir project assembly references)

        let outcome =
            match Compiler.chooseReferences appDir sources with
            | Compiler.Full -> compile Compiler.Full
            | fewer ->
                // If the small set of references fails, the solution may need an
                // assembly outside it. Only the full set's result counts then.
                match compile fewer with
                | Compiler.Compiled -> Compiler.Compiled
                | Compiler.Failed _ -> compile Compiler.Full

        match outcome with
        | Compiler.Compiled ->
            let bindings =
                project.Sources
                |> List.zip sources
                |> List.collect (fun (text, source) -> TestSource.parse (Path.Combine(inputDir, source)) text)

            out.Write("OK\n" + TestSource.encode bindings)
            out.Flush()
            0
        | Compiler.Failed message ->
            out.Write("ERRORS\n" + message)
            out.Flush()
            1
