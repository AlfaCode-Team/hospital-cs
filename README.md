<img src="brand/wordmark.png" alt="HKM Hospital — branch node" width="320">

# Hospital branch node (C#)

An **offline-first** hospital branch node on the C# HKM kernel. It holds a full
local copy of **one tenant's** database, answers the clinical API from it with no
network at all, and synchronises with the PHP cloud whenever one is available.

It is a **tenant node and nothing more**: it does the hospital's work and
administers nothing. There is no action here to create a user, change a password,
assign a role, unlock an account, edit a setting or manage a branch — each of
those is the cloud's, and each is absent on purpose rather than pending. A test
reads the module manifests and fails if one appears.

**Signing in always needs the internet.** The password is verified by the cloud,
every time, with no local credential check to fall back on; the branch machine
holds no password hash at all. What survives a dead link is the *session*, not
the sign-in — so a hospital that loses its line keeps working for the rest of the
shift and pays the price only at the next login, which is the one moment where
being online is cheap.

It is the **branch half** of the existing hospital system. The cloud — the PHP
project at `PROJECTS/hospital` plus the `hkm-plugin-hospital` plugin — is
unchanged, and this node is a client of the sync protocol that plugin already
implements. There is nothing to deploy on the cloud side to adopt it.

```
┌──────────────────────── the hospital ─────────────────────────┐
│                                                               │
│   reception ─┐                                                │
│   triage    ─┼──► Hospital.Node ──► SQLite (the whole branch) │
│   pharmacy  ─┘     127.0.0.1:8787        │                    │
│                                          │                    │
└──────────────────┬───────────────────────┼────────────────────┘
                   │ sign-in               │ push / pull
                   │ (always)              │ (when it can)
                   │ HTTPS                 │ HTTPS, X-Branch-Key
          ┌────────▼───────────────────────▼─────────┐
          │              the PHP cloud               │
          │  /api/hms/auth/login   /api/hms/sync/*   │
          └──────────────────────────────────────────┘
```

**The link can be down for a week and the hospital keeps trading.** That is the
only requirement that shaped this project; every decision below follows from it.

---

## Installing a release

Every release ships **self-contained** builds: nothing below needs a .NET
runtime on the machine. Check the download against `SHA256SUMS` on the release
page first — none of it is code-signed, so Windows SmartScreen and macOS
Gatekeeper will both warn, and that checksum is the only integrity claim this
project can currently make.

| Machine | File | What you get |
|---|---|---|
| A clinic PC, Windows 64-bit | `HospitalNode-*-x64.msi` | The service installed, configured and started |
| Windows, no installer wanted | `hospital-node-*-win-x64.zip` | The files; register it yourself with `Hospital.Node.exe install` |
| Windows on ARM | `hospital-node-*-win-arm64.zip` | As above. There is no arm64 MSI — see [installer/windows](installer/windows/README.md) |
| Just the program | `Hospital.Node-*-win-x64.exe` | The node itself, **not an installer**. Double-clicked with no settings it opens the setup screen in a browser |
| Debian or Ubuntu | `hkm-hospital-node_*_amd64.deb` | `/opt`, a systemd unit, a service account, a conffile at `/etc/hkm-hospital-node/.env` |
| Any other Linux | `hospital-node-*-linux-*.tar.gz` | The files and [a unit to copy](packaging/linux/hkm-hospital-node.service) |
| macOS | `hkm-hospital-node-*-osx-arm64.pkg` | `/usr/local`, plus `hospital-node` on the PATH |

**Nothing starts until the branch is named.** A node without `HMS_BRANCH_ID`
refuses to run rather than guess which hospital it belongs to, so the Windows
installer asks for it on its own page, the `.deb` tells you where to put it and
declines to start the service, and the `.pkg` prints the three commands.

### First open: the setup screen

**A node nobody has configured serves a form instead of refusing.** Start it and
it prints what is missing, then opens a setup screen at the address it would
have served the console on — `http://127.0.0.1:8787`. Fill in the cloud's
address (`https://` and the port are optional — `redsea.hms.local` is tried
over https and then http) and this branch's sync key, press **Test the connection**, sign in as an
administrator to **pick the branch from the real list**, check the database
location and the port, and save. The node writes its own `.env` at 0600 and
tells you to restart it.

Everything on that screen can also be loaded from a prepared `.env` — choose the
file or paste it — and whatever you then type wins over the file.

`Hospital.Node setup` opens the same screen at any time, which is how a hospital
that moved its cloud or re-keyed a branch changes those settings without a text
editor.

Three things it deliberately does not do:

- **It never opens the branch database.** A database created here would be
  stamped with a branch id nobody has chosen yet, and every row written into it
  afterwards would belong to a branch that does not exist.
- **It binds loopback whatever `HMS_HTTP_BIND` says.** It accepts a branch key
  and an administrator's password, and it is unauthenticated because it is where
  the first credential comes from.
- **It never shows a secret.** It is told that a sync key *is* set, not what it
  is, so a screenshot of it in a support ticket leaks nothing. An empty key box
  on save leaves whatever key is already on file.

