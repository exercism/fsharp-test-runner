/// Finds the body of every attributed `let` or `member` binding in the tests'
/// source files, with the F# compiler's parser. The runner uses each body as the
/// test's `test_code`, and the order of the bindings as the order of the results.
///
/// The native compiler process does the parsing, because its parser code is
/// already compiled. It sends the bindings to the runner through the pipe.
module Runner.TestSource

open System
open System.Collections.Generic
open System.Globalization
open System.Text
open FSharp.Compiler.CodeAnalysis
open FSharp.Compiler.Syntax
open FSharp.Compiler.Text

type Binding = { Name: string; Code: string }

let private nameOf (pat: SynPat) =
    match pat with
    | SynPat.LongIdent(longDotId = SynLongIdent(id = ids)) when not ids.IsEmpty -> Some (List.last ids).idText
    | SynPat.Named(ident = SynIdent(ident = id)) -> Some id.idText
    | _ -> None

/// Returns the text of the body with its common indentation removed. If the body
/// starts on the line of the `=`, that first part is kept as it is.
let private codeOf (lines: string[]) (r: range) =
    let startLine = r.StartLine - 1
    let endLine = r.EndLine - 1
    let onOwnLine = String.IsNullOrWhiteSpace(lines[startLine].Substring(0, r.StartColumn))

    if startLine = endLine then
        lines[startLine].Substring(r.StartColumn, r.EndColumn - r.StartColumn).Trim()
    else
        let first = if onOwnLine then startLine else startLine + 1
        let rest = [ first..endLine ] |> List.map (fun k -> lines[k])

        let indent =
            rest
            |> List.filter (fun l -> not (String.IsNullOrWhiteSpace l))
            |> List.map (fun l -> l.Length - l.TrimStart(' ').Length)
            |> function
                | [] -> 0
                | indents -> List.min indents

        let code =
            StringBuilder(if onOwnLine then "" else lines[startLine].Substring(r.StartColumn).Trim())

        for l in rest do
            if code.Length > 0 then
                code.Append('\n') |> ignore

            if l.Length >= indent && not (String.IsNullOrWhiteSpace l) then
                code.Append(l, indent, l.Length - indent) |> ignore

        code.ToString().TrimEnd()

/// Returns the attributed bindings of one file, in the order of the file.
let parse (path: string) (text: string) : Binding list =
    let options = { FSharpParsingOptions.Default with SourceFiles = [| path |] }

    let result =
        FSharpChecker.Create().ParseFile(path, SourceText.ofString text, options)
        |> Async.RunSynchronously

    let lines = text.Replace("\r\n", "\n").Split('\n')
    let found = List<int * Binding>()

    let add (SynBinding(attributes = attributes; headPat = pat; expr = expr)) =
        if not attributes.IsEmpty then
            match nameOf pat with
            | Some name -> found.Add(pat.Range.StartLine, { Name = name; Code = codeOf lines expr.Range })
            | None -> ()

    let members (ms: SynMemberDefn list) =
        for m in ms do
            match m with
            | SynMemberDefn.Member(memberDefn = b) -> add b
            | SynMemberDefn.LetBindings(bindings = bs) -> List.iter add bs
            | _ -> ()

    let rec decls (ds: SynModuleDecl list) =
        for d in ds do
            match d with
            | SynModuleDecl.Let(bindings = bs) -> List.iter add bs
            | SynModuleDecl.NestedModule(decls = inner) -> decls inner
            | SynModuleDecl.Types(typeDefns = tds) ->
                for SynTypeDefn(typeRepr = repr; members = ms) in tds do
                    members ms

                    match repr with
                    | SynTypeDefnRepr.ObjectModel(members = ms2) -> members ms2
                    | _ -> ()
            | _ -> ()

    match result.ParseTree with
    | ParsedInput.ImplFile(ParsedImplFileInput(contents = modules)) ->
        for SynModuleOrNamespace(decls = ds) in modules do
            decls ds
    | _ -> ()

    found |> Seq.sortBy fst |> Seq.map snd |> List.ofSeq

/// Writes the bindings for the pipe. Each one is a line with the lengths of its
/// name and code, followed by the two texts. For example, a test `adds` with the
/// code `add 1 2 |> should equal 3` becomes "4 25\nadds" and then the code.
let encode (bindings: Binding seq) =
    let text = StringBuilder()

    for b in bindings do
        text.Append(b.Name.Length).Append(' ').Append(b.Code.Length).Append('\n').Append(b.Name).Append(b.Code)
        |> ignore

    text.ToString()

/// Reads the bindings written by `encode`, starting at `start` in `text`.
let decode (text: string) (start: int) : Binding list =
    let found = List<Binding>()
    let mutable pos = start

    while pos < text.Length do
        let space = text.IndexOf(' ', pos)
        let newline = text.IndexOf('\n', space)
        let nameLength = Int32.Parse(text.AsSpan(pos, space - pos), CultureInfo.InvariantCulture)
        let codeLength = Int32.Parse(text.AsSpan(space + 1, newline - space - 1), CultureInfo.InvariantCulture)
        let name = text.Substring(newline + 1, nameLength)
        let code = text.Substring(newline + 1 + nameLength, codeLength)
        found.Add { Name = name; Code = code }
        pos <- newline + 1 + nameLength + codeLength

    List.ofSeq found
