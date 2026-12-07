// Writes rd.xml, which lists the printf code that the native compiler build has to include.
//
// FSharp.Core builds the code behind `sprintf` and friends by reflection at run time, one piece for
// each combination of argument types. A native program holds only the code that was compiled into it,
// so the build has to be told which combinations to include. This script lists every combination of
// up to three arguments of the common types, which is far more than the compiler uses for a normal
// compile. If the compiler still meets a missing combination, it fails, and the runner compiles the
// solution with the SDK's compiler.
//
// Usage: dotnet fsi rd.fsx > rd.xml

let types =
    [ "Object"; "Int32"; "UInt16"; "Int64"; "Char"; "Boolean"; "Byte"; "Double" ]
    |> List.map (fun name -> $"System.{name}, System.Private.CoreLib")

// Each method's name, how many argument types it takes, and whether a type for the rest of the
// format follows them.
let methods =
    [ "CaptureFinal1", 1, false
      "CaptureFinal2", 2, false
      "CaptureFinal3", 3, false
      "Capture1", 1, true
      "Capture2", 2, true
      "Capture3", 3, true
      "CaptureLittleA", 1, true
      "OneStepWithArg", 1, false
      "TwoStepWithArg", 2, false ]

let rec combinations count =
    if count = 0 then
        [ [] ]
    else
        [ for first in types do
              for rest in combinations (count - 1) do
                  first :: rest ]

let specializations =
    "Microsoft.FSharp.Core.PrintfImpl+Specializations`3[[Microsoft.FSharp.Core.Unit, FSharp.Core],"
    + "[System.String, System.Private.CoreLib],[System.String, System.Private.CoreLib]]"

printfn """<Directives xmlns="http://schemas.microsoft.com/netfx/2013/01/metadata">"""
printfn """ <Application>"""
printfn """  <Assembly Name="FSharp.Core">"""
printfn $"""   <Type Name="{specializations}" Dynamic="Required All">"""

for name, count, hasRest in methods do
    for combination in combinations count do
        let arguments =
            combination @ (if hasRest then [ types.Head ] else [])
            |> List.map (fun argument -> $"""<GenericArgument Name="{argument}" />""")
            |> String.concat ""

        printfn $"""    <Method Name="{name}" Dynamic="Required">{arguments}</Method>"""

printfn """   </Type>"""

// The compiler's error messages take their arguments through functions built by reflection.
for argument in types do
    printfn $"""   <Type Name="Microsoft.FSharp.Reflection.DynamicFunction`2[[{argument}],[System.Object, System.Private.CoreLib]]" Dynamic="Required All" />"""

printfn """  </Assembly>"""
printfn """ </Application>"""
printfn """</Directives>"""
