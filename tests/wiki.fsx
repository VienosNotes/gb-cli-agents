// dotnet fsi tests/wiki.fsx [path-to-gb]
// Redirect the Wiki remote to a local bare repository, including Git's pack step.
open System
open System.Diagnostics
open System.IO

let exe =
    match fsi.CommandLineArgs |> Array.tail with
    | [||] ->
        let name = if OperatingSystem.IsWindows() then "gb.exe" else "gb"
        Path.Combine(__SOURCE_DIRECTORY__, "../src/bin/Debug/net10.0", name)
    | [|path|] -> Path.GetFullPath path
    | _ -> failwith "Expected an optional gb path"

let root = Directory.CreateTempSubdirectory("gb-test-")
let remote = Path.Combine(root.FullName,"app.wiki.git")
let host = "http://127.0.0.1:1"
let run program args =
    let psi = ProcessStartInfo(program, WorkingDirectory=root.FullName, UseShellExecute=false,
                               RedirectStandardOutput=true, RedirectStandardError=true)
    for arg in args do psi.ArgumentList.Add arg
    for key in ["GIT_DIR";"GIT_WORK_TREE";"GIT_INDEX_FILE";"GIT_CONFIG_PARAMETERS"] do
        psi.Environment.Remove key |> ignore
    for key in ["TEMP";"TMP";"TMPDIR"] do psi.Environment[key] <- root.FullName
    psi.Environment["GB_HOST"] <- host
    psi.Environment["GB_TOKEN"] <- "dummy"
    psi.Environment["GIT_CONFIG_GLOBAL"] <- Path.Combine(root.FullName,"gitconfig")
    psi.Environment["GIT_CONFIG_NOSYSTEM"] <- "1"
    psi.Environment["GIT_CONFIG_COUNT"] <- "0"
    psi.Environment["GIT_ALLOW_PROTOCOL"] <- "file"
    use child = Process.Start psi
    let errors = child.StandardError.ReadToEndAsync()
    let output = child.StandardOutput.ReadToEnd()
    child.WaitForExit()
    if root.GetDirectories("gb-wiki-*").Length<>0 then failwith "Wiki clone left behind"
    if child.ExitCode<>0 then failwith errors.Result
    output.Trim()

let git args = run "git" args |> ignore
let wiki args expected =
    let result = run exe (["-R";"team/app";"wiki"] @ args)
    if result<>expected then failwith $"Unexpected Wiki output: {result}"

try
    git ["config";"--global";"user.name";"test"]
    git ["config";"--global";"user.email";"test@example.invalid"]
    git ["config";"--global";"url."+Uri(remote).AbsoluteUri+".insteadOf";host+"/git/team/app.wiki.git"]
    git ["init";"-b";"main"]
    File.WriteAllText(Path.Combine(root.FullName,"Home.md"),"before")
    git ["add";"Home.md"]
    git ["commit";"-m";"initial"]
    git ["clone";"--bare";"--no-hardlinks";".";remote]
    wiki ["list"] "Home"
    wiki ["view";"Home"] "before"
    wiki ["put";"Home";"-m";"test";"-b";"after"] "Home"
    wiki ["view";"Home"] "after"
    wiki ["put";"Home";"-m";"unchanged";"-b";"after"] "Home"
    printfn "Wiki clone, push and cleanup passed"
finally
    if OperatingSystem.IsWindows() then
        let options = EnumerationOptions(RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint)
        for file in root.EnumerateFiles("*",options) do
            if file.IsReadOnly then file.IsReadOnly <- false
    root.Delete(true)
