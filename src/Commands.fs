module Commands

open System
open System.IO
open System.Globalization
open System.Text.Json.Nodes
open System.Text.RegularExpressions
open Common
open Cli

let private project (node:JsonNode) key =
    match key with
    | "state" -> str ((get key node).ToUpperInvariant())
    | "url" -> field "html_url" node
    | "nameWithOwner" -> field "full_name" node
    | "isPrivate" -> field "private" node
    | "defaultBranchRef" -> field "default_branch" node
    | "cloneUrl" -> field "clone_url" node
    | "author" -> field "user" node |> field "login"
    | "assignees" | "labels" ->
        let sub = if key="labels" then "name" else "login"
        match field key node with
        | null -> array []
        | xs -> items xs |> List.map(get sub >> str) |> array
    | "milestone" -> field key node |> field "title"
    | "baseRefName" -> field "base" node |> field "ref"
    | "headRefName" -> field "head" node |> field "ref"
    | "baseRefOid" -> field "base" node |> field "sha"
    | "headRefOid" -> field "head" node |> field "sha"
    | "createdAt" -> field "created_at" node
    | "updatedAt" -> field "updated_at" node
    | "dueOn" -> field "due_on" node
    | "openIssues" -> field "open_issues" node
    | "closedIssues" -> field "closed_issues" node
    | _ -> field key node

let private display (a:Args) rows =
    let listing = a.Action="list"
    if not a.Fields.IsEmpty then
        let selected = rows |> List.map(fun row -> a.Fields |> List.map(fun k -> k,project row k) |> json)
        let result = if listing then array selected else List.head selected
        let options = System.Text.Json.JsonSerializerOptions(Encoder=Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping)
        printfn "%s" (result.ToJsonString options)
    else
        for row in rows do
            let text key = project row key |> value
            let line keys =
                keys |> List.map (fun k -> Regex.Replace(text k,@"[\r\n\t]+"," "))
                |> List.filter (blank >> not) |> String.concat "\t" |> printfn "%s"
            match a.Kind with
            | "repo" ->
                let visibility =
                    match text "isPrivate" with
                    | "true" -> "private"
                    | "false" -> "public"
                    | _ -> "unknown"
                printf "%s\t" visibility
                line ["nameWithOwner";"defaultBranchRef";"description"]
                if not listing then
                    line ["url"]
                    line ["cloneUrl"]
            | "tag" -> line ["name";"sha"]
            | "label" -> line ["name";"color"]
            | "wiki" when listing -> line ["name"]
            | "wiki" -> printf "%s" (text "body")
            | _ ->
                line ["number";"state";"title";"dueOn"]
                if not listing then
                    if a.Kind="pr" then printfn "%s <- %s" (text "baseRefName") (text "headRefName")
                    if a.Kind="issue" || a.Kind="pr" then line ["author";"assignees";"labels";"milestone"]
                    line ["url"]
                    printfn "%s" (text (if a.Kind="milestone" then "description" else "body"))
                    if a.Has "comments" then
                        for c in items row["comments"] do printfn "\n%s\n%s" (get "author" c) (get "body" c)

let private sha (s:string) =
    check (Regex.IsMatch(s,@"\A[0-9a-fA-F]{40}\z")) "Expected full 40-digit commit SHA"
    s

let private diff (a:Args) row =
    let commit key = project row key |> value |> sha
    let range = commit "baseRefOid" + "..." + commit "headRefOid"
    let code,output = git ["diff";"--no-ext-diff";"--no-textconv"; (if a.Has "name-only" then "--name-only" else "--patch"); range;"--"]
    if code<>0 then fail 1 "PR history unavailable; fetch both branches in the target clone"
    printf "%s" output

let private tagRow row =
    let name = required "ref" row
    if not (name.StartsWith "refs/tags/") then fail 1 "Unexpected tag reference"
    json ["name",str name[10..];"sha",str (field "object" row |> required "sha")]

let private tag (a:Args) call =
    let refPath = "/git/ref/tags"
    if a.Action<>"list" then
        check (not (blank a.Id || a.Id.StartsWith "-") &&
               fst (git ["check-ref-format";"refs/tags/"+a.Id])=0) "Invalid tag name"
    match a.Action with
    | "list" -> call "GET" refPath null |> items |> List.truncate a.Limit |> List.map tagRow |> display a
    | "view" ->
        let name = a.Id.Split '/' |> Array.map escape |> String.concat "/"
        display a [tagRow (call "GET" (refPath+"/"+name) null)]
    | _ ->
        let target = a.Need "target" |> sha
        let payload = json ["ref",str ("refs/tags/"+a.Id); "sha",str target]
        call "POST" "/git/refs" payload |> tagRow |> List.singleton |> display a

