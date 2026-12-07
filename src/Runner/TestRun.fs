/// Finds the tests in the compiled assembly and runs them one at a time.
module Runner.TestRun

open System
open System.Collections.Generic
open System.Diagnostics
open System.IO
open System.Reflection
open System.Runtime.CompilerServices
open System.Text
open System.Threading
open System.Threading.Tasks
open Runner.Results

type Kind =
    | Fact
    | Property of attribute: obj

type TestCase =
    { Method: MethodInfo
      Kind: Kind
      /// Attributes with a `Before` and an `After` method, such as `UseCulture`.
      Hooks: obj list
      TaskId: int
      Code: string
      Order: int }

let rec private inherits (fullName: string) (t: Type) =
    not (isNull t) && (t.FullName = fullName || inherits fullName t.BaseType)

let private taskId (m: MethodInfo) =
    let mutable id = 0

    for data in m.CustomAttributes do
        if data.AttributeType.Name = "TaskAttribute" && data.ConstructorArguments.Count = 1 then
            match data.ConstructorArguments[0].Value with
            | :? int as n -> id <- n
            | _ -> ()

    id

/// `sources` holds the bindings found in each source file, in compile order.
let discover (types: Type[]) (sources: TestSource.Binding list list) =
    let known = Dictionary<string, int * string>()
    let mutable position = 0

    for file in sources do
        for binding in file do
            known.TryAdd(binding.Name, (position, binding.Code)) |> ignore
            position <- position + 1

    let cases = List<TestCase>()

    let flags =
        BindingFlags.Public
        ||| BindingFlags.Static
        ||| BindingFlags.Instance
        ||| BindingFlags.DeclaredOnly

    for t in types do
        for m in t.GetMethods flags do
            if m.CustomAttributes |> Seq.isEmpty |> not then
                let attributes = m.GetCustomAttributes false

                let fact =
                    attributes |> Array.tryFind (fun a -> inherits "Xunit.FactAttribute" (a.GetType()))

                match fact with
                | None -> ()
                | Some fact ->
                    let order, code =
                        match known.TryGetValue m.Name with
                        | true, found -> found
                        | _ -> Int32.MaxValue, null

                    cases.Add
                        { Method = m
                          Kind =
                            if inherits "FsCheck.Xunit.PropertyAttribute" (fact.GetType()) then
                                Property fact
                            else
                                Fact
                          Hooks =
                            attributes
                            |> Array.filter (fun a -> inherits "Xunit.v3.BeforeAfterTestAttribute" (a.GetType()))
                            |> List.ofArray
                          TaskId = taskId m
                          Code = code
                          Order = order }

    // List.sortBy is stable, so tests that the source scan missed keep their order.
    cases |> List.ofSeq |> List.sortBy (fun c -> c.Order) |> Array.ofList

/// FsCheck is only loaded when an exercise has property tests, so this stays in its own method.
[<MethodImpl(MethodImplOptions.NoInlining)>]
let private runProperty (attribute: obj) (m: MethodInfo) (target: obj) =
    let read (name: string) =
        match attribute.GetType().GetProperty name with
        | null -> null
        | p -> p.GetValue attribute

    let mutable config = FsCheck.Config.QuickThrowOnFailure.WithQuietOnSuccess(true)

    match read "Arbitrary" with
    | :? (Type[]) as types when types.Length > 0 -> config <- config.WithArbitrary types
    | _ -> ()

    match read "MaxTest" with
    | :? int as n when n > 0 -> config <- config.WithMaxTest n
    | _ -> ()

    FsCheck.Check.Method(config, m, ?target = Option.ofObj target)

/// A test can return a task or an async, and it has only passed once that has finished.
let private finish (returned: obj) =
    match returned with
    | null -> ()
    | :? Task as t -> t.GetAwaiter().GetResult()
    | :? ValueTask as t -> t.AsTask().GetAwaiter().GetResult()
    | _ ->
        let t = returned.GetType()

        if t.IsGenericType && t.GetGenericTypeDefinition() = typedefof<Async<_>> then
            typeof<Async>
                .GetMethod("RunSynchronously")
                .MakeGenericMethod(t.GetGenericArguments())
                .Invoke(null, [| returned; null; null |])
            |> ignore

