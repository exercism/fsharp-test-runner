/// A few tests of our own. While the compiler works on the student's code in another
/// process, the runner runs these, so that the code that finds tests, runs them and
/// writes the results is already loaded and compiled when the real tests arrive.
module Runner.Warmup

open System
open System.Diagnostics
open Xunit
open FsUnit.Xunit

type Shape =
    | Circle of float
    | Square of int

module Light =
    [<Fact>]
    let ``passes`` () =
        1 |> should equal 1
        "a" |> should equal "a"
        true |> should equal true
        [ 1; 2 ] |> should equal [ 1; 2 ]
        Some 1 |> should equal (Some 1)

module Tests =
    [<Fact>]
    let ``passes`` () =
        1 |> should equal 1
        "a" |> should equal "a"
        true |> should equal true
        [ 1; 2 ] |> should equal [ 1; 2 ]
        [| "a" |] |> should equal [| "a" |]
        Some 1 |> should equal (Some 1)
        (1, "a") |> should equal (1, "a")
        Circle 1.0 |> should equal (Circle 1.0)
        1.05 |> should (equalWithin 0.1) 1.0
        (fun () -> failwith "x" |> ignore) |> should throw typeof<Exception>
        printfn "output %d" 1

    [<Fact(Skip = "skipped")>]
    let ``fails`` () = [ 1 ] |> should equal [ 2 ]

    [<Fact>]
    let ``throws`` () : unit = failwith "x"

let run (level: string) =
    try
        let bindings: TestSource.Binding list =
            [ { Name = "passes"; Code = "1 |> should equal 1" }
              { Name = "fails"; Code = "1 |> should equal 2" } ]

        let types =
            typeof<Shape>.DeclaringType.GetNestedTypes()
            |> Array.filter (fun t -> t.Name = (if level = "light" then "Light" else "Tests"))

        let tests = TestRun.discover types [ bindings ]

        TestRun.run tests null (TimeSpan.FromSeconds 5.0) (TimeSpan.FromSeconds 5.0) (Stopwatch.StartNew())
        |> Results.writeTests null

        Results.writeError null "x"
    with _ ->
        ()