let private milestone (a:Args) call =
    let path = "/milestones"
    let detail = path+"/"+a.Id
    match a.Action with
    | "list" ->
        let state = defaultArg (a.Opt "state") "open"
        call "GET" (path+"?state="+state) null |> items |> List.truncate a.Limit |> display a
    | "view" -> display a [call "GET" detail null]
    | action ->
        let create = action="create"
        if action="edit" then check (a.Has "title" || a.Has "due-on" || a.Body.IsSome) "Provide a change to make"
        let old = if create then null else call "GET" detail null
        let title =
            if create then a.Need "title"
            else defaultArg (a.Opt "title") (get "title" old)
        check (Regex.IsMatch(title,@"\A[A-Za-z0-9+_.-]{1,100}\z")) "Invalid GitBucket milestone title"
        let state =
            match action with
            | "create" | "reopen" -> "open"
            | "close" -> "closed"
            | _ -> required "state" old
        let due =
            match a.Opt "due-on" with
            | None -> field "due_on" old
            | Some value ->
                match DateOnly.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None) with
                | true,_ -> str (value+"T00:00:00Z")
                | _ -> usage "Expected --due-on YYYY-MM-DD"
        let body = defaultArg a.Body (get "description" old)
        let payload = json ["title",str title; "description",str body; "state",str state; "due_on",due]
        let result = if create then call "POST" path payload else call "PATCH" detail payload
        printfn "%s" (required "html_url" result)

let private pages (a:Args) fetch path =
    let query =
        [ "state",defaultArg (a.Opt "state") "open"
          for flag,key in ["label","labels";"assignee","assigned";"milestone","milestone"] do
              match a.Opt flag with
              | Some v -> key,v
              | None -> () ]
        |> List.map(fun (k,v) -> k+"="+escape v) |> String.concat "&"
    let seen = Collections.Generic.HashSet<string>()
    let rec loop page remaining =
        let rows = fetch $"{path}?{query}&page={page}" |> items
        let fresh = rows |> List.filter(fun row -> seen.Add(required "number" row)) |> List.truncate remaining
        if fresh.IsEmpty || fresh.Length=remaining then fresh
        else fresh @ loop (page+1) (remaining-fresh.Length)
    loop 1 a.Limit

// Some GitBucket versions return the created PR as a JSON-encoded string.
let private createdPrUrl (response:JsonNode) =
    let invalid () = fail 1 "Cannot confirm PR creation; check GitBucket before retrying"
    let row =
        match response with
        | :? JsonValue as v when v.GetValueKind()=System.Text.Json.JsonValueKind.String ->
            try JsonNode.Parse(v.GetValue<string>())
            with :? System.Text.Json.JsonException -> invalid()
        | other -> other
    match row with
    | :? JsonObject as o ->
        match o["html_url"] with
        | :? JsonValue as v when v.GetValueKind()=System.Text.Json.JsonValueKind.String && not (blank (value v)) -> value v
        | _ -> invalid()
    | _ -> invalid()

let private work (a:Args) call =
    let issue = a.Kind="issue"
    let path = if issue then "/issues" else "/pulls"
    let detail = path+"/"+a.Id
    let comments = "/issues/"+a.Id+"/comments"
    let fetch p = call "GET" p null
    let showUrl row = printfn "%s" (required "html_url" row)
    let ensureLabel name =
        let labels = fetch "/labels" |> items
        check (labels |> List.exists(fun l -> get "name" l=name)) "Unknown label"
    let state = if a.Action="close" then "closed" else "open"
    match a.Action with
    | "list" -> pages a fetch path |> display a
    | "view" ->
        let row = fetch detail
        if a.Has "comments" || List.contains "comments" a.Fields then
            row["comments"] <- fetch comments |> items |> List.map(fun c ->
                json ["author",project c "author";"body",field "body" c;"url",project c "url"]) |> array
        display a [row]
    | "diff" -> diff a (fetch detail)
    | "create" ->
        let payload = json ["title",str (a.Need "title"); "body",str (defaultArg a.Body "")]
        if issue then
            let labels = a.Opt "label" |> Option.toList
            labels |> List.iter ensureLabel
            payload["labels"] <- labels |> List.map str |> array
            payload["assignees"] <- a.Opt "assignee" |> Option.toList |> List.map str |> array
            match a.Opt "milestone" with
            | None -> ()
            | Some title ->
                match fetch "/milestones?state=all" |> items |> List.filter(fun m -> get "title" m=title) with
                | [m] -> payload["milestone"] <- JsonValue.Create(positive (required "number" m))
                | _ -> usage "No unique matching milestone"
        else
            let head = a.Need "head"
            check (not (head.Contains ':')) "Use a branch in the same repository"
            payload["base"] <- str (a.Need "base")
            payload["head"] <- str head
        let created = call "POST" path payload
        if issue then showUrl created
        else printfn "%s" (createdPrUrl created)
    | "comment" -> call "POST" comments (json ["body",str a.Text]) |> showUrl
    | "edit" when issue ->
        let labels = detail+"/labels"
        match a.Opt "add-label",a.Opt "remove-label" with
        | Some name,None ->
            ensureLabel name
            call "POST" labels (json [("labels",array [str name])]) |> ignore
            let current =
                try fetch labels |> items
                with FailureCode(code,_) -> fail code "Label submitted; could not verify issue labels"
            if not (current |> List.exists(fun l -> get "name" l=name)) then
                fail 1 $"Label not present on issue #{a.Id} after update"
        | None,Some name ->
            check (name<>"." && name<>"..") "Invalid label"
            call "DELETE" (labels+"/"+escape name) null |> ignore
        | _ -> usage "Specify exactly one of --add-label or --remove-label"
        printfn "Updated issue #%s" a.Id
    | _ when issue ->
        let reason = a.Need "comment"
        call "POST" (comments+"?action="+a.Action) (json ["body",str reason]) |> ignore
        let row =
            try fetch detail
            with FailureCode(code,_) -> fail code "Comment posted; could not verify issue state"
        if get "state" row<>state then fail 1 "Comment posted but issue state did not change"
        showUrl row
    | _ ->
        let payload = JsonObject()
        if a.Action="edit" then
            for k in ["title";"base"] do a.Opt k |> Option.iter(fun v -> payload[k] <- str v)
            a.Body |> Option.iter(fun v -> payload["body"] <- str v)
            check (payload.Count>0) "Provide a change to make"
        else
            if a.Action="reopen" && get "merged" (fetch detail)="true" then usage "Cannot reopen a merged PR"
            payload["state"] <- str state
        call "PATCH" detail payload |> showUrl

