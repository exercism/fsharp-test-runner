/// Writes `results.json` in version 3 of the test runner interface.
module Runner.Results

open System
open System.IO
open System.Text
open System.Text.Encodings.Web
open System.Text.Json

type TestResult =
    { Name: string
      Status: string
      Message: string
      Output: string
      TestCode: string
      TaskId: int }

let private maxTopLevelMessage = 65000
let private maxOutput = 500
let private truncatedNote = "Output was truncated. Please limit to 500 chars"

let private writerOptions =
    JsonWriterOptions(Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping)

/// A JSON string has to be valid UTF-16, and a test can produce half of a surrogate pair.
let private clean (s: string) =
    let mutable ok = true
    let mutable i = 0

    while ok && i < s.Length do
        let c = s[i]

        if Char.IsHighSurrogate c && i + 1 < s.Length && Char.IsLowSurrogate s[i + 1] then
            i <- i + 2
        elif Char.IsSurrogate c then
            ok <- false
        else
            i <- i + 1

    if ok then
        s
    else
        Encoding.UTF8.GetString(Encoding.UTF8.GetBytes s)

let limitOutput (s: string) =
    if s.Length <= maxOutput then
        s
    else
        s.Substring(0, maxOutput) + "\n" + truncatedNote

let private writeFile (path: string) (write: Utf8JsonWriter -> unit) =
    let buffer = new MemoryStream(4096)

    do
        use writer = new Utf8JsonWriter(buffer, writerOptions)
        writer.WriteStartObject()
        writer.WriteNumber("version", 3)
        write writer
        writer.WriteEndObject()

    // The warm-up passes no path, because it only needs this code to have run once.
    if not (isNull path) then
        use stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1, false)
        stream.Write(buffer.GetBuffer(), 0, int buffer.Length)

let writeError (path: string) (message: string) =
    let message =
        if message.Length > maxTopLevelMessage then
            message.Substring(0, maxTopLevelMessage) + "\n[The message was cut short]"
        else
            message

    writeFile path (fun w ->
        w.WriteString("status", "error")
        w.WriteString("message", clean message)
        w.WriteStartArray("tests")
        w.WriteEndArray())

let writeTests (path: string) (tests: TestResult[]) =
    let status =
        if tests |> Array.forall (fun t -> t.Status = "pass") then
            "pass"
        else
            "fail"

    writeFile path (fun w ->
        w.WriteString("status", status)
        w.WriteNull("message")
        w.WriteStartArray("tests")

        for t in tests do
            w.WriteStartObject()
            w.WriteString("name", clean t.Name)
            w.WriteString("status", t.Status)

            if not (isNull t.Message) then
                w.WriteString("message", clean t.Message)

            if not (String.IsNullOrEmpty t.Output) then
                w.WriteString("output", clean (limitOutput t.Output))

            if not (isNull t.TestCode) then
                w.WriteString("test_code", clean t.TestCode)

            if t.TaskId > 0 then
                w.WriteNumber("task_id", t.TaskId)

            w.WriteEndObject()

        w.WriteEndArray())
