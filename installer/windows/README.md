# The Windows installer

An MSI that leaves a clinic PC with a running service, a configuration only
administrators can read, and a Start-menu link to the console. The person
running it is not a developer and will not come back.

## Building it

**Only on Windows.** WiX compiles the sources anywhere — it is a .NET tool —
but producing an `.msi` needs Windows Installer itself, and on macOS or Linux
`wix` prints *"The WiX Toolset only supports Windows… All behavior after this
point is undefined"* and fails. The release workflow's `windows-latest` leg is
therefore the first machine that ever builds this; treat a red MSI step there
as a real failure, never as a flake.

```powershell
dotnet publish src\Hospital.Node\Hospital.Node.csproj -c Release `
  -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -p:Version=1.2.3 -o .\publish\win-x64

dotnet build installer\windows\HospitalNode.wixproj -c Release `
  -p:Version=1.2.3 -p:PublishFolder="$(Resolve-Path .\publish\win-x64)"
```

The licence page reads `License.rtf`, which is `LICENSE` converted. Regenerate
it when the licence changes — not with `textutil`, whose output carries
`\cocoartf` control words and Helvetica:

```bash
python3 - <<'PY'
import pathlib
text = pathlib.Path("LICENSE").read_text()
esc = lambda s: "".join("\\"+c if c in "\\{}" else c if ord(c)<128 else "\\u%d?"%ord(c) for c in s)
paras = [" ".join(l.strip() for l in p.split("\n") if l.strip())
         for p in text.replace("\r\n","\n").split("\n\n")]
body = "\n".join("\\pard\\sa120\\sl240\\slmult1 " + esc(p) + "\\par" for p in paras if p)
pathlib.Path("installer/windows/License.rtf").write_text(
    "{\\rtf1\\ansi\\ansicpg1252\\deff0\n{\\fonttbl{\\f0\\fswiss\\fcharset0 Segoe UI;}}\n"
    "\\viewkind4\\uc1\\fs18\n" + body + "\n}\n", encoding="ascii")
PY
```

## What it does, in order

1. Licence → install folder → **connect to your hospital** → **pick the
   branch** → branch settings → ready. See *Finding the branch* below.
2. Copies the whole publish folder to `C:\Program Files\HKM Hospital Node`.
   That is more than one file: `PublishSingleFile` does **not** fold
   `e_sqlite3.dll` into the executable.
3. Runs `configure.ps1`, which writes `.env`, creates
   `C:\ProgramData\HKM Hospital\{data,logs}` and locks `.env` to SYSTEM and the
   local administrators.
4. `Hospital.Node.exe install` — the service registers **itself**, from its own
   path. There is no `ServiceInstall` element here; see the note at the top of
   `Package.wxs`.
5. `Hospital.Node.exe start`.

Any failure rolls the whole thing back. An uninstall stops and deregisters the
service **before** the files move, so there is no "in use — reboot to finish".

## Finding the branch

Nobody should type a branch id: it is a UUID, and a transposed character gives
a node that starts, serves and syncs while filing the clinic's patients under a
branch that does not exist. So a first install asks the cloud instead:

1. **Connect to your hospital** — the cloud's address and a hospital
   administrator's username and password. The address may be a bare name
   (`redsea.hms.local`, `redsea.hms.local:8411`): `CloudUrl` tries https and
   then http, and whichever answered is what is stored. Next runs
   `FindBranches`, which signs in at `/api/hms/auth/login`, reads
   `/api/hms/admin/branches`, and signs out at `/api/hms/auth/logout`. The
   password property is `Hidden` and not `Secure`, is emptied once the list has
   been read, and reaches neither `.env` nor the registry.
2. **Which branch is this PC?** — the cloud's list. An administrator sees their
   own branch and the owner sees every branch. Next runs `UseBranch`, which
   copies the picked id and code onto the branch page.
3. **The branch page** as before, filled in, with the sync key still to type:
   the cloud shows that once, when the branch is added or its key is issued,
   and the installer never fetches it (issuing one replaces the old one).

Each failure — unreachable, wrong password, a password that must be changed
first, the platform's own address, an account that may not list branches — is
a sentence in `BranchLookupFailedDlg`, and the page stays up to be corrected.
**Type it in** skips straight to the branch page for an install with no network
yet; an upgrade that already knows its branch goes there directly too.

Two mechanics that are easy to break: the list box reads its rows when its
dialog is *created*, so the list lives on its own page that is opened after
`FindBranches` has written them; and ICE17 fails a list box with no rows in the
package, so the one built-in row is the "None of these" way out, which is
persistent and never deleted. `BranchDirectory` has no `Session` in it, so the
lookup can be driven from PowerShell against a real cloud without an MSI:

```powershell
Add-Type -Path .\CustomActions\bin\Release\net472\WixToolset.Dtf.WindowsInstaller.dll
Add-Type -Path .\CustomActions\bin\Release\net472\NodeCustomActions.dll
[NodeCustomActions.BranchDirectory]::Find('redsea.hms.local:8411', 'owner', '...')
```

## Installing it silently, across twelve branches

```bat
msiexec /i HospitalNode.msi /qn ^
  HMS_BRANCH_ID=9f3c7b21-... ^
  HMS_BRANCH_CODE=KLA ^
  HMS_SYNC_PEER_URL=https://redsea.hkm-hsm.com ^
  HMS_SYNC_KEY=...
```

