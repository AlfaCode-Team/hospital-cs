# Contributing

Thank you for looking. This is a hospital system: a change that is merely
plausible is not good enough here, so a little of what follows is unusual.

## Before anything: never commit real data

`.gitignore` already excludes `*.sqlite`, `.env` and `var/`. Check `git status`
before every commit anyway. A node database is a branch's patient records, and
git history is forever.

Use invented data with the same shape. The tests do, and
`tests/Hospital.Tests/Fixture.cs` is where to get it.

## Getting it building

You need the **.NET 10 SDK** and nothing else — no database to install, no
services to start. The node provisions its own SQLite file on first run.

```bash
dotnet restore Hospital.slnx
dotnet build Hospital.slnx -c Release
dotnet run --project tests/Hospital.Tests -c Release --no-build
```

**The tests are a console harness, not a test adapter.** `dotnet test` will not
run them; `dotnet run` is the command, and it exits non-zero on failure.

The kernel and nine of its plugins arrive as NuGet packages. If you are also
changing the kernel, build its local feed and add it as a source — and **map
it**, because package source mapping is on. A source that is merely *added* is
not considered for these ids, and the symptom is `NU1101` naming a package that
is sitting in the feed. `NuGet.config` explains it at length.

## What a change has to clear

```
dotnet build Hospital.slnx -c Release     0 warnings, 0 errors
dotnet run --project tests/Hospital.Tests -c Release
```

`TreatWarningsAsErrors` is on and stays on. The warnings that matter here are
the nullable ones, and they are not style: a CS8602 on a patient row is the
node rendering "null" in a name.

If you touched the console, **start the node** before you say it works:

```bash
./src/Hospital.Node/bin/Release/net10.0/Hospital.Node
```

Three faults in this repository's history were invisible to a green suite and
only a started node found them — a module manifest that was never embedded, two
modules owning the same type, and a `JsonElement` that cannot be bound to
SQLite. A green suite says nothing about the boot pipeline.

If you touched the Windows installer, note that CI is the first machine that
can compile it: WiX refuses to produce an MSI anywhere but Windows. It compiles
the sources on macOS and Linux, which is still worth doing — see
`installer/windows/README.md`.

## House style

**Comments say why, not what.** The code says what it does. A comment earns its
place by recording the decision, the measurement or the failure behind it — the
thing the next person would otherwise have to rediscover. Look at
`src/Hospital.Node/EnvFile.cs` for the register.

**Open the definition before you call it.** Not a call site elsewhere — the
definition. A signature, a default, a trait method: read it. This is the
measured failure mode of the wider codebase.

**Say what you did not verify.** "It compiles" is not evidence that it works,
and nobody is upset by a PR that says which parts are unproven. One that
quietly implies they were tested is a different matter.

**Money is integer cents. Records are voided, never deleted.** The schema is
the cloud's, verbatim; it is not ours to simplify.

## Commits and pull requests

Write the commit message for somebody reading it in two years with the code in
front of them and no memory of the discussion. Explain the problem before the
solution. Subjects are lower case after a `type:` prefix.

**That prefix is not decoration — it picks the version number.** Every push to
`main` is read by `.github/workflows/autorelease.yml`, which works out the next
version from the commits since the last release and publishes it:

| Your subject | What it does to the version |
|---|---|
| `feat!: …`, or `BREAKING CHANGE:` in the body | major — `1.4.2` becomes `2.0.0` |
| `feat: …` | minor — `1.4.2` becomes `1.5.0` |
| `fix: …`, `perf: …` | patch — `1.4.2` becomes `1.4.3` |
| `docs:`, `ci:`, `chore:`, `test:`, `refactor:`, `style:` | nothing is released |

So a pull request that changes what a user sees should say `feat:` or `fix:`,
and one that does not should say neither. Mislabelling a change is how a branch
ends up running a version that is not the version it reports.

A pull request should say what it changes, how you checked it, and what you did
not check. The template asks for exactly that.

Small, focused pull requests get reviewed. A branch that renames things *and*
fixes a bug makes both harder to judge.

## Where things are

| Project | Owns |
|---|---|
| `Hospital.Data` | SQLite, the schema, the unit of work, document numbers, the permission matrix |
| `Hospital.Sync` | The sync domain and the cloud gateway |
| `Hospital.Access` | Sign-in, which always goes to the cloud |
| `Hospital.Clinical` | Patients, visits, queues |
| `Hospital.Screens` | Every console screen, driven by declarations |
| `Hospital.Node` | The host: kernel composition, the local HTTP API, the console UI |

`brand/`, `installer/` and `packaging/` each have their own README.

**This node administers nothing.** There is no action here to create a user,
change a password, assign a role or manage a branch — each is the cloud's, and
each is absent on purpose rather than pending. A test reads the module
manifests and fails if one appears. Please do not add one.

## Reporting a bug

Open an issue with the template. If it is a **security** issue, do not — read
[SECURITY.md](SECURITY.md) first.
