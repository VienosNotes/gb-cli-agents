module Cli

open System
open System.IO
open Common

let options = [
    "source","","DIR"; "remote","","NAME"; "push","",""
    "private","",""; "public","",""; "description","d","TEXT"; "add-readme","",""; "clone","",""
    "repo","R","OWNER/REPO"; "title","t","TITLE"; "body","b","TEXT"; "body-file","F","FILE|-"
    "limit","L","COUNT"; "state","s","open|closed|all"; "json","","FIELDS"
    "comment","c","TEXT"; "label","l","LABEL"; "assignee","a","LOGIN"; "milestone","m","TITLE"
    "base","B","BRANCH"; "head","H","BRANCH"; "comments","",""; "name-only","",""
    "due-on","","YYYY-MM-DD"; "target","","COMMIT_SHA"; "add-label","","LABEL"; "remove-label","","LABEL"
    "hostname","","HOST"; "url","","URL"; "with-token","",""; "allow-http","",""; "message","m","MESSAGE"; "help","h",""
]

let commands = [
    "repo","list","[OWNER]","limit json"
    "repo","view","[OWNER/REPO]","json"
    "repo","create","[OWNER/]NAME","private public description add-readme clone source remote push"
    "repo","clone","OWNER/REPO [DIRECTORY]",""
    "auth","login","","hostname url with-token allow-http"
    "auth","status","","hostname"
    "auth","logout","","hostname"
    "issue","list","","limit state label assignee milestone json"
    "issue","view","N","comments json"
    "issue","create","","title body body-file assignee label milestone"
    "issue","comment","N","body body-file"
    "issue","edit","N","add-label remove-label"
    "issue","close","N","comment"
    "issue","reopen","N","comment"
    "pr","list","","limit state json"
    "pr","view","N","comments json"
    "pr","create","","title base head body body-file"
    "pr","edit","N","title base body body-file"
    "pr","comment","N","body body-file"
    "pr","close","N",""
    "pr","reopen","N",""
    "pr","diff","N","name-only"
    "label","list","","limit json"
    "milestone","list","","limit state json"
    "milestone","view","N","json"
    "milestone","create","","title body body-file due-on"
    "milestone","edit","N","title body body-file due-on"
    "milestone","close","N",""
    "milestone","reopen","N",""
    "tag","list","","limit json"
    "tag","view","NAME","json"
    "tag","create","NAME","target"
    "wiki","list","","limit json"
    "wiki","view","PAGE","json"
    "wiki","put","PAGE","body body-file message"
]

let fields kind action =
    let common = "number title state url body author assignees labels createdAt updatedAt"
    let comments = if action="view" then " comments" else ""
    match kind with
    | "repo" -> "name nameWithOwner description isPrivate defaultBranchRef url cloneUrl"
    | "issue" -> common + " milestone" + comments
    | "pr" -> common + " baseRefName headRefName baseRefOid headRefOid merged" + comments
    | "milestone" -> "number title state url description dueOn openIssues closedIssues"
    | "tag" -> "name sha"
    | "wiki" -> if action="list" then "name" else "name body"
    | _ -> "name color description"

let positive (s:string) =
    match Int32.TryParse s with
    | true,n when n>0 -> n
    | _ -> usage "Expected a positive integer"

type Args = {
    Kind:string; Action:string; Id:string; Flags:Map<string,string>
    Fields:string list; Limit:int; Body:string option; Directory:string option
} with
    member a.Has key = a.Flags.ContainsKey key
    member a.Opt key = a.Flags.TryFind key
    member a.Need key = a.Opt key |> Option.defaultWith (fun () -> usage $"Missing --{key}")
    member a.Text = a.Body |> Option.filter (blank >> not) |> Option.defaultWith (fun () -> usage "Provide non-empty -b TEXT or -F FILE|-")

let private acceptsRepo kind = kind<>"auth" && kind<>"repo"