let private deleteWikiClone (temp:DirectoryInfo) =
    if OperatingSystem.IsWindows() then
        // Git marks both packed and loose objects read-only. Never follow links
        // from the checkout when changing attributes.
        let options = EnumerationOptions(RecurseSubdirectories=true, IgnoreInaccessible=false,
                                         AttributesToSkip=FileAttributes.ReparsePoint)
        for file in temp.EnumerateFiles("*",options) do
            if file.IsReadOnly then file.IsReadOnly <- false
    temp.Delete(true)

let private wiki (a:Args) api repo =
    let page = a.Id
    let put = a.Action="put"
    if a.Action<>"list" then
        check (not (blank page || page="." || page=".." || page.StartsWith "-" ||
                    Regex.IsMatch(page,@"[/\\:\x00-\x1f]"))) "Invalid Wiki page name"
    if put then
        a.Need "message" |> ignore
        a.Text |> ignore
    let temp = Directory.CreateTempSubdirectory("gb-wiki-")
    let run args =
        let code,result = gitAt temp.FullName args
        if code<>0 then fail 1 $"Wiki git {List.head args} failed; check access, Git identity and concurrent updates"
        result
    try
        let url = api.Root + "/git/" + repo + ".wiki.git"
        run ["clone";"--quiet";"--depth=1";"--";url;"."] |> ignore
        if a.Action="list" then
            Directory.GetFiles(temp.FullName,"*.md") |> Array.map Path.GetFileNameWithoutExtension
            |> Array.sort |> Array.truncate a.Limit |> Array.toList
            |> List.map(fun n -> json ["name",str n]) |> display a
        else
            let name = page+".md"
            let file = Path.Combine(temp.FullName,name)
            check (isNull (FileInfo file).LinkTarget) "Wiki page is a symbolic link"
            if put then
                File.WriteAllText(file,a.Text)
                run ["add";"--";name] |> ignore
                if not (blank (run ["status";"--porcelain";"--";name])) then
                    run ["commit";"-m";a.Need "message";"--";name] |> ignore
                    run ["push";"origin";"HEAD"] |> ignore
                printfn "%s" page
            else display a [json ["name",str page;"body",str (File.ReadAllText file)]]
    finally
        deleteWikiClone temp

let private validRepoPart (part:string) =
    Regex.IsMatch(part,@"\A[A-Za-z0-9+_.-]+\z") && part<>"." && part<>".." &&
    not (part.EndsWith(".git",StringComparison.OrdinalIgnoreCase))

