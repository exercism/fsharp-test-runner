// Splits the .NET reference assemblies into a small "core" set and the full set,
// and writes the words that tell the compiler when the core set is not enough.
//
// Reading all 167 reference assemblies takes the F# compiler about 0.1 seconds
// longer than reading the few that most solutions use. So the compiler starts
// with the core set if that is certain to give the same result as the full set.
// It is certain if the source has none of the words in ref-words.txt. A word is in
// that file if it could make a name mean something else once the other assemblies
// are present:
//   - the first part of a namespace that only the other assemblies have
//     (`Json` for System.Text.Json);
//   - the name of every type that the other assemblies add to a namespace that the
//     core set also has (`Process` in System.Diagnostics);
//   - the name of an extension method in the other assemblies, if the core set has
//     an extension method with the same name and the receiver's type is one that
//     code can have without the other assemblies.
// If the core set is used and the compile fails for any reason, the compiler runs
// again with the full set, so a solution that needs more still compiles.
//
// Usage: dotnet fsi make-refs.fsx <ref-pack-dir> <out-dir>
open System
open System.Collections.Generic
open System.Collections.Immutable
open System.IO
open System.Reflection
open System.Reflection.Metadata
open System.Reflection.PortableExecutable

let refDir = fsi.CommandLineArgs[1]
let outDir = fsi.CommandLineArgs[2]

let core =
    set
        [ "System.Runtime"
          "System.Collections"
          "System.Linq"
          "System.Console"
          "System.Text.RegularExpressions"
          "System.Runtime.Numerics"
          "System.Threading"
          "System.Threading.Thread"
          "System.Threading.Tasks.Parallel"
          "System.Numerics.Vectors"
          // These three are here because their names clash with common words:
          // LINQ method names, `Binary`, `Queue` and `Stack`. `Vector` and `Thread` are above for the same reason.
          "System.Linq.AsyncEnumerable"
          "System.Memory"
          "System.Collections.NonGeneric"
          // FSharp.Core's own signatures mention types from these two.
          "System.Net.Requests"
          "System.Net.WebClient"
          // Libraries built for older targets find the framework through these.
          "netstandard"
          "mscorlib" ]

/// Says where a type in a signature comes from: "here" for a type of the assembly
/// being read, the name of another assembly, or "" for anything else.
type Origin(md: MetadataReader) =
    interface ISignatureTypeProvider<string, obj> with
        member _.GetArrayType(_, _) = ""
        member _.GetByReferenceType t = t
        member _.GetFunctionPointerType _ = ""
        member _.GetGenericInstantiation(t, _) = t
        member _.GetGenericMethodParameter(_, _) = ""
        member _.GetGenericTypeParameter(_, _) = ""
        member _.GetModifiedType(_, t, _) = t
        member _.GetPinnedType t = t
        member _.GetPointerType _ = ""
        member _.GetPrimitiveType _ = ""
        member _.GetSZArrayType _ = ""
        member _.GetTypeFromDefinition(_, _, _) = "here"

        member _.GetTypeFromReference(reader, handle, _) =
            let scope = (reader.GetTypeReference handle).ResolutionScope

            if scope.Kind = HandleKind.AssemblyReference then
                reader.GetString (reader.GetAssemblyReference(AssemblyReferenceHandle.op_Explicit scope)).Name
            else
                "here"

        member _.GetTypeFromSpecification(_, _, _, _) = ""

type ExtensionMethod = { Name: string; Receiver: string }

type TypeInfo =
    { Namespace: string
      Name: string
      Extensions: ExtensionMethod list }

let isExtension (md: MetadataReader) (attributes: CustomAttributeHandleCollection) =
    attributes
    |> Seq.exists (fun h ->
        let ctor = (md.GetCustomAttribute h).Constructor

        ctor.Kind = HandleKind.MemberReference
        && (let parent = (md.GetMemberReference(MemberReferenceHandle.op_Explicit ctor)).Parent

            parent.Kind = HandleKind.TypeReference
            && md.GetString (md.GetTypeReference(TypeReferenceHandle.op_Explicit parent)).Name = "ExtensionAttribute"))