**A service still refuses to start.** Under the Windows service manager and
launchd there is nobody to fill in a form, and a process that stayed up serving
one would report itself as running while the branch did not exist — so there the
exit code and the message are exactly as they were.

### The Windows installer

It signs in to the cloud as a hospital administrator and **lists the branches to
pick from**, so nobody types a branch id; then it asks for the sync key and the
console port. The cloud address can be typed without `https://` and without a
port - `redsea.hms.local` is enough on a hospital's own network. It writes
the settings to `.env` next to the binary and locks that file to SYSTEM and the
local administrators; puts the database and the logs under
`C:\ProgramData\HKM Hospital\` rather than in LocalSystem's profile; registers
the service by having the executable register **itself**; and starts it.

A failure while writing the settings or registering the service rolls the whole
install back, because neither can be retried by hand. A failure to **start** no
longer does: the files, the registration and the settings are all correct by
then, and the reasons a node will not come up yet — a port already taken, a data
root the service account cannot write, a branch id the cloud has not been told
about — are all fixable in a minute by somebody who still has an installed node
to fix. So a node that will not start is an installed node that is stopped, and
`Hospital.Node.exe status` says why.

**The cloud address is the hospital's own**, such as `https://redsea.hkm-hsm.com`
— the address that hospital's staff open in a browser. It is not
`https://hkm-hsm.com`: that is the platform that lists the hospitals, it has no
users behind it, and every sign-in there fails. The node checks `/ping` when the
cloud refuses it and says so in those words.

**The desktop and Start-menu icons open *Hospital console*** (`HospitalConsole.exe`,
from `src/Hospital.Desktop`): a Windows program with its own window around the
console the service serves, instead of a browser tab. It reads the port from the
installer's registry memo, waits on a "starting" page while the service comes
up, and opens one window per signed-in Windows user. It needs the WebView2
runtime, which Windows 10 and 11 already have; without it, it opens the console
in the browser. `HospitalConsole.exe --url http://127.0.0.1:8788/` points it at
another node.

For a roll-out across branches it takes every setting on the command line:

```bat
msiexec /i HospitalNode.msi /qn HMS_BRANCH_ID=... HMS_BRANCH_CODE=KLA ^
        HMS_SYNC_PEER_URL=https://redsea.hkm-hsm.com HMS_SYNC_KEY=...
```

Details, and the decisions behind them, are in
[`installer/windows/README.md`](installer/windows/README.md).

### Building the packages yourself

```bash
dotnet publish src/Hospital.Node/Hospital.Node.csproj -c Release \
  -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./publish/linux-x64

packaging/linux/build-deb.sh ./publish/linux-x64 1.2.3 amd64 ./dist   # Linux
packaging/macos/build-pkg.sh ./publish/osx-arm64 1.2.3 ./dist         # macOS
```

The MSI can only be built on Windows. `.github/workflows/release.yml` does all
six targets from one tag.

---

## Quick start

```bash
cp .env.example .env && chmod 600 .env   # then edit it — see Configuration
#   HMS_BRANCH_ID      the branch UUID from the cloud   (required)
#   HMS_BRANCH_CODE    appears in RS-P-000001
#   HMS_SYNC_PEER_URL  required for anyone to sign in
#   HMS_SYNC_KEY       this branch's sync key

dotnet run --project src/Hospital.Node -- check         # configuration + local store
dotnet run --project src/Hospital.Node -- setup        # or fill it in in a browser
dotnet run --project src/Hospital.Node                  # serve, and sync on a timer
```

Plain `export`s work exactly as before, and beat the file if you set both.

Then sign in. The first sign-in on a fresh node **downloads the whole tenant**
before it returns, so the console comes up with the hospital in it:

```bash
curl -s -X POST http://127.0.0.1:8787/api/hms/auth/login \
     -H 'Content-Type: application/json' \
     -d '{"username":"grace","password":"…","client_name":"reception-1"}'
```

```json
{ "token": "f0a1…",
  "expiresAt": "2026-12-04 23:14:00",
  "user": { "userId": "u-1", "username": "grace", "fullName": "Grace Nankya",
            "branchCode": "RS", "roles": ["nurse", "receptionist"],
            "mustChangePassword": false },
  "settings": { "idleTimeoutMinutes": 15, "currency": "UGX" },
  "branch":   { "id": "…", "code": "RS", "name": "Riverside" },
  "sync":     { "wasFirstSync": true, "pulled": 4182, "pushed": 0,
                "errors": [], "hasMore": false } }
```

Every other route wants that token as `Authorization: Bearer …`, and resolves it
**locally** — so the line can drop the moment after this call and the shift
continues.

`check` prints what the process thinks it was told and exits. Run it first: the
commonest fault in a deployment like this is a variable that was never picked up,
and that is indistinguishable from a code fault until you can see the values.

