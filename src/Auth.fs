module Auth

open System
open System.IO
open System.Text.Json.Nodes
open System.Text.RegularExpressions
open Common
open Cli

let private home = Environment.GetFolderPath Environment.SpecialFolder.UserProfile
let private folder = Path.Combine(home,".gb")
let private path = Path.Combine(folder,"credential")
let private windows = OperatingSystem.IsWindows()
let private fileMode = UnixFileMode.UserRead ||| UnixFileMode.UserWrite
let private dirMode = fileMode ||| UnixFileMode.UserExecute

let private validate (info:FileSystemInfo) mode =
    let error = "Unsafe credential path or permissions: " + info.FullName
    check (isNull info.LinkTarget) error
    if info.Exists then
        check (not (info.Attributes.HasFlag FileAttributes.ReparsePoint)) error
        check (File.GetUnixFileMode(info.FullName)=mode) error

let private verify () =
    check (not (blank home)) "User profile unavailable"
    validate (DirectoryInfo folder) dirMode
    validate (FileInfo path) fileMode

let private load () =
    verify()
    if File.Exists path then
        try JsonNode.Parse(File.ReadAllText path).AsObject()
        with _ -> usage "Invalid credential file"
    else JsonObject()

let private save (entries:JsonObject) =
    verify()
    if entries.Count=0 then File.Delete path
    else
        if not (Directory.Exists folder) then Directory.CreateDirectory(folder,dirMode) |> ignore
        verify()
        let temp = Path.Combine(folder,Path.GetRandomFileName())
        let options = FileStreamOptions(Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None)
        options.UnixCreateMode <- Nullable fileMode
        use stream = new FileStream(temp,options)
        try
            validate (FileInfo temp) fileMode
            use writer = new StreamWriter(stream)
            writer.Write(entries.ToJsonString())
            writer.Dispose()
            File.Move(temp,path,true)
        finally
            stream.Dispose()
            File.Delete temp

let private root (s:string) =
    let url = if s.Contains "://" then s else "https://" + s
    match Uri.TryCreate(url,UriKind.Absolute) with
    | true,u when (u.Scheme="https" || u.Scheme="http")
                  && u.UserInfo="" && u.Query="" && u.Fragment="" && not (blank u.Host) ->
        u.AbsoluteUri.TrimEnd '/'
    | _ -> usage "Use an HTTP or HTTPS GitBucket URL without user information, query or fragment"

let private originUrl options =
    try
        let code,remote = git (["remote";"get-url"] @ options @ ["origin"])
        if code<>0 then None else Some(remote.TrimEnd('\r','\n'))
    with :? ComponentModel.Win32Exception -> None

let origin () =
    originUrl [] |> Option.bind (fun raw ->
        let url =
            if raw.Contains "://" then raw
            else Regex.Replace(raw,@"^(?:[^/@:]+@)?([^/:]+):(.+)$","ssh://$1/$2")
        match Uri.TryCreate(url,UriKind.Absolute) with
        | true,u when List.contains u.Scheme ["https";"http";"ssh"] -> Some u
        | _ -> usage "Unsupported origin; specify GB_HOST and -R")

let private loginCandidate () =
    // Only accept a single standard GitBucket fetch URL. Never echo the raw remote.
    originUrl ["--all"] |> Option.bind (fun raw ->
        match Uri.TryCreate(raw,UriKind.Absolute) with
        | true,u when (u.Scheme="https" || u.Scheme="http") && u.UserInfo="" &&
                      u.Query="" && u.Fragment="" && not (raw |> Seq.exists Char.IsControl) &&
                      not (raw.Contains '\\') ->
            let suffix = Regex.Match(u.AbsolutePath,@"/git/[^/]+/[^/]+\.git\z")
            if suffix.Success then Some(root (u.GetLeftPart(UriPartial.Authority) + u.AbsolutePath.Substring(0,suffix.Index)))
            else None
        | _ -> None)

let private prompt message =
    eprintf "%s" message
    let answer = Console.ReadLine()
    check (not (isNull answer)) "Login cancelled"
    answer.Trim()

let private confirm message defaultYes =
    let choices = if defaultYes then " [Y/n] " else " [y/N] "
    match (prompt (message+choices)).ToLowerInvariant() with
    | "" -> defaultYes
    | "y" | "yes" -> true
    | "n" | "no" -> false
    | _ -> usage "Expected yes or no; login cancelled"

let private interactive (a:Args) = not (a.Has "with-token" || Console.IsInputRedirected)

let private repoFrom (u:Uri) (remote:Uri) =
    let parts = remote.AbsolutePath.Trim('/').Split('/')
    if parts.Length<2 then None else
    let prefix = parts[..parts.Length-3] |> String.concat "/"
    let basePath = u.AbsolutePath.Trim '/'
    let matches =
        if remote.Scheme="ssh" then u.Host=remote.Host
        else u.Authority=remote.Authority && u.Scheme=remote.Scheme &&
             (prefix=basePath || prefix=(basePath+"/git").TrimStart('/'))
    if not matches then None else
    let repo = parts[parts.Length-2..] |> String.concat "/" |> Uri.UnescapeDataString
    Some(Regex.Replace(repo,@"\.git$",""))

let repoPath (s:string) =
    let parts = s.Split '/'
    check (parts.Length=2 && parts |> Array.forall(fun p -> not (blank p || p="." || p=".." || p.Contains '\\'))) "Expected OWNER/REPO"
    parts |> Array.map escape |> String.concat "/"