let private callHook (name: string) (hook: obj) (m: MethodInfo) =
    let h = hook.GetType().GetMethod name
    let args: obj[] = Array.zeroCreate (h.GetParameters().Length)

    if args.Length > 0 then
        args[0] <- m

    h.Invoke(hook, args) |> ignore

let private execute (test: TestCase) =
    let m = test.Method

    let target =
        if m.IsStatic then
            null
        else
            Activator.CreateInstance m.DeclaringType

    try
        for hook in test.Hooks do
            callHook "Before" hook m

        try
            match test.Kind with
            | Fact -> finish (m.Invoke(target, [||]))
            | Property attribute -> runProperty attribute m target
        finally
            for hook in List.rev test.Hooks do
                callHook "After" hook m
    finally
        match target with
        | :? IDisposable as d -> d.Dispose()
        | _ -> ()

/// Reflection and type initialisers wrap the exception that the student needs to see.
let rec private unwrap (ex: exn) =
    match ex with
    | :? TargetInvocationException
    | :? TypeInitializationException when not (isNull ex.InnerException) -> unwrap ex.InnerException
    | :? AggregateException as a when a.InnerExceptions.Count = 1 -> unwrap a.InnerExceptions[0]
    | _ -> ex

let private isAssertion (ex: exn) =
    let t = ex.GetType()

    inherits "Xunit.Sdk.XunitException" t
    || t.GetInterfaces() |> Array.exists (fun i -> i.Name = "IAssertionException")

/// Keeps the first part of what a test prints. A test that prints in an endless
/// loop would otherwise use up all the memory.
type CappedWriter() =
    inherit TextWriter()
    let limit = 600
    let text = StringBuilder()
    override _.Encoding = Encoding.UTF8

    override _.Write(c: char) =
        lock text (fun () ->
            if text.Length < limit then
                text.Append c |> ignore)

    override _.Write(s: string) =
        if not (isNull s) then
            lock text (fun () ->
                if text.Length < limit then
                    text.Append(s, 0, min s.Length (limit - text.Length)) |> ignore)

    override _.Write(buffer: char[], index: int, count: int) =
        lock text (fun () ->
            if text.Length < limit then
                text.Append(buffer, index, min count (limit - text.Length)) |> ignore)

    member _.Text = lock text (fun () -> text.ToString())

let private blank (test: TestCase) status message =
    { Name = test.Method.Name
      Status = status
      Message = message
      Output = null
      TestCode = test.Code
      TaskId = test.TaskId }

let private runOne (test: TestCase) =
    let captured = new CappedWriter()
    let out = Console.Out
    let err = Console.Error
    Console.SetOut captured
    Console.SetError captured

    let status, message =
        try
            try
                execute test
                "pass", null
            with ex ->
                let ex = unwrap ex

                match test.Kind with
                | Property _ -> "fail", ex.Message
                | Fact when isAssertion ex -> "fail", ex.Message
                // `failwith` raises a plain Exception, and its type name tells the student nothing.
                | Fact when ex.GetType() = typeof<Exception> -> "error", ex.Message
                | Fact -> "error", $"{ex.GetType().FullName}: {ex.Message}"
        finally
            Console.SetOut out
            Console.SetError err

    { blank test status message with
        Output = captured.Text }

let private crashed =
    "The test run stopped while this test was running. "
    + "That usually means a stack overflow, which is caused by recursion that never ends or goes too deep. "
    + "A call to exit also stops the test run."

let private notRun = "This test did not run, because an earlier test stopped the test run."