```
  HKM Hospital node — RS

    branch      RS (11111111-1111-4111-8111-111111111111)
    database    /Users/you/Library/Application Support/hkm-hospital/data/rs.sqlite
    http        http://127.0.0.1:8787
    cloud       not configured — this node will not sync
    sync key    absent
    sync every  300s
    sign-in     IMPOSSIBLE — no cloud configured, so no credential can be verified
    session idles after 15 minutes

    revision    3
    pushed to   0
    pulled to   0
    waiting     3 row(s)
    last ok     never
    last error  none
    stale       no
```

### Commands

| Command | What it does |
|---|---|
| *(none)* / `run` | Serve the API, and sync on a timer. Stops cleanly on Ctrl+C / SIGTERM. |
| `check` | Report the configuration and the sync cursor. **Exits non-zero when stale**, so it works as a health probe. |
| `sync` | Exchange with the cloud once, now, and exit. Non-zero if the exchange failed. |
| `install` / `uninstall` | Register with the service manager — Windows SCM, macOS launchd. |
| `start` / `stop` / `restart` / `status` | Drive the installed service. `status` exits 3 when it exists but is not running. |

On **Linux** the service verbs exit 1 by design — there is no systemd generator
in the kernel's service host. `run` is the supported path there and stops
cleanly on SIGTERM. The unit that invokes it is
[`packaging/linux/hkm-hospital-node.service`](packaging/linux/hkm-hospital-node.service),
and the `.deb` installs it for you.

### Configuration

Everything is read from the environment, once, at start — and a `.env` file
beside the node is read into that environment first, so the settings can be
written down instead of living in a shell's history. Copy
[`.env.example`](.env.example), which documents every variable below:

```bash
cp .env.example .env
chmod 600 .env      # it will hold HMS_SYNC_KEY
```

Searched for in the working directory and its parents, then in the directory
holding `Hospital.Node` itself — so one file works both from a checkout and
beside an installed binary, which has no useful working directory of its own.
`.env.local` is read after `.env` and wins over it; both are gitignored.
`HMS_ENV_FILE` names a file outright, and a named file that is not there stops
the node rather than letting it start on defaults.

**A real environment variable beats the file**, so
`HMS_HTTP_PORT=9001 dotnet run …` means what it looks like it means. The startup
banner names any variable the environment had already set, because *"I changed it
in the file and nothing happened"* is the one confusing outcome that ordering can
produce.

| Variable | Default | Notes |
|---|---|---|
| `HMS_ENV_FILE` | — | A settings file named outright. Replaces the search; missing is fatal. |
| `HMS_BRANCH_ID` | — | **Required.** The branch UUID the cloud knows this node by. It is stamped on every row this node writes. |
| `HMS_BRANCH_CODE` | `LOCAL` | Appears in every issued number (`RS-P-000001`) and names the database file. |
| `HMS_DB_PATH` | per-user data dir | See *Where it puts files*. |
| `HMS_HTTP_PORT` | `8787` | The console and the API. |
| `HMS_HTTP_BIND` | `loopback` | `loopback`, `lan`, or one IP of this machine. Anything but loopback needs encryption or the opt-out below, or the node refuses to start. |
| `HMS_TLS_SELF_SIGNED` | `false` | Generate a certificate rather than refuse the LAN. Each device shows a warning once. |
| `HMS_TLS_HOSTNAMES` | — | Extra names for that generated certificate, comma-separated. |
| `HMS_TLS_PFX` / `_PASSWORD` | — | A PKCS#12 certificate to serve. |
| `HMS_TLS_CERT_FILE` / `_KEY_FILE` | — | A PEM pair, the form an internal CA or certbot hands out. |
| `HMS_HTTP_ALLOW_PLAINTEXT_LAN` | `false` | Serve the network unencrypted. Named in the banner and logged as a warning on every start. |
| `HMS_SYNC_PEER_URL` | empty | **This hospital's** address in the cloud, such as `https://redsea.hkm-hsm.com` — every hospital has its own host. Not `https://hkm-hsm.com`: that is the platform, it has no users behind it, and every sign-in there fails with a 500 (the node now says so in those words). Empty means this node never dials out — **and that nobody can sign in on it**, since a credential is only ever verified there. |
| `HMS_SYNC_KEY` | — | This branch's own sync key, issued by the cloud (SYNC-10). |
| `HMS_SYNC_BATCH` | `500` | Rows per exchange, approximately — a revision is indivisible. |
| `HMS_SYNC_INTERVAL_SECONDS` | `300` | `0` turns the timer off. |
| `HMS_SYNC_ALLOW_INSECURE` | `false` | Permit a plain-`http` peer. **Only honoured for loopback**, so switching it on in production cannot help anybody. |
| `HMS_IDLE_TIMEOUT_MINUTES` | `15` | SRS 3.4. The window **slides** while someone is working, so nobody is logged out mid-sale — but not for a request the client declares as a poll. |
| `HMS_FIRST_SYNC_ROUNDS` | `500` | How many exchanges a *first* sign-in waits through to fill an empty node. The timer picks up any remainder. |
| `HMS_LOG_DIR` | beside the database | Absolute. A Windows service's working directory is `C:\Windows\System32`. |

