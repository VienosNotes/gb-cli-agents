module Program

open System
open System.Reflection
open Common

let private printVersion () =
    let info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()
    // The SDK appends SourceRevisionId when building from a Git checkout.
    match info.InformationalVersion.Split('+', 2) with
    | [|version; revision|] -> printfn "gb v%s (%s)" version revision
    | parts -> printfn "gb v%s (unknown commit)" parts[0]

[<EntryPoint>]
let main argv =
    Console.OutputEncoding <- Text.UTF8Encoding(false)
    Console.InputEncoding <- Text.UTF8Encoding(false)
    try
        match Array.toList argv with
        | ["-v"] | ["--version"] -> printVersion()
        | args ->
            match Cli.parse args with
            | None -> ()
            | Some command ->
                let api = Auth.connect command
                if command.Kind<>"auth" then Commands.run command api
        0
    with
    | FailureCode(code,msg) -> eprintfn "gb: %s" msg; code
    | :? IO.IOException as e -> eprintfn "gb: %s" e.Message; 1
    | :? UnauthorizedAccessException -> eprintfn "gb: Access denied"; 1
    | :? ComponentModel.Win32Exception -> eprintfn "gb: Cannot run Git; check PATH"; 1
    | _ -> eprintfn "gb: Invalid configuration or unexpected API response"; 1