/// A stack overflow kills the process and cannot be caught. So the run keeps a
/// journal on the memory disk: first the list of tests, then each result as soon
/// as its test finishes. If the process dies, run.sh starts the runner again, and
/// `recover` builds the results from the journal.
type private Journal(path: string, tests: TestCase[]) =
    let writer =
        if isNull path then
            null
        else
            new BinaryWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, false))

    let text (s: string) =
        writer.Write(if isNull s then "" else s)

    do
        if not (isNull writer) then
            writer.Write tests.Length

            for t in tests do
                text t.Method.Name
                writer.Write(not (isNull t.Code))
                text t.Code
                writer.Write t.TaskId

            writer.Flush()

    member _.Add(index: int, result: TestResult) =
        if not (isNull writer) then
            writer.Write index
            text result.Status
            writer.Write(not (isNull result.Message))
            text result.Message
            text result.Output
            writer.Flush()

/// Builds the results of a run that died, from its journal.
let recover (path: string) : TestResult[] option =
    try
        use reader = new BinaryReader(File.OpenRead path)
        let count = reader.ReadInt32()

        let results =
            Array.init count (fun _ ->
                let name = reader.ReadString()
                let hasCode = reader.ReadBoolean()
                let code = reader.ReadString()

                { Name = name
                  Status = null
                  Message = null
                  Output = null
                  TestCode = (if hasCode then code else null)
                  TaskId = reader.ReadInt32() })

        try
            while true do
                let index = reader.ReadInt32()
                let status = reader.ReadString()
                let hasMessage = reader.ReadBoolean()
                let message = reader.ReadString()
                let output = reader.ReadString()

                results[index] <-
                    { results[index] with
                        Status = status
                        Message = (if hasMessage then message else null)
                        Output = output }
        with :? EndOfStreamException ->
            ()

        // The first test without a result is the one that was running.
        let mutable found = false

        for i in 0 .. count - 1 do
            if isNull results[i].Status then
                results[i] <-
                    { results[i] with
                        Status = "error"
                        Message = (if found then notRun else crashed) }

                found <- true

        Some results
    with _ ->
        None

type private Run(tests: TestCase[], journalPath: string, testLimit: TimeSpan, deadline: TimeSpan, clock: Stopwatch) =
    let results: TestResult[] = Array.zeroCreate tests.Length
    let journal = Journal(journalPath, tests)
    let finished = new SemaphoreSlim(0)
    let gate = obj ()
    let mutable generation = 0

    let work (mine: int) (first: int) () =
        let mutable i = first

        while i < tests.Length && Volatile.Read &generation = mine do
            let result = runOne tests[i]

            lock gate (fun () ->
                if generation = mine then
                    results[i] <- result
                    journal.Add(i, result)
                    finished.Release() |> ignore)

            i <- i + 1

    let start (first: int) =
        let thread = Thread(work generation first, 64 * 1024 * 1024)
        thread.IsBackground <- true
        thread.Start()

    member _.Go() =
        start 0
        let mutable i = 0

        while i < tests.Length do
            let remaining = deadline - clock.Elapsed
            let wait = if remaining < testLimit then remaining else testLimit

            let completed = wait > TimeSpan.Zero && finished.Wait wait

            let completed =
                completed
                || lock gate (fun () ->
                    if isNull (box results[i]) then
                        // Stop the stuck thread from recording anything later.
                        generation <- generation + 1
                        false
                    else
                        // The test finished just as the wait ran out.
                        finished.Wait()
                        true)

            if completed then
                i <- i + 1
            else
                let seconds = int (Math.Ceiling testLimit.TotalSeconds)

                results[i] <-
                    blank tests[i] "error" $"This test took longer than {seconds} seconds, so it was stopped. Check for a loop that never ends."

                journal.Add(i, results[i])

                if deadline - clock.Elapsed > TimeSpan.FromSeconds 1.0 then
                    start (i + 1)
                    i <- i + 1
                else
                    for j in i + 1 .. tests.Length - 1 do
                        results[j] <-
                            blank tests[j] "error" "This test did not run, because the tests before it used up all the time allowed."

                    i <- tests.Length

        results

/// `journalPath` is null for the warm-up, which keeps no journal.
let run (tests: TestCase[]) (journalPath: string) (testLimit: TimeSpan) (deadline: TimeSpan) (clock: Stopwatch) =
    Run(tests, journalPath, testLimit, deadline, clock).Go()