**`HMS_BRANCH_ID` is never invented when it is missing.** A generated one would
produce a node that works perfectly and whose data the cloud attributes to a
branch that does not exist, so the node refuses to start and names the fix.

**An unconfigured cloud is not an error.** A node with no peer is a node that has
not been paired yet, and it must still run — that is the entire point. It will,
however, refuse every sign-in, which is the single most confusing state this node
can be left in. The startup banner therefore says so in those words rather than
leaving it to be discovered from a 503.

---

## Pairing with the cloud

1. On the cloud, create the branch and issue its sync key
   (*Administration → Branches*).
2. Set `HMS_BRANCH_ID`, `HMS_SYNC_PEER_URL` and `HMS_SYNC_KEY` on the node.
3. `dotnet run --project src/Hospital.Node -- sync`

The first exchange pulls the catalogues, prices, users and settings down, then
pushes whatever the branch recorded before it was paired. Nothing is lost by
pairing late: every row carries a revision from the moment it was written.

You can skip step 3 — the first **sign-in** does the same download, and refuses
to return a token if it fails. A console signed in against eighty empty tables
cannot register a patient, and would report the emptiness as "no medicines
configured" rather than as the download that did not happen.

---

## How it works

### Five projects

| Project | Role |
|---|---|
| `Hospital.Data` | `SqliteDatabasePort` (`IDatabasePort`), the embedded schema, `UnitOfWork`, `WriteStamp` |
| `Hospital.Sync` | module `sync.offline` — the catalogue, the redaction policy, the repository, the cloud gateway, the service |
| `Hospital.Access` | module `hospital.access` — sign-in (at the cloud), the local session, the first download |
| `Hospital.Clinical` | module `hospital.operations` — patients, visits, queues, branch numbering |
| `Hospital.Node` | the host: kernel composition, the local HTTP API, the session guard, the sync timer |

The three modules are ordinary GDA modules with a `module.json` each, loaded by
`Kernel.Configure().WithModules(...)`. Nothing in `Hospital.Clinical` knows that
synchronisation exists; `Hospital.Sync` requires no domain at all — it moves
whole rows by revision and never interprets one; and `Hospital.Access` requires
`sync.offline` for exactly one thing, the `ISyncService` contract, because
sign-in is the moment the tenant's data arrives.

**Why sign-in is not folded into the sync module**, which would avoid that edge:
they are different domains that fail differently. Sync is a background timer that
may be down for a week without anybody minding; sign-in is a person waiting at a
keyboard who must be told which of two completely different things went wrong.
One module owning both the hospital's credentials and its replication would lose
that distinction first.

### The schema is the cloud's schema, verbatim

`Hospital.Data/Schema/hms-schema.sql` is **80 tables and 260 indexes lifted from
a provisioned tenant database**, embedded in the assembly so a node can provision
itself on a machine that has never seen this repository.

Identical columns mean sync is a whole-row upsert with **no mapping layer** — and
no mapping layer means no drift. The node deliberately has **no migration
engine**: it is a replica, and LetMigrate owns migration on the PHP side.

### What syncs, and what settles a collision

`SyncCatalogue` is **generated** from the cloud plugin's `SyncCatalogue.php`:

```bash
python3 tools/sync-catalogue.py \
    ../../PLUGINS/PHP/hkm-plugin-hospital/Infrastructure/Persistence/SyncCatalogue.php \
    src/Hospital.Sync/Domain/SyncCatalogue.cs
```

76 tables: **22 shared** (owner-owned — catalogues, prices, users; they come down
as well as up) and **54 transactional** (branch-owned; they only go up). The two
halves get opposite rules, from SRS 7:

- **SYNC-6** — a bill has exactly one author in the world, so there is nothing to
  resolve.
- **SYNC-7** — a medicine's price genuinely can conflict. Coming **down**, the
  owner wins unconditionally. Going **up**, the timestamp decides, so a branch
  cannot clobber an edit the owner made while it was offline.

**Three tables deliberately do not sync**, and the middle one is what makes
offline trading work at all:

| Table | Why not |
|---|---|
| `hms_sessions` | Shipping credentials between sites is a way to lose them, and a session on the branch server means nothing in the cloud. |
| `hms_number_sequences` | Each branch owns its counters (6.3). A cloud copy overwriting one would **issue a receipt number twice** — the single failure 6.3 exists to prevent. |
| `hms_pos_carts` | A held basket belongs to the attendant standing at that till for the next ten minutes. |

### Credentials never land on a branch machine

`hms_users` and `hms_user_roles` *do* sync — the branch has to know who its staff
are. But `SyncRedaction` strips three columns from every `hms_users` row on its
way in, and nothing can put them back:

