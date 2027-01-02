module Exercism.TestRunner.FSharp.Output

open System
open System.Text.Json
open System.IO
open System.Text.Json.Serialization
open Exercism.TestRunner.FSharp.Core

type JsonTestResult =
    { [<JsonPropertyName("name")>]
      Name: string
      [<JsonPropertyName("status")>]
      Status: string
      [<JsonPropertyName("message")>]
      Message: string
      [<JsonPropertyName("output")>]
      Output: string
      [<JsonPropertyName("test_code")>]
      TestCode: string
      [<JsonPropertyName("task_id")>]
      TaskId: Nullable<int> }

type JsonFeatures =
    { [<JsonPropertyName("tests")>]
      Tests: string [] }

type JsonTestRun =
    { [<JsonPropertyName("features")>]
      Features: JsonFeatures
      [<JsonPropertyName("status")>]
      Status: string
      [<JsonPropertyName("message")>]
      Message: string
      [<JsonPropertyName("tests")>]
      Tests: JsonTestResult [] }

let private jsonSerializerOptions = JsonSerializerOptions()
jsonSerializerOptions.DefaultIgnoreCondition <- JsonIgnoreCondition.WhenWritingNull
jsonSerializerOptions.WriteIndented <- true

let private toJsonTestStatus (testStatus: TestStatus) =
    match testStatus with
    | Pass -> "pass"
    | Fail -> "fail"
    | Error -> "error"

let private toJsonTestResult (testResult: TestResult) =
    { Name = testResult.Name
      Message = testResult.Message |> Option.toObj
      Output = testResult.Output |> Option.toObj
      TestCode = testResult.TestCode
      TaskId = testResult.TaskId |> Option.toNullable
      Status = toJsonTestStatus testResult.Status }

let private features: JsonFeatures =
    { Tests = [| "results_per_test"; "task_ids" |] }

let private toJsonTestRun (testRun: TestRun) =
    { Features = features
      Message = testRun.Message |> Option.toObj
      Status = toJsonTestStatus testRun.Status
      Tests =
          testRun.Tests
          |> Seq.map toJsonTestResult
          |> Seq.toArray }

let private serializeTestResults (testRun: TestRun) =
    JsonSerializer.Serialize(toJsonTestRun testRun, jsonSerializerOptions)

/// Serializes a small test run, so that the JSON serializer has already built its code for these types.
let warmUp () =
    let testResult =
        { Name = ""
          Message = None
          Output = None
          TaskId = Some 1
          TestCode = ""
          Status = TestStatus.Pass
          Line = 0 }

    serializeTestResults { Message = None; Status = TestStatus.Pass; Tests = [| testResult |] } |> ignore

let writeTestResults context testRun =
    File.WriteAllText(context.ResultsFile, serializeTestResults testRun)