let read (dll: string) =
    use pe = new PEReader(File.OpenRead dll)
    let md = pe.GetMetadataReader()
    let origin = Origin md

    [ for handle in md.TypeDefinitions do
          let t = md.GetTypeDefinition handle

          if t.Attributes &&& TypeAttributes.VisibilityMask = TypeAttributes.Public then
              let name = md.GetString t.Name
              let tick = name.IndexOf '`'

              { Namespace = md.GetString t.Namespace
                Name = (if tick < 0 then name else name.Substring(0, tick))
                Extensions =
                  [ for m in t.GetMethods() do
                        let m = md.GetMethodDefinition m

                        if m.Attributes.HasFlag MethodAttributes.Public && isExtension md (m.GetCustomAttributes()) then
                            let signature = m.DecodeSignature(origin, null)

                            if signature.ParameterTypes.Length > 0 then
                                { Name = md.GetString m.Name
                                  Receiver = signature.ParameterTypes[0] } ] } ]

let assemblies =
    Directory.GetFiles(refDir, "*.dll")
    |> Array.map (fun dll -> Path.GetFileNameWithoutExtension dll, read dll)

let coreTypes =
    assemblies |> Seq.filter (fun (name, _) -> core.Contains name) |> Seq.collect snd |> List.ofSeq

let coreNamespaces = coreTypes |> Seq.map (fun t -> t.Namespace) |> set

let prefixes (ns: string) =
    let parts = ns.Split '.'
    [ for i in 1 .. parts.Length -> String.Join(".", parts[0 .. i - 1]) ]

let corePrefixes = coreNamespaces |> Seq.collect prefixes |> set

let coreExtensionNames =
    coreTypes |> Seq.collect (fun t -> t.Extensions) |> Seq.map (fun e -> e.Name) |> set

let words = SortedSet<string>(StringComparer.Ordinal)
let reasons = List<string>()

for name, types in assemblies do
    if not (core.Contains name) then
        for t in types do
            if corePrefixes.Contains t.Namespace then
                words.Add t.Name |> ignore
                reasons.Add $"{t.Name}\ttype in {name}, namespace {t.Namespace}"

                for e in t.Extensions do
                    let receiverNeedsThisAssembly = e.Receiver = "here" || (e.Receiver <> "" && not (core.Contains e.Receiver))

                    if not receiverNeedsThisAssembly && coreExtensionNames.Contains e.Name then
                        words.Add e.Name |> ignore
                        reasons.Add $"{e.Name}\textension method in {name}, receiver from '{e.Receiver}'"
            else
                let firstNew = prefixes t.Namespace |> List.find (fun p -> not (corePrefixes.Contains p))
                words.Add(firstNew.Substring(firstNew.LastIndexOf '.' + 1)) |> ignore
                reasons.Add $"{firstNew.Substring(firstNew.LastIndexOf '.' + 1)}\tnamespace {t.Namespace} in {name}"

Directory.CreateDirectory(Path.Combine(outDir, "ref")) |> ignore
Directory.CreateDirectory(Path.Combine(outDir, "ref-core")) |> ignore

for dll in Directory.GetFiles(refDir, "*.dll") do
    let file = Path.GetFileName dll
    File.Copy(dll, Path.Combine(outDir, "ref", file), true)

    if core.Contains(Path.GetFileNameWithoutExtension dll) then
        File.Copy(dll, Path.Combine(outDir, "ref-core", file), true)

File.WriteAllLines(Path.Combine(outDir, "ref-words.txt"), words)
// This second file is only for people. It says why each word is in the list.
File.WriteAllLines(Path.Combine(outDir, "ref-words-reasons.txt"), reasons |> Seq.distinct |> Seq.sort)
printfn "%d assemblies, %d in the core set, %d words" assemblies.Length core.Count words.Count