| Column | Becomes | Why |
|---|---|---|
| `password_hash` | `''` | This node authenticates against the cloud, always, so a hash here is a secret that is never read and can still be stolen. A branch server sits in a back office, not a data centre — it is the machine most likely to be carried out of the building. The column is `NOT NULL` in the inherited schema, so "absent" has to be the empty string, which no bcrypt comparison can ever match. |
| `failed_attempts` | `0` | A branch cannot count an attempt — every attempt is made against the cloud — so a copy here is a number that is always stale and reads as though it meant something. |
| `locked_until` | `NULL` | Same: a branch cannot lock an account. |

The redaction is applied **to the row about to be written**, not to the response
as it is parsed — the write is the only place that matters and the only place a
second caller cannot bypass. It also writes columns the cloud did not send, which
is deliberate: a node upgraded from an earlier build still has real hashes on
disk, and a redaction that only touched what arrived would leave them there.

**And a redacted table is never pushed.** That pairing is the part worth being
careful about, because getting it wrong is quiet and catastrophic. A redacted
`hms_users` row is no longer the whole truth about that user; the cloud settles a
shared-table collision from a branch by comparing `updated_at` **as a string**, so
a redacted row with a newer stamp would *win* and overwrite the real bcrypt hash
with the empty one — locking every member of staff out of the system, from a node
that was only trying to be tidy. So the push side walks `SyncRedaction.Outbound`
(the catalogue minus those two tables), and so does the records-waiting count: a
table that can never be sent must not be reported as waiting, or SYNC-9's
"records waiting" never reaches zero and the one number an operator watches stops
meaning anything.

### Sign-in needs the internet; the shift does not

```
POST /api/hms/auth/login
   │
   ├─1─► the CLOUD verifies the password        ← no local check, no cached
   │                                              credential, no fallback path
   ├─2─► the tenant's data comes DOWN           ← on a node that has never
   │                                              pulled, a failure here FAILS
   │                                              the sign-in
   └─3─► a session row is written locally       ← only now, so a half-finished
                                                  sign-in leaves no usable token
```

Afterwards every request resolves against this node's own `hms_sessions` — one of
the three tables that deliberately never sync — so nothing is dialled to
authenticate a request. The token is the **cloud's** token, passed through, and
this node stores only its **SHA-256 digest**: a copy of the branch database is
not a set of live logins. The idle window slides while somebody is working, and
is rewritten at most once a minute, because a console polling queues makes
several authenticated calls per screen and touching the row on each one would
turn every read in the hospital into a write.

**A request the software made on its own does not slide it.** A client declares
one with the header `X-Hms-Activity: poll` — the same header the cloud reads —
and the two routes that exist only to be polled, `GET /sync/status` and
`GET /visits/queues`, never slide the window whatever the caller says. Without
this the console's own twenty-second refresh held every session open
indefinitely, so the fifteen-minute sign-out only ever fired on a closed
browser. **Any new polling client or background job must send the header**, or
it re-breaks the timeout silently; the absence of it means *interactive*, so the
failure mode of forgetting is a session that lives too long rather than one that
ends under somebody's hands.

Three consequences worth stating:

- A member of staff removed or deactivated in the cloud **stops working here as
  soon as that row comes down** — nobody has to end the session.
- A changed password takes effect everywhere at once, because there is only one
  copy of it.
- An unreachable cloud is reported as *"Signing in needs an internet connection…
  anyone already signed in can keep working"* at **503**, never as the kernel's
  generic *"A service this needs is not responding"*. A wrong password is **401**
  in the cloud's own words, which deliberately do not say which half was wrong —
  otherwise the login box is a staff directory.

**"The first sync" is the cursor, not an empty table.** A node that has pulled a
genuinely empty tenant has a cursor above zero and is treated as hydrated, so a
brand new hospital with no medicines yet does not re-download nothing on every
sign-in for ever.

### A page is whole revisions, never a row window

This is the one thing to understand before changing anything in
`SyncRepository.ChangesSinceAsync`.

A push sends a page and then advances `pushed_through` to that page's `Through`.
A page built by walking table after table until a row budget runs out **cannot
honour that**: fill the budget on `hms_medicines` and the loop stops before it
ever looks at `hms_bills` — yet `Through` has moved past the highest medicine
revision taken, so every bill at or below it is **skipped for ever**. Nothing
reports it. The branch simply never sends those bills again.

So a page is a set of **complete revisions**, and the first one is always taken
whatever it costs — otherwise one act that wrote 900 rows under a budget of 500
would be refused by every page for ever, and the branch would stop syncing while
reporting no error at all.

Both properties are pinned by tests.

### Why a cursor is a high-water mark

`RecordSuccessAsync` writes `MAX(column, :through)`, not an assignment. A peer
with nothing new answers `through: 0` — that is what an empty page's cursor is —
and a plain assignment rewinds the branch to zero, re-pulls the entire cloud and
re-pushes the entire database, then does it again on every tick. The node looks
perfectly healthy and saturates the hospital's uplink.

### The HTTP API is the cloud's API

Twelve routes under `/api/hms`, with the cloud's paths, status codes and error
envelope — so a console written against the cloud works against this node with
one base URL changed.

