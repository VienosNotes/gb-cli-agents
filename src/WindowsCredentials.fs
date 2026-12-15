module WindowsCredentials

open System
open System.Runtime.InteropServices
open System.Security.Cryptography
open Common

// CREDENTIALW. Keep the blob unmanaged until a single installation is selected.
[<Struct; StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)>]
type private Credential =
    val mutable Flags: int
    val mutable Type: int
    val mutable TargetName: string
    val mutable Comment: string
    val mutable LastWritten: ComTypes.FILETIME
    val mutable BlobSize: int
    val mutable Blob: nativeint
    val mutable Persist: int
    val mutable AttributeCount: int
    val mutable Attributes: nativeint
    val mutable TargetAlias: string
    val mutable UserName: string

[<DllImport("advapi32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)>]
extern bool private CredEnumerateW(string filter, int flags, int& count, nativeint& results)
[<DllImport("advapi32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)>]
extern bool private CredReadW(string target, int kind, int flags, nativeint& result)
[<DllImport("advapi32.dll", ExactSpelling=true, SetLastError=true)>]
extern bool private CredWriteW(Credential& credential, int flags)
[<DllImport("advapi32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)>]
extern bool private CredDeleteW(string target, int kind, int flags)
[<DllImport("advapi32.dll", ExactSpelling=true)>]
extern void private CredFree(nativeint buffer)

let private generic = 1
let private localMachine = 2
let private notFound = 1168
let private prefix = "gb:gitbucket:"

// Target names are case-insensitive, but installation paths are not.
let private target (url:string) =
    prefix + Convert.ToHexString(SHA256.HashData(Text.Encoding.UTF8.GetBytes url))

let private error action code =
    if code=1312 then
        fail 1 "Windows Credential Manager unavailable (Win32 1312). Run gb in the Windows logon session used for gb auth login"
    fail 1 $"Windows Credential Manager: {action} failed (Win32 {code})"

let private metadata ptr =
    let c = Marshal.PtrToStructure<Credential> ptr
    check (c.Type=generic && not (blank c.Comment) && c.TargetName=target c.Comment &&
           not (blank c.UserName)) "Invalid gb entry in Windows Credential Manager"
    c

let roots () =
    let mutable count = 0
    let mutable results = 0n
    if CredEnumerateW(prefix+"*",0,&count,&results) then
        try
            [ for i in 0 .. count-1 do
                let c = metadata (Marshal.ReadIntPtr(results,i*IntPtr.Size))
                yield c.Comment ]
        finally CredFree results
    else
        let code = Marshal.GetLastPInvokeError()
        if code=notFound then [] else error "enumeration" code

let read url =
    let mutable ptr = 0n
    if CredReadW(target url,generic,0,&ptr) then
        try
            let c = metadata ptr
            check (c.Comment=url && c.Blob<>0n && c.BlobSize>0 && c.BlobSize%2=0)
                  "Invalid gb credential in Windows Credential Manager"
            let token = Marshal.PtrToStringUni(c.Blob,c.BlobSize/2)
            check (not (blank token)) "Empty token in Windows Credential Manager"
            Some(c.UserName,token)
        finally CredFree ptr
    else
        let code = Marshal.GetLastPInvokeError()
        if code=notFound then None else error "read" code

let write url (login:string) (token:string) =
    check (not (login.Contains '\000' || token.Contains '\000')) "Invalid login or token"
    let mutable c = Credential()
    c.Type <- generic
    c.Persist <- localMachine
    c.TargetName <- target url
    c.Comment <- url
    c.UserName <- login
    c.BlobSize <- Text.Encoding.Unicode.GetByteCount token
    c.Blob <- Marshal.StringToCoTaskMemUni token
    try
        if not (CredWriteW(&c,0)) then error "write" (Marshal.GetLastPInvokeError())
    finally Marshal.ZeroFreeCoTaskMemUnicode c.Blob

let delete url =
    if not (CredDeleteW(target url,generic,0)) then error "delete" (Marshal.GetLastPInvokeError())