Every property is declared `Secure="yes"`, without which msiexec discards it
when it hands the install to the elevated service — the install then runs with
every setting empty. `HMS_SYNC_KEY` is additionally `Hidden="yes"`, so a
verbose log records it as `**********`.

## Reconfiguring later, without the MSI

```powershell
cd "C:\Program Files\HKM Hospital Node"
powershell -ExecutionPolicy Bypass -File configure.ps1 `
  -InstallFolder "$PWD" -PeerUrl "https://new.example.org" -SyncKey "..."
Restart-Service hkm-hospital-kla
```

Anything left out keeps what the existing `.env` says. That is also what makes
**upgrades** work: a major upgrade re-runs msiexec with none of the original
properties, and a script that wrote every value it was given would blank a
working branch's identity on every patch.

### What an upgrade remembers, and how

That guard was defeated for the whole of 0.1.0 and 0.2.0, and it is worth
knowing why, because the mechanism is easy to reintroduce. Five settings were
declared as MSI properties **with a default** — `LOCAL`, `https://hkm-hsm.com`,
`8787`, `loopback`, and the ProgramData path. A major upgrade therefore did not
pass nothing; it passed those defaults, and `configure.ps1` cannot tell a
default from an answer. Nothing was ever empty, so nothing was ever kept.

The sharp end was the branch code. `HMS_DB_PATH` is built from its slug, so a
branch installed as `KLA` came back as `LOCAL`, the node opened
`data\local.sqlite` instead of `data\kla.sqlite`, and a clinic's console came up
with no patients in it while `kla.sqlite` sat untouched beside it. Nothing was
destroyed and everything looked lost.

Two things fix it. The defaults moved off the real properties onto `HMS_PREV_*`
twins, each carrying a registry search for what the last install wrote, and a
type-51 action copies a twin into its property **only where that property is
still empty** — so the order is command line, then remembered, then default. And
the twins themselves carry no default, because the memo in the registry is
written by this version onwards: a node installed by 0.1.0 or 0.2.0 has no such
key, and a built-in default would have reset exactly the branches this change
exists to protect. Those carry on `.env`, which never moved.

| Setting | Default in the MSI | Why |
|---|---|---|
| `HMS_BRANCH_ID` | none | names the hospital every row is stamped with |
| `HMS_BRANCH_CODE` | none | feeds the slug `HMS_DB_PATH` is built from |
| `HMS_SYNC_PEER_URL` | none | a default would point a staging branch at production |
| `HMS_DATA_ROOT` | none | `configure.ps1` reconstructs it from `HMS_DB_PATH` |
| `HMS_HTTP_PORT` | `8787` | the Start-menu shortcut's target is formatted at install time |
| `HMS_HTTP_BIND` | `loopback` | inheriting the closed setting costs reachability, never exposure |
| `HMS_SYNC_KEY` | none, and never remembered | a credential does not belong in a registry key every account can read |

The sync key is the one setting the installer deliberately forgets, which is why
its box comes up empty on an upgrade while the others are filled in, and why the
label says so. Leaving it empty keeps the key already in `.env`.

## Decisions worth knowing before you change something

**The upgrade code is permanent.** `9360C34B-…` is the only thing telling
Windows that version 2 is the same product as version 1. Change it and every
clinic gets two entries in Add/Remove Programs, two copies of the files, and
two services fighting over port 8787.

**x64 only.** The arm64 MSI is deliberately not built: WiX's Util extension
carries a different custom-action binary per architecture (`Wix4UtilCA_X64` vs
`Wix4UtilCA_A64`), which would be a second artefact nobody here can test.
Windows on ARM runs the x64 node under emulation, and `win-arm64` ships as a
zip for anyone who would rather not.

**The custom actions are type 34** — a `Directory` plus an `ExeCommand` —
rather than the Util extension's `QuietExec`, for the same architecture reason.
Windows Installer resolves the directory and formats the command line when it
writes the execution script, which is why `[INSTALLFOLDER]` still means
something inside a deferred action.

**The data directory is not owned by the installer.** It is created by
`configure.ps1` and appears in no component, so no uninstall, repair or
rollback can remove a branch's database. Left to itself the node would put that
database in `LocalApplicationData`, which for a service running as LocalSystem
is `C:\Windows\system32\config\systemprofile\AppData\Local` — a real directory
that really works, and the last place anyone would point a backup at.

**WiX is pinned to 6.0.2.** 7.0.1 exists. Nothing here can be tested on the
machine it is written on, so the version that moves is the one whose breaking
changes would be discovered by a clinic. Move it with a test install behind it.

## Not done

**It is not signed.** No Authenticode certificate, so SmartScreen warns on
first run and an administrator sees "Unknown publisher" on the elevation
prompt. The fix is a code-signing certificate, `signtool` on both the exe and
the MSI, and nothing else — WiX's SDK has `WixToolset.Signing.targets` ready
for it. Until then, `SHA256SUMS` on the release page is the only integrity
claim this project can make.

**No test install has been run.** The sources compile; whether the sequence,
the dialog and the rollback behave has to be verified on a real Windows
machine or VM.