```
POST /api/hms/auth/login                    the ONLY route that needs the cloud
GET  /api/hms/auth/me                       ·  token as Bearer
POST /api/hms/auth/logout                   ·  204

GET  /api/hms/sync/status                   🔒
POST /api/hms/sync/now                      🔒
POST /api/hms/patients                      🔒  201
GET  /api/hms/patients?term=…&limit=…       🔒
GET  /api/hms/patients/{id}                 🔒
POST /api/hms/visits                        🔒  201
GET  /api/hms/visits/queues                 🔒  counts per queue
GET  /api/hms/visits/queues/{queue}         🔒  who is waiting
POST /api/hms/visits/{id}/status             🔒
POST /api/hms/patients/{id}/card             🔒  issue and print a patient card
POST /api/hms/visits/{id}/slip               🔒  issue and print a visit slip
GET  /api/hms/print/waiting                  🔒  rendered, not yet on paper
POST /api/hms/print/waiting/{id}/retry       🔒
POST /api/hms/print/waiting/{id}/abandon     🔒  admin — releases the copy number

GET  /api/node/printers                      🔒  admin
GET  /api/node/printers/options              🔒
POST /api/node/printers                      🔒  admin
POST /api/node/printers/discover             🔒  admin
POST /api/node/printers/{id}/test            🔒  admin
POST /api/node/printers/{id}/remove          🔒  admin
```

**`/api/node` is a different shelf from `/api/hms`, and the split is the
schema's.** Everything under `/api/hms` is the hospital's data and
synchronises. A printer belongs to one computer and never leaves it — it lives
in a `node_` table, which by construction cannot reach a push. Serving it beside
the patients would invite the first person adding a sync table to assume it was
one.

🔒 wants `Authorization: Bearer <token>` and answers **401** without a live one.
The guard is itself a dispatch of `access.resolve`, so the session lookup gets
the same error handling, correlation id and log line as the action it protects;
the resolved user then rides the dispatch as the kernel's `Identity`, which is
how `created_by` reaches every row this node writes.

The three auth routes are unguarded and none of them is a hole: `login` is where
a credential is established, so it cannot require one, while `me` and `logout`
carry the token **as their payload** and are answered by actions that refuse an
unknown one — `me` with a 401, `logout` by doing nothing. Guarding those two as
well would resolve the same token twice to answer the same question.

```json
{ "error": { "code": "visit.already_open",
             "message": "Awa Mugisha already has an open visit (RS-V-000001, in consultation).",
             "requestId": "0000000d-977e2048" } }
```

**Loopback by default.** The node authenticates and authorises — every route is
behind the session guard and every service call behind the permission matrix — so
binding to a LAN address is now a deployment decision rather than a known gap.
It still wants TLS when you do: see `HMS_HTTP_BIND` and the `HMS_TLS_*` keys, and
note that the node refuses a plaintext LAN binding unless explicitly told to
allow one.

### Printing is the node's job, not the browser's

