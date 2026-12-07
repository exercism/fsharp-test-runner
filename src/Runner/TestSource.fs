/// Finds the body of every attributed `let` or `member` binding in a source file.
/// The runner uses the bodies as `test_code`, and the line numbers to put the
/// results in the order of the tests file.
module Runner.TestSource

open System
open System.Collections.Generic
open System.Text

type Binding =
    { Name: string
      Line: int
      Code: string }

type private Lex =
    | Normal
    | Str
    | Verbatim
    | Triple
    | Comment of depth: int

/// Returns the lexer state at the end of `line`, given the state at its start.
/// A multi-line string can hold lines that start in column 0, so the binding
/// scanner needs to know which lines start inside one.
let private scanLine (state: Lex) (line: string) =
    let mutable s = state
    let mutable i = 0
    let n = line.Length
    let at k c = k < n && line[k] = c

    while i < n do
        let c = line[i]

        match s with
        | Normal ->
            if c = '/' && at (i + 1) '/' then
                i <- n
            elif c = '(' && at (i + 1) '*' && not (at (i + 2) ')') then
                s <- Comment 1
                i <- i + 2
            elif c = '"' && at (i + 1) '"' && at (i + 2) '"' then
                s <- Triple
                i <- i + 3
            elif c = '@' && at (i + 1) '"' then
                s <- Verbatim
                i <- i + 2
            elif c = '"' then
                s <- Str
                i <- i + 1
            elif c = '\'' && at (i + 1) '\\' && at (i + 3) '\'' then
                i <- i + 4
            elif c = '\'' && at (i + 2) '\'' then
                i <- i + 3
            elif c = '`' && at (i + 1) '`' then
                let close = line.IndexOf("``", i + 2, StringComparison.Ordinal)
                i <- if close < 0 then n else close + 2
            else
                i <- i + 1
        | Str ->
            if c = '\\' then
                i <- i + 2
            elif c = '"' then
                s <- Normal
                i <- i + 1
            else
                i <- i + 1
        | Verbatim ->
            if c = '"' && at (i + 1) '"' then
                i <- i + 2
            elif c = '"' then
                s <- Normal
                i <- i + 1
            else
                i <- i + 1
        | Triple ->
            if c = '"' && at (i + 1) '"' && at (i + 2) '"' then
                s <- Normal
                i <- i + 3
            else
                i <- i + 1
        | Comment depth ->
            if c = '*' && at (i + 1) ')' then
                s <- (if depth = 1 then Normal else Comment(depth - 1))
                i <- i + 2
            elif c = '(' && at (i + 1) '*' then
                s <- Comment(depth + 1)
                i <- i + 2
            else
                i <- i + 1

    s

let private indentOf (line: string) =
    let mutable i = 0

    while i < line.Length && line[i] = ' ' do
        i <- i + 1

    i

let private isBlank (line: string) = String.IsNullOrWhiteSpace line

let private skipWord (word: string) (line: string) (pos: int) =
    if String.CompareOrdinal(line, pos, word, 0, word.Length) = 0 then
        pos + word.Length
    else
        pos

/// Reads the binding's name, starting just after `let ` or `member `.
/// Returns the name and the position after it.
let private readName (line: string) (start: int) =
    let mutable pos = start

    for word in [ "inline "; "rec "; "private "; "internal "; "public " ] do
        pos <- skipWord word line pos

    let readOne (p: int) =
        if p + 1 < line.Length && line[p] = '`' && line[p + 1] = '`' then
            let close = line.IndexOf("``", p + 2, StringComparison.Ordinal)

            if close < 0 then
                None
            else
                Some(line.Substring(p + 2, close - p - 2), close + 2)
        else
            let mutable e = p

            while e < line.Length && (Char.IsLetterOrDigit line[e] || line[e] = '_' || line[e] = '\'') do
                e <- e + 1

            if e = p then None else Some(line.Substring(p, e - p), e)

    match readOne pos with
    | Some(_, e) when e < line.Length && line[e] = '.' -> readOne (e + 1) // member this.Name
    | other -> other

/// Finds the `=` that ends the binding's head, looking from `pos` on `line`.
let private findEquals (line: string) (pos: int) =
    let mutable depth = 0
    let mutable i = pos
    let mutable found = -1

    while found < 0 && i < line.Length do
        let c = line[i]

        if c = '(' || c = '[' || c = '{' then depth <- depth + 1
        elif c = ')' || c = ']' || c = '}' then depth <- depth - 1
        elif c = '=' && depth = 0 then found <- i

        i <- i + 1

    found

let parse (text: string) : Binding list =
    let lines = text.Replace("\r\n", "\n").Split('\n')
    let n = lines.Length
    // startState[i] is the lexer state at the start of line i.
    let startState = Array.create (n + 1) Normal

    for i in 0 .. n - 1 do
        startState[i + 1] <- scanLine startState[i] lines[i]

    let isCode i = startState[i] = Normal

    let result = List<Binding>()
    let mutable i = 0

    while i < n do
        let line = lines[i]
        let indent = indentOf line
        let trimmed = line.AsSpan(indent)

        let keyword =
            if not (isCode i) then 0
            elif trimmed.StartsWith("let ") then 4
            elif trimmed.StartsWith("member ") then 7
            else 0

        let attributed =
            keyword > 0
            && i > 0
            && isCode (i - 1)
            && lines[i - 1].AsSpan().TrimStart().StartsWith("[<")

        if not attributed then
            i <- i + 1
        else
            match readName line (indent + keyword) with
            | None -> i <- i + 1
            | Some(name, afterName) ->
                // The head can run over several lines, so look for `=` on each.
                let mutable headLine = i
                let mutable eq = findEquals line afterName

                while eq < 0 && headLine + 1 < n && not (isBlank lines[headLine + 1]) do
                    headLine <- headLine + 1
                    eq <- findEquals lines[headLine] 0

                if eq < 0 then
                    i <- i + 1
                else
                    let first = lines[headLine].Substring(eq + 1).Trim()
                    // The body runs until the next line of code indented no deeper than the binding.
                    let mutable last = headLine
                    let mutable j = headLine + 1
                    let mutable fin = false

                    while not fin && j < n do
                        if not (isCode j) then
                            last <- j
                            j <- j + 1
                        elif isBlank lines[j] then
                            j <- j + 1
                        elif indentOf lines[j] > indent then
                            last <- j
                            j <- j + 1
                        else
                            fin <- true

                    let mutable minIndent = Int32.MaxValue

                    for k in headLine + 1 .. last do
                        if isCode k && not (isBlank lines[k]) then
                            minIndent <- min minIndent (indentOf lines[k])

                    let sb = StringBuilder(first)

                    for k in headLine + 1 .. last do
                        if sb.Length > 0 then
                            sb.Append('\n') |> ignore

                        let l = lines[k]

                        if isCode k && l.Length >= minIndent && not (isBlank l) then
                            sb.Append(l, minIndent, l.Length - minIndent) |> ignore
                        elif isCode k then
                            ()
                        else
                            sb.Append(l) |> ignore

                    result.Add(
                        { Name = name
                          Line = i
                          Code = sb.ToString().TrimEnd() }
                    )

                    i <- last + 1

    List.ofSeq result