let help kind action =
    if kind="" then
        printfn "gb [-R OWNER/REPO] <auth|repo|issue|pr|label|milestone|tag|wiki> <command> [options]\n  -v, --version  Show version and commit hash\nExample: gb issue list -L 5 --json number,title\nUse gb <group> --help"
    else
        let matches = commands |> List.filter(fun (k,a,_,_) -> k=kind && (action="" || a=action))
        check (not matches.IsEmpty) "Unknown command"
        for k,a,id,opts in matches do
            printfn "gb %s %s %s" k a id
            if k="auth" && a="login" then
                printfn "  With no host or GB_HOST, confirm a URL from origin or enter it interactively."
                printfn "  With --with-token, specify --url, --hostname or GB_HOST."
            let names = opts.Split ' '
            for key,short,arg in options do
                if Array.contains key names || (key="repo" && acceptsRepo k) then
                    let alias = if short="" then "" else "-" + short + ", "
                    printfn "  %s--%s %s" alias key arg
                    if key="json" then printfn "    comma-separated: %s" (fields k a)
                    if key="allow-http" then printfn "    Allow this HTTP URL. The token will be sent unencrypted."
                    if key="private" then printfn "    Create a private repository (default)."
                    if key="clone" then printfn "    Clone into NAME after creation using Git credentials."
                    if key="source" then printfn "    Add a remote to an existing Git worktree root instead of cloning."
                    if key="remote" then printfn "    Remote name for --source (default: origin)."
                    if key="push" then printfn "    Push the current committed branch from --source."
            let example =
                match k,a with
                | "auth","login" -> " --hostname git.example.jp"
                | "repo","create" -> " my-app --private --add-readme --clone"
                | "repo","clone" -> " team/app ./local-app"
                | "repo","list" -> " team -L 30 --json name,url"
                | "repo","view" -> " team/app --json defaultBranchRef,isPrivate"
                | "pr","create" -> " -B main -H fix -t Fix"
                | "tag","create" -> " v1 --target <full-sha>"
                | _,"create" -> " -t v1"
                | "issue","edit" -> " 1 --add-label bug"
                | "issue",("close"|"reopen") -> " 1 -c reason"
                | _,"edit" -> " 1 -t updated"
                | _,"comment" -> " 1 -F -"
                | _,"put" -> " Home -F Home.md -m Update"
                | _,"list" -> " -L 5"
                | _ when id="PAGE" -> " Home"
                | _ when id="NAME" -> " v1"
                | _ when id="N" -> " 1"
                | _ -> ""
            printfn "  Example: gb %s %s%s" k a example
            if k="repo" && a="create" then printfn "  Example: gb repo create my-app --source=. --remote=origin --push"

let parse argv =
    let rec collect pos (flags:Map<string,string>) = function
        | [] -> List.rev pos, flags
        | (s:string)::rest when s.StartsWith "-" ->
            let parts = s.Split('=',2)
            let parsedKey,_,arg =
                options |> List.tryFind(fun (k,short,_) -> parts[0]="--"+k || (short<>"" && parts[0]="-"+short))
                |> Option.defaultWith(fun () -> usage "Unknown option; see --help")
            let key = if parts[0]="-m" && List.contains "wiki" pos then "message" else parsedKey
            check (not (flags.ContainsKey key)) $"Duplicate --{key}"
            let v,tail =
                match arg,parts.Length,rest with
                | "",1,_ -> "",rest
                | "",_,_ -> usage $"--{key} takes no argument"
                | _,2,_ -> parts[1],rest
                | _,_,v::more when v="-" || not (v.StartsWith "-") -> v,more
                | _ -> usage $"Missing value for --{key}; use --{key}=VALUE for leading hyphens"
            if arg<>"" && key<>"body" then check (not (blank v)) $"Empty --{key}"
            collect pos (flags.Add(key,v)) tail
        | s::rest -> collect (s::pos) flags rest
    let pos,flags = collect [] Map.empty argv
    let at i = List.tryItem i pos |> Option.defaultValue ""
    let kind,action = at 0,at 1
    let has = flags.ContainsKey
    if has "help" || pos.Length<2 then
        help kind action
        if pos.Length=1 && not (has "help") then usage "Missing command"
        None
    else
        let _,_,id,opts =
            commands |> List.tryFind(fun (k,a,_,_) -> k=kind && a=action)
            |> Option.defaultWith(fun () -> usage "Unknown command; see gb --help")
        for key in flags.Keys do
            check ((key="repo" && acceptsRepo kind) || Array.contains key (opts.Split ' ')) $"Unexpected --{key}"
        let clone = kind="repo" && action="clone"
        let optional = kind="repo" && (action="view" || action="list")
        check (pos.Length = (if id="" then 2 else 3) || (clone && pos.Length=4) || (optional && pos.Length=2)) $"Usage: gb {kind} {action} {id} [options]"
        if optional && pos.Length=3 then check (not (blank (at 2))) "Empty repository or owner"
        if has "remote" || has "push" then check (has "source") "--remote and --push require --source"
        if has "source" then check (not (has "clone" || has "add-readme")) "Cannot combine --source with --clone or --add-readme"
        check (not (has "private" && has "public")) "Choose --private or --public"
        let ident = if id="N" then string (positive (at 2)) else at 2
        if has "state" then check (List.contains flags["state"] ["open";"closed";"all"]) "Expected open, closed or all"
        let selected =
            if not (has "json") then [] else
            let valid = (fields kind action).Split ' '
            flags["json"].Split(',',StringSplitOptions.TrimEntries) |> Array.distinct |> Array.toList
            |> List.map(fun key -> check (Array.contains key valid) "Invalid JSON field; see --help"; key)
        check (not (has "body" && has "body-file")) "Use either -b or -F"
        let body =
            match flags.TryFind "body-file" with
            | Some "-" -> Some(Console.In.ReadToEnd())
            | Some path -> Some(File.ReadAllText path)
            | None -> flags.TryFind "body"
        Some { Kind=kind; Action=action; Id=ident; Flags=flags; Body=body; Fields=selected
               Directory=List.tryItem 3 pos
               Limit=flags.TryFind "limit" |> Option.map positive |> Option.defaultValue 10 }