// Validate the local repository before creating anything on the server.
let private prepareSource (a:Args) (source:string) =
    let dir = Path.GetFullPath source
    let remote = defaultArg (a.Opt "remote") "origin"
    check (Directory.Exists dir) "Source directory does not exist"
    let run = gitAt dir
    let code,prefix = run ["rev-parse";"--show-prefix"]
    check (code=0 && prefix.TrimEnd('\r','\n')="" &&
           (run ["rev-parse";"--is-inside-work-tree"] |> snd).Trim()="true")
          "--source must be the root of an existing Git worktree"
    check (Regex.IsMatch(remote,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z") &&
           fst (run ["check-ref-format";"refs/remotes/"+remote+"/HEAD"])=0) "Invalid remote name"
    let code,remotes = run ["remote"]
    check (code=0 && not (remotes.Split('\n','\r') |> Array.contains remote)) $"Cannot add remote {remote}; check existing remotes"
    let branch =
        if not (a.Has "push") then None else
        let code,head = run ["symbolic-ref";"--quiet";"HEAD"]
        check (code=0 && head.StartsWith("refs/heads/") &&
               fst (run ["rev-parse";"--verify";"HEAD^{commit}"])=0)
              "--push requires a checked-out branch with a commit"
        Some(head.TrimEnd('\r','\n'))
    fun url ->
        if fst (run ["remote";"add";remote;url])<>0 then
            fail 1 $"Repository created, but adding remote {remote} failed; check git remote -v"
        match branch with
        | None -> ()
        | Some refName ->
            if fst (run ["push";"--no-follow-tags";"--recurse-submodules=no";remote;refName+":"+refName])<>0 then
                fail 1 $"Repository created and remote {remote} added, but push failed; check Git credentials and retry git push {remote} HEAD"

let private createOrClone (a:Args) api =
    let owner,name =
        match a.Id.Split('/') with
        | [|name|] when a.Action="create" && validRepoPart name -> None,name
        | [|owner;name|] when validRepoPart owner && validRepoPart name -> Some owner,name
        | _ -> usage "Expected [OWNER/]NAME for create or OWNER/REPO for clone"
    let destination = defaultArg a.Directory name
    if a.Action="create" then
        check (name.Length<=100 && not (name.StartsWith "_" || name.StartsWith "-" ||
               name.EndsWith(".wiki",StringComparison.OrdinalIgnoreCase))) "Invalid GitBucket repository name"
    let gitUrl fullName = api.Root + "/git/" + fullName + ".git"
    let clone fullName =
        let url = gitUrl fullName
        let code,_ = gitAt Environment.CurrentDirectory ["clone";"--";url;destination]
        if code<>0 then
            let prefix = if a.Action="create" then "Repository created, but clone failed" else "Clone failed"
            fail 1 $"{prefix}; check Git credentials and destination: {destination}"
        printfn "%s" (Path.GetFullPath destination)
    if a.Action="clone" || a.Has "clone" then
        check (not (blank destination)) "Empty clone destination"
        check (not (File.Exists destination || (Directory.Exists destination &&
               not (Directory.EnumerateFileSystemEntries(destination) |> Seq.isEmpty)))) "Clone destination must be new or empty"
    if a.Action="clone" then clone a.Id
    else
        if api.Token.IsNone then fail 4 "Run gb auth login before creating a repository"
        let attach = a.Opt "source" |> Option.map (prepareSource a)
        let login = request api "GET" "/user" null |> required "login"
        let account = defaultArg owner login
        check (validRepoPart account) "Invalid repository owner"
        let path = if account=login then "/user/repos" else $"/orgs/{escape account}/repos"
        let payload = json [
            "name",str name
            "description",str (defaultArg (a.Opt "description") "")
            "private",JsonValue.Create(not (a.Has "public"))
            "auto_init",JsonValue.Create(a.Has "add-readme") ]
        let created = request api "POST" path payload
        let fullName = account + "/" + name
        if get "full_name" created<>fullName || blank (get "html_url" created) then
            fail 1 "Cannot confirm repository creation; check the name and GitBucket before retrying"
        printfn "%s" (get "html_url" created)
        if a.Has "clone" then clone fullName
        attach |> Option.iter (fun add -> add (gitUrl fullName))

let private repository (a:Args) api =
    match a.Action with
    | "list" ->
        let owner =
            if a.Id="" then
                if api.Token.IsNone then fail 4 "Run gb auth login or specify gb repo list OWNER"
                // Some servers return 404 for GET /user/repos even when the named route works.
                request api "GET" "/user" null |> required "login"
            else a.Id
        check (validRepoPart owner) "Expected an owner name"
        request api "GET" $"/users/{escape owner}/repos" null
        |> items |> List.truncate a.Limit |> display a
    | "view" ->
        let repo = if a.Id="" then Auth.repo a api else Auth.repoPath a.Id
        display a [request api "GET" ("/repos/"+repo) null]
    | _ -> createOrClone a api

let run (a:Args) api =
    if a.Kind="repo" then repository a api else
    let repo = Auth.repo a api
    let call verb path body = request api verb ("/repos/"+repo+path) body
    match a.Kind with
    | "label" -> call "GET" "/labels" null |> items |> List.truncate a.Limit |> display a
    | "tag" -> tag a call
    | "milestone" -> milestone a call
    | "wiki" -> wiki a api repo
    | _ -> work a call