The cloud builds ESC/POS byte streams it can never deliver. It is in another
country from the printer, so it hands the stream to a browser — and a browser
cannot open a socket, skip a print dialog, cut a roll, kick a cash drawer or
report which printer it used. That is why **PRN-5** (*"if the printer is offline,
the app shows an error and allows retry or save as PDF; it never loses the
sale"*) and **PRN-6** (*per-PC default printer*) are unimplemented on that side,
and why `hms_print_log.printer` was a hard-coded `null` here too.

This process runs on the hospital's own LAN. It opens the socket.

| | |
|---|---|
| **Thermal / terminal** | ESC/POS, 48 columns at 80mm or 32 at 58mm — a transcription of the cloud's `EscPos.php`, method for method, so a receipt issued offline and the same receipt reprinted online are the same document. A test pins this node's width against the PHP source. |
| **Big paper** | A4 and A5. The **same line model**, not a second layout engine: every document here is fixed-pitch lines with rules between them, so the roll and the page are one layout at two widths. |
| **Reached by** | `tcp` (RAW/JetDirect on 9100 — the one to prefer: no driver on any workstation), `windows` (the spooler), `cups`, `folder` (one file per job — PRN-5's *save as PDF*). |
| **On Windows** | ESC/POS goes through the spooler as `RAW`; big paper goes as **`TEXT`**, which the spooler's own print processor renders through whatever driver the printer has. That one choice is what makes A4 work on any installed Windows printer with no PDF dependency at all. |
| **PDF** | Written by hand, no dependency, base-14 Courier — the documents are lines of text, and a PDF library would bring layout, images, embedded fonts and a supply-chain surface to render them. |
| **Make** | `xprinter-80`, `xprinter-58`, two generic ESC/POS entries, one for firmware whose cutter only answers the older command, and one for an office printer. Choosing it fills in the paper, the cut and the drawer; at print time it decides **one** thing, which cut command to send. |

Printers are configured per machine under **This node → Printers**, which is
admin-only — a printer's address decides where the hospital's receipts come out,
so it is a money-handling setting wearing a technician's clothes.

#### Setting up an Xprinter

The question the form asks first is the one somebody at a reception desk can
answer: **which printer is this?** The make is written on the case. Choosing it
fills in everything else, and every field can still be changed afterwards,
because the next branch will buy something that is not on the list.

| The printer | Choose | Reached by |
|---|---|---|
| Xprinter XP-80, XP-Q200, XP-N160 and the rest of the 80mm family | *Xprinter 80mm* | **USB** — install the Xprinter driver, then `windows` with the queue name exactly as *Printers & scanners* shows it. **Network** — `tcp` with the printer's address, which needs no driver on any machine and is the one to prefer. |
| Xprinter XP-58, XP-58IIH — the small desk models | *Xprinter 58mm* | `windows`, usually. The roll is 58mm, so a receipt is laid out 32 characters wide rather than 48. |

The three things worth knowing before the first morning:

- **A 58mm Xprinter has no cutter.** The paper feeds out to be torn off, and the
  settings screen stops offering *cut the paper* for that make rather than
  leaving a tick box that does nothing.
- **The cash drawer is wired to the printer, not to the computer.** Tick *open
  the cash drawer* on the 80mm make and the kick goes out with each receipt,
  before the cut, so the drawer is open while the last lines are still printing.
- **Print the test page.** It names the make, the transport, the address and the
  width, carries a ruler exactly as wide as the paper is configured to be, and
  says whether the paper is about to be cut. A printer that is not cutting looks
  exactly like a printer that was told not to; the page is the difference. If it
  prints correctly but never cuts, change the make to *80mm thermal printer
  whose cutter ignores the usual command* — it sends `GS V 1` instead of
  `GS V 66 0`.

Nothing above is Xprinter-specific in the bytes: an Xprinter speaks ESC/POS, and
so does this node. What the list changes is whether the person holding the
printer can set it up without knowing that `roll80` means the 80mm one.

#### A failed print must not consume a copy number

PRN-4 is *"every print is logged"* and *"reprints are labelled DUPLICATE"*, and
the duplicate flag **is** the count of prior log rows. The copy number is printed
*on* the document, so it has to be decided before anything is rendered — which
means a print that never reaches paper has already consumed copy 1.

Left there, a printer that was switched off produces a receipt stamped
**DUPLICATE** for a payment the patient made once. That is a dispute with the
cashier, weeks later, with nothing connecting the two.

So delivery is staged, and the `hms_print_log` row is the thing that moves:

1. the document is rendered and **logged**, and the bytes are parked in
   `node_print_queue` *before* the socket is opened — a node killed mid-send
   still has the document;
2. a **failed** delivery leaves the log row alone. The job stays pending, the
   paper is still coming, the copy is still spoken for — anything else would let
   somebody turn a reprint back into an original by unplugging the printer, which
   is the fraud PRN-4 is written against;
3. only a **person abandoning** the job voids the log row — and that is what
   releases the copy number, so the next attempt is an original again. It is
   admin-only and audited by name.

The schema needed no change for this: `hms_print_log` is the cloud's table
verbatim and already carries `is_voided`/`void_reason`, and a print that never
reached paper is precisely a print that did not happen.

### Where it puts files

| | Database | Logs |
|---|---|---|
| **Windows** | `%LOCALAPPDATA%\hkm-hospital\data\<code>.sqlite` | beside it |
| **macOS** | `~/Library/Application Support/hkm-hospital/data/<code>.sqlite` | beside it |
| **Linux** | `~/.local/share/hkm-hospital/data/<code>.sqlite` | beside it |

Never beside the executable: on Windows that is `Program Files`, which a standard
user — and a service running as `NETWORK SERVICE` — cannot write.

SQLite runs in **WAL** mode, so the `sqlite3` CLI or a backup script can read the
database while the node is writing to it.

---

## Building and testing

```bash
dotnet build Hospital.slnx -c Release      # five projects, 0 warnings
dotnet run --project tests/Hospital.Tests  # 55 tests
dotnet run --project tests/Hospital.Tests -- access  # one area
```

Areas: `store`, `sync`, `exchange`, `clinical`, `access`, `redaction`, `scope`.

The suite is a **console harness**, matching the kernel's own — no xUnit, and no
reference back into the kernel's source tree, so a clone of this repository alone
builds. Exit code: 0 all passed, 1 a failure, 2 the filter matched nothing.

Every test runs against a **real SQLite file with the real schema**. Everything
worth pinning here is SQLite's or the schema's — `ON CONFLICT DO UPDATE`, what
`rev` ordering does across tables, whether a transaction actually rolls back — and
a fake database would agree with whatever the test expected. The cloud is a fake
`HttpMessageHandler`, so there is no port to collide with, and the test can assert
on what the node **sent**.

Two of those areas test for an **absence**, which is unusual and is the point.
`redaction` proves a password hash cannot reach the disk even when the cloud
sends one, and `scope` proves no module has grown an administrative action.
Decisions like those erode one convenient endpoint at a time, so they are checked
rather than written in a comment that a new action would not disturb.

### Prerequisites

The .NET 10 SDK, and the kernel and its nine plugins.

**Those packages are not on nuget.org yet.** Every one of them 404s there today.
They are published only to the organisation's own GitHub feed, which is
configured in `NuGet.config` — and GitHub Packages refuses an anonymous read
even for a public package, so a restore needs a token:

```bash
# A classic token carrying read:packages and nothing else:
#   https://github.com/settings/tokens/new?scopes=read:packages
dotnet nuget update source github \
  --username "$USER" --password "$GITHUB_PACKAGES_TOKEN" \
  --store-password-in-clear-text --configfile NuGet.config
```

`--store-password-in-clear-text` writes the token into `NuGet.config`, which is
tracked — so either keep that edit out of a commit, or pass `--configfile` a copy
outside the repository. In CI the same step reads `PACKAGES_READ_TOKEN`, falling
back to the run's own `GITHUB_TOKEN`; `.github/workflows/ci.yml` records which
of the two works when.

nuget.org stays mapped for these ids in `NuGet.config` so the public copy is
reachable the day it is pushed, with no edit here.

**Iterating on the kernel itself** is the one case that needs more. Build the
kernel's local feed, then add it to `NuGet.config` for as long as you need it:

```bash
# The kernel, into its own feed. Each plugin lives in its own repository and
# packs itself the same way, into whichever directory you point its pack at.
( cd ../../C# && ./pack.sh )
```

```xml
<!-- NuGet.config, two edits, BOTH of them required -->
<packageSources>
  ...
  <add key="hkm-local" value="/absolute/path/to/C#/artifacts/feed" />
</packageSources>

<packageSourceMapping>
  <packageSource key="hkm-local">
    <package pattern="AlfacodeTeam.*" />
    <package pattern="Hkm.Plugin.*" />
  </packageSource>
  ...
</packageSourceMapping>
```

```bash
dotnet nuget locals global-packages --clear   # or the cached 0.1.0 wins
```

**`dotnet nuget add source` on its own is not enough, and fails in a way that
reads like the feed is empty.** Package source mapping considers only the
sources carrying the longest matching pattern for a package id, so a source
with no pattern of its own is never consulted for `AlfacodeTeam.*` — and the
error is `NU1101: unable to find package AlfacodeTeam.ServicePlatform.Kernel`,
naming a package that is sitting in the feed you just built. The CLI has no
flag for the mapping; it has to be the XML.

Undo it by deleting both edits again. The source is deliberately **not**
committed: a local source that does not exist is `NU1301`, a hard restore
failure, so committing one would mean nobody could clone this repository and
build it, and CI could never run at all.

See the [kernel repository](https://github.com/AlfaCode-Team/AlfacodeTeam.ServicePlatform)
for per-OS SDK setup (macOS, Windows, Kali).

---

## What is not here

Said plainly, because the gap matters more than the parts that work:

- ~~**No authorisation.**~~ **Landed.** `PermissionMatrix` transcribes SRS 3.2 —
  eight roles against twenty-one modules — and every service call goes through
  `permit.Require(module, level)`. Live grants on top of the matrix come down on
  `hms_grants`. What is still the cloud's is *editing* the matrix.
- **Patients and visits are the implemented clinical slice.** Billing, pharmacy,
  stock, lab, admissions, payers, accounting — the other ~80 cloud endpoints —
  are additive: the tables are all present and they all sync, so a module that
  reads and writes them needs no change here.
- ~~**No UI.**~~ **Landed.** The node serves its own console — plain JavaScript,
  no build step, no framework, and no asset that reaches the internet (a test
  fails the suite if one appears, because this node's reason to exist is a
  hospital whose line is down). The kernel itself is still UI-agnostic and ships
  no desktop host.
- **No branch-side administration, and that one is permanent.** Creating users,
  changing passwords, assigning roles, unlocking accounts, editing settings,
  managing branches, rotas, leave — all of it is the cloud's. For passwords it is
  not even a choice: this node holds no hash to change. `ScopeTests` reads the
  module manifests and fails if an administrative action appears.
- **No till lifecycle.** A shift cannot be opened, closed or extended from a
  branch, so `bill.pay` — which the node *does* carry out — writes a payment with
  no shift on it, and those payments reconcile in the cloud against the cloud's
  own shift. The reason is not a missing column: which shift a moment belongs to
  is arithmetic over the hospital's day and night start times, and a night shift
  crossing midnight keeps the date it *started*; closing a till counts the drawer
  against the shift's own takings, which is a sum rather than a field; and an
  extension corrects a row its form names rather than creating one. All three are
  refused by name in `ActionPlanner.Policy`, so the console greys the button and
  says why.
- **Not yet run against the real cloud.** Sign-in and the sync protocol are
  exercised end to end against a stub cloud on loopback that answers the
  documented shapes — including a real first-login download, the credential
  redaction, and the owner-only push exclusion — and the clinical API has been
  driven by hand over HTTP. An exchange with a **live** PHP cloud has not been
  performed.
