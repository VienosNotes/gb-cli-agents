// Run after dotnet build under a Windows user with a Credential Manager session.
open System
open System.Diagnostics
open System.IO
open System.Net
open System.Net.Sockets
open System.Text

if not (OperatingSystem.IsWindows()) then failwith "Requires Windows"
let exe =
    match fsi.CommandLineArgs |> Array.tail with
    | [||] -> Path.Combine(__SOURCE_DIRECTORY__, "../src/bin/Debug/net10.0/gb.exe")
    | [|path|] -> Path.GetFullPath path
    | _ -> failwith "Expected an optional gb.exe path"
let server = new TcpListener(IPAddress.Loopback, 0)
server.Start()
let host = $"127.0.0.1:{(server.LocalEndpoint :?> IPEndPoint).Port}"
let url = $"http://{host}/Test-{Guid.NewGuid():N}"
let run args input expected =
    let psi = ProcessStartInfo(exe, UseShellExecute=false, RedirectStandardInput=true,
                               RedirectStandardOutput=true, RedirectStandardError=true)
    for arg in args do psi.ArgumentList.Add arg
    psi.Environment.Remove "GB_TOKEN" |> ignore
    psi.Environment["GB_HOST"] <- url
    psi.Environment["NO_PROXY"] <- "127.0.0.1"
    use child = Process.Start psi
    child.StandardInput.WriteLine(string input)
    child.StandardInput.Close()
    if not (child.WaitForExit 10000) then
        child.Kill()
        failwith "Timeout"
    let output = child.StandardOutput.ReadToEnd() + child.StandardError.ReadToEnd()
    if output.Contains "dummy-" then failwith "Token leaked in output"
    if child.ExitCode<>expected then failwith $"Unexpected exit code {child.ExitCode}: {output}"
    output

let reply (token:string) login =
    async {
        use! client = server.AcceptTcpClientAsync() |> Async.AwaitTask
        use stream = client.GetStream()
        use reader = new StreamReader(stream,Encoding.ASCII)
        let first = reader.ReadLine()
        let mutable auth = false
        let mutable line = reader.ReadLine()
        while not (String.IsNullOrEmpty line) do
            if line = "Authorization: token " + token then auth <- true
            line <- reader.ReadLine()
        let body = "{\"login\":\"" + login + "\"}"
        let bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}")
        stream.Write bytes
        if not auth || first <> $"GET {Uri(url).AbsolutePath}/api/v3/user HTTP/1.1" then
            failwith "Unexpected authentication or path"
    } |> Async.StartAsTask

let login = ["auth";"login";"--url";url;"--with-token"]
let status = ["auth";"status";"--hostname";host]
let logout = ["auth";"logout";"--hostname";url]
let request args token user code =
    let response = reply token user
    let output = run args token code
    if not (response.Wait 5000) then failwith "Request missing"
    if code=0 && not (output.Contains "alice (Windows Credential Manager)") then
        failwith "Unexpected credential source"

try
    if not ((run ["auth";"status"] "" 0).Contains "anonymous") then failwith "URL already registered"
    try
        request login "dummy-first" "alice" 0
        request status "dummy-first" "alice" 0
        request login "dummy-other" "bob" 2
        request status "dummy-first" "alice" 0
        request login "dummy-next" "alice" 0
        request status "dummy-next" "alice" 0
        if not ((run ["auth";"status";"--hostname";url.ToLowerInvariant()] "" 0).Contains "anonymous") then
            failwith "Case-sensitive paths collided"
    finally
        run logout "" 0 |> ignore
    if not ((run ["auth";"status"] "" 0).Contains "anonymous") then failwith "Logout failed"
    printfn "Windows Credential Manager integration passed"
finally
    server.Stop()
