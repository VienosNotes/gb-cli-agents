module Common

open System
open System.Diagnostics
open System.Net.Http
open System.Text
open System.Text.Json
open System.Text.Json.Nodes

exception FailureCode of int * string
let fail code msg = raise (FailureCode(code,msg))
let usage msg = fail 2 msg
let check condition msg = if not condition then usage msg
let blank = String.IsNullOrWhiteSpace
let env name = Environment.GetEnvironmentVariable name |> Option.ofObj |> Option.filter (blank >> not)
let escape (s:string) = Uri.EscapeDataString s
let str (s:string) = JsonValue.Create(s) :> JsonNode
let field (k:string) (node:JsonNode) =
    if isNull node then null else node[k]
let value (node:JsonNode) = if isNull node then "" else node.ToString()
let get k node = field k node |> value
let required k node =
    let s = get k node
    if blank s then fail 1 $"Missing {k} in response"
    s
let items (node:JsonNode) =
    match node with
    | :? JsonArray as a -> Seq.toList a
    | _ -> fail 1 "Expected a JSON array"
let json (pairs:(string * JsonNode) list) =
    let o = JsonObject()
    for k,v in pairs do o[k] <- if isNull v then null else v.DeepClone()
    o :> JsonNode
let array (nodes:JsonNode list) = JsonArray(List.toArray nodes) :> JsonNode

let gitAt dir args =
    let info = ProcessStartInfo("git", WorkingDirectory=dir, UseShellExecute=false,
                                RedirectStandardOutput=true, RedirectStandardError=true)
    info.Environment.Remove("GB_TOKEN") |> ignore
    info.Environment["GIT_TERMINAL_PROMPT"] <- "0"
    info.Environment["GIT_LITERAL_PATHSPECS"] <- "1"
    if dir <> "." then
        // Hooks can export the caller's repository to child Git processes.
        for key in ["GIT_DIR"; "GIT_WORK_TREE"; "GIT_INDEX_FILE"; "GIT_COMMON_DIR"
                    "GIT_OBJECT_DIRECTORY"; "GIT_ALTERNATE_OBJECT_DIRECTORIES"] do
            info.Environment.Remove(key) |> ignore
    for arg in args do info.ArgumentList.Add arg
    use child = Process.Start info
    let errors = child.StandardError.ReadToEndAsync()
    let output = child.StandardOutput.ReadToEnd()
    child.WaitForExit()
    errors.GetAwaiter().GetResult() |> ignore
    child.ExitCode, output

let git args = gitAt "." args

type Api = { Root:string; Token:string option }

let private client =
    let handler = new HttpClientHandler(AllowAutoRedirect=false, UseCookies=false)
    new HttpClient(handler, Timeout=TimeSpan.FromSeconds 30.)

let request api verb path (body:JsonNode) =
    let write = verb <> "GET"
    if write && api.Token.IsNone then fail 4 "Run gb auth login before writing"
    use req = new HttpRequestMessage(HttpMethod verb, api.Root + "/api/v3" + path)
    req.Headers.Accept.ParseAdd("application/json")
    api.Token |> Option.iter (fun token ->
        check (not (token |> Seq.exists Char.IsWhiteSpace)) "Invalid token"
        req.Headers.Authorization <- Headers.AuthenticationHeaderValue("token",token))
    if not (isNull body) then req.Content <- new StringContent(body.ToJsonString(), Encoding.UTF8,"application/json")
    try
        use response = client.Send req
        let code = int response.StatusCode
        if code = 401 then fail 4 "GitBucket rejected authentication (401)"
        if not response.IsSuccessStatusCode then
            let note = if write && code >= 500 then "; check the result before retrying" else ""
            fail 1 $"GitBucket {verb} HTTP {code}{note}"
        let bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        if bytes.Length=0 && verb="DELETE" then null
        else
            let result = JsonNode.Parse(Encoding.UTF8.GetString bytes)
            if isNull result then raise (JsonException())
            result
    with
    | :? HttpRequestException | :? OperationCanceledException | :? JsonException ->
        if write then fail 1 "Write result unknown; check GitBucket before retrying"
        fail 1 "Cannot read GitBucket response; check connection, TLS and URL"