let repo (a:Args) api =
    let s =
        a.Opt "repo" |> Option.orElseWith(fun () -> env "GITBUCKET_REPO")
        |> Option.orElseWith(fun () -> origin() |> Option.bind (repoFrom (Uri api.Root)))
        |> Option.defaultWith(fun () ->
            if a.Kind="repo" then usage "Specify gb repo view OWNER/REPO for this host"
            usage "Specify -R OWNER/REPO for this host")
    repoPath s

let private select (a:Args) (roots:string list) =
    check (not (a.Has "hostname" && a.Has "url")) "Choose --hostname or --url"
    let explicitHost = a.Opt "hostname" |> Option.orElseWith(fun () -> a.Opt "url")
    match explicitHost |> Option.orElseWith(fun () -> env "GB_HOST") with
    | Some name ->
        let url = root name
        if a.Has "url" || name.Contains "://" || a.Action="login" then url
        else roots |> List.tryFind(fun r -> (Uri r).Authority=(Uri url).Authority) |> Option.defaultValue url
    | None when a.Action="login" ->
        check (interactive a) "Specify --hostname, --url or GB_HOST for non-interactive login"
        match loginCandidate() with
        | Some url when confirm $"Detected GitBucket URL from origin: {url}\nUse this URL?" true -> url
        | _ ->
            let url = prompt "GitBucket URL: "
            check (not (blank url)) "Login cancelled"
            root url
    | None ->
        let matches =
            match origin() with
            | Some remote -> roots |> List.filter(fun r -> (repoFrom (Uri r) remote).IsSome)
            | None -> roots
        match matches with
        | [r] -> r
        | _ -> usage "Specify GB_HOST or register the matching origin with gb auth login"

let private inputToken (a:Args) =
    if a.Has "with-token" then Console.In.ReadToEnd().Trim()
    else
        check (not Console.IsInputRedirected) "Use --with-token to read from stdin"
        eprintf "Account Settings > Applications > Personal access token: "
        let buf = Text.StringBuilder()
        let mutable doneReading = false
        while not doneReading do
            let key = Console.ReadKey true
            match key.Key with
            | ConsoleKey.Enter -> doneReading <- true
            | ConsoleKey.Backspace when buf.Length>0 -> buf.Length <- buf.Length-1
            | _ when not (Char.IsControl key.KeyChar) -> buf.Append key.KeyChar |> ignore
            | _ -> ()
        eprintfn ""
        buf.ToString()

let connect (a:Args) =
    let envToken = env "GB_TOKEN"
    let managing = a.Kind="auth" && a.Action<>"status"
    if envToken.IsSome && not managing then
        check ((env "GB_HOST").IsSome) "GB_TOKEN requires GB_HOST"
    // A CI token must never be redirected by an installation path in local settings.
    let useEnv = envToken.IsSome && not managing
    let entries = if useEnv || windows then JsonObject() else load()
    let roots =
        if useEnv then []
        elif windows then WindowsCredentials.roots()
        else entries |> Seq.map (fun p -> p.Key) |> Seq.toList
    let url = select a roots
    let saved =
        if useEnv then None
        elif windows then WindowsCredentials.read url
        elif isNull entries[url] then None
        else Some(required "login" entries[url],required "token" entries[url])
    let storage = if windows then "Windows Credential Manager" else "plaintext " + path
    let target = Uri url
    if target.Scheme="http" && not target.IsLoopback then
        if a.Kind="auth" && a.Action="login" then
            eprintfn "Warning: HTTP sends your token unencrypted to %s" url
            if not (a.Has "allow-http") then
                check (interactive a) "Use HTTPS or explicitly pass --allow-http to gb auth login"
                check (confirm "Allow HTTP connection?" false) "Login cancelled"
        else
            check saved.IsSome "Use HTTPS or register this URL with gb auth login --allow-http. GB_TOKEN requires HTTPS outside loopback"
    let token,source =
        match envToken with
        | Some t when not managing ->
            check (url=select {a with Flags=Map.empty} roots) "GB_HOST differs from requested host"
            Some t,"GB_TOKEN"
        | _ ->
            match saved with
            | Some(_,t) -> Some t,storage
            | None -> None,"anonymous"
    let api = {Root=url; Token=token}
    let who auth = request auth "GET" "/user" null |> required "login"
    match a.Kind,a.Action with
    | "auth","login" ->
        check (roots |> List.forall(fun r -> r=url || (Uri r).Authority<>(Uri url).Authority)) "Log out of the other installation on this host first"
        let t = inputToken a
        check (not (blank t)) "Empty token"
        let login = who {api with Token=Some t}
        check (saved |> Option.forall (fun (user,_) -> user=login)) "Log out before switching users"
        if windows then WindowsCredentials.write url login t
        else
            entries[url] <- json ["login",str login; "token",str t]
            save entries
        printfn "%s %s (%s)" url login storage
    | "auth","logout" ->
        check saved.IsSome "No saved login for this host"
        if windows then WindowsCredentials.delete url
        else
            entries.Remove url |> ignore
            save entries
        printfn "Removed local login for %s" url
        if envToken.IsSome then eprintfn "GB_TOKEN is still set"
    | "auth","status" ->
        if token.IsNone then printfn "%s anonymous" url
        else
            try printfn "%s %s (%s)" url (who api) source
            with FailureCode(code,msg) -> fail code $"{url} ({source}) {msg}"
    | _ -> ()
    api
