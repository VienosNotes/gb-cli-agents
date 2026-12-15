module Program

open System
open Common

[<EntryPoint>]
let main argv =
    Console.OutputEncoding <- Text.UTF8Encoding(false)
    Console.InputEncoding <- Text.UTF8Encoding(false)
    try
        match Cli.parse (Array.toList argv) with
        | None -> ()
        | Some args ->
            let api = Auth.connect args
            if args.Kind<>"auth" then Commands.run args api
        0
    with
    | FailureCode(code,msg) -> eprintfn "gb: %s" msg; code
    | :? IO.IOException as e -> eprintfn "gb: %s" e.Message; 1
    | :? UnauthorizedAccessException -> eprintfn "gb: Access denied"; 1
    | :? ComponentModel.Win32Exception -> eprintfn "gb: Cannot run Git; check PATH"; 1
    | _ -> eprintfn "gb: Invalid configuration or unexpected API response"; 1
