# Changelog

All notable changes to this project are recorded here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project uses [Semantic Versioning](https://semver.org/spec/v2.0.0.html).
While the major version is 0, a minor bump may break something.

**A release cuts itself.** Every push to `main` is read for conventional commit
subjects — `feat:` steps the minor, `fix:` and `perf:` step the patch, a `!` or
a `BREAKING CHANGE:` body steps the major, and anything else releases nothing.
The version is worked out from the last tag rather than read out of a file, and
a number that cannot be a valid Windows Installer product version is refused
before the build starts. Tagging `v<version>` by hand still works, and so does
running the release workflow with a version typed into it.

## [Unreleased]

### Added

- **The twelve screens the cloud had grown since this node's console was
  generated.** The bed board, patients on a package, shift history, sent
  messages, alerts, the SMS queue, the staff rota, leave, servicing due, the
  DHIS2 data sources, possible duplicates and the referral-partner tally — a
  hundred screens now, up from eighty-eight, with a query behind every one of
  them. Three of them read in ways the generated manifest alone could not
  express, so each is written down rather than approximated: the bed board
  reaches its occupant through the live bed assignment, the alerts page repeats
  the cloud's own audience test (addressed to me, or to a role I hold) as an
  `EXISTS` against the roles table, and the partner tally is the node's only
  grouped query — one row per hospital rather than one per referral.
- **A consultation fee on a visit, and the doctor's door gated on it.** The
  three columns the cloud's migration added are now in the branch schema, an
  already-installed node gains them on its next start without losing a row, and
  a visit whose fee is unpaid is refused at the move into consultation and at
  the declarative write alike — with the shortfall named in the refusal. A
  branch cannot raise a bill, so a visit opened here is never gated.

### Fixed

- **A console left open was never signed out.** The fifteen-minute idle window
  is measured on the server from the last sign of a person, and every
  authenticated request counted — but this console polls its queue tiles and its
  sync chip every twenty seconds, so a reception terminal left open at the end
  of a shift stayed signed in until somebody closed the browser. A client now
  declares a request it made on its own with `X-Hms-Activity: poll`, the same
  header the cloud reads, and the server answers it without moving the window;
  the two routes that exist only to be polled never move it whatever the caller
  says, so a forgotten header cannot re-break this silently. Nothing about the
  warning dialog or "Stay signed in" changes — that button makes a real request,
  which is what touches the session.
- **Two kinds of record could not be opened at all.** A gate pass and a receipt
  are printed from an id and have no screen in the sidebar, so their queries are
  authored under `details` in `console-screens.json` — which the loader never
  read. Both answered *"a screen this node knows but cannot read"*. The sweep
  over list screens could not see it, because neither is a list; a sweep over
  every kind of record now does.
- **A patient merge is refused by name.** It is the action the duplicates screen
  offers, and it moves a patient's whole history onto another record across
  dozens of tables in one transaction. This node writes one row at a time, so
  planning it would have closed a patient and left their history pointing
  nowhere. The console greys the button and says where the merge is done.

- **A failed Windows installation threw itself away.** The installer's last
  step waits up to 60 seconds for the service to reach Running and reports a
  failure otherwise, and that failure rolled the whole install back — so a port
  already taken on a shared clinic PC, or a branch id the cloud had not been
  told about yet, left the operator with a reverted machine and nothing to read.
  The files, the service registration and the settings file are all correct by
  that point and starting is the one step that can be retried in a second, so a
  node that will not start is now an installed node that is stopped.
  `Hospital.Node.exe status` says why.
- **The bare `.exe` opened a window and closed it again.** Downloaded on its own
  it has no settings, so it printed the list of what it was never told and
  exited — and Windows destroyed the console along with the process, typically
  inside a tenth of a second. It now writes a `.env` next to itself naming every
  setting, says where it put it, and holds the window open when it owns one.
  The template is the repository's own `.env.example`, compiled into the binary,
  and it carries no branch id and no sync key.
- An unconfigured node announced that it had moved to a free port, immediately
  before refusing to start and using no port at all.

### Changed

- Both macOS targets are built by one job instead of two. Two jobs each asking
  for `macos-latest` meant two draws from the scarcest runner queue GitHub has,
  and the v0.1.0 release lost one of them — *"the job was not acquired by
  Runner of type hosted even after multiple attempts"* — with five of six
  packages already built and the release step skipped. `pkgbuild` only archives
  a directory tree and has no opinion about the payload's architecture, so one
  Apple-silicon runner now produces both `.pkg` files. The released artefacts
  are unchanged.

## [0.1.0] - 2026-12-15

### Added

- **The whole tenant console — all 88 screens the cloud has, in 19 sections,
  filtered by the caller's roles.** Driven by the cloud's own declarations
  rather than by 88 hand-written views: `tools/console-manifest.py` emits
  `console-manifest.json` from `ConsoleNav`, `ConsoleDetail` and
  `ConsoleForms`, and `console-screens.json` supplies the 76 list queries and
  15 panel queries the cloud keeps in its controllers. Every query is checked
  against the live schema at startup.
- **Write actions behind those screens — 192 of 249.** The remaining 57 are
  refused by name with the reason shown rather than half-implemented: 16 enter
  line items as a grid, 5 import a CSV, 3 would write a credential onto a
  branch machine, and the rest need a column no form supplies.
- **Installers.** A Windows MSI that collects the branch identity, writes and
  locks `.env`, puts the database under `ProgramData` and registers the service;
  a Debian package with a systemd unit and a service account; a macOS `.pkg`.
- **A release for six targets from one tag** — `win-x64` (zip, bare exe, MSI),
  `win-arm64`, `linux-x64`, `linux-arm64`, `osx-arm64`, `osx-x64`, each
  self-contained, with `SHA256SUMS`.
- **A mark.** `brand/mark.svg` is the single source for the application icon,
  the installer artwork and the console's favicon.
- Assembly metadata: product, company, copyright and version, so the binary can
  be identified by right-clicking it.
- Open-source project files: this changelog, a contributing guide, a code of
  conduct, a security policy, issue and pull-request templates.
- **Automatic versioned releases.** `autorelease.yml` decides the next version
  from the commits since the last tag and calls the existing release workflow,
  so a hand-cut release and an automatic one are one pipeline rather than two
  that drift. No tag is pushed by the run itself — a tag pushed with the run's
  own token starts nothing — so the release action creates it.
- The offline-first hospital branch node: a full local copy of one tenant's
  database, the clinical API served from it with no network, and
  revision-based synchronisation with the HKM Hospital cloud.
- Sign-in verified by the cloud on every attempt, with no local credential
  store and no fallback. A session survives a dead link; a new sign-in does not.
- Service registration for the Windows Service Control Manager and macOS
  launchd, from the executable's own path.

### Changed

- The favicon is now square and `#005499`, matching the sign-in mark and the
  Windows icon. It was a rounded teal square — the only curve and the only
  colour outside the palette in the whole console.
- `NumberSequence` moved from `Hospital.Clinical` to `Hospital.Data` and knows
  17 document kinds, each with a distinct letter.
- CI builds the Windows installer on every pull request. Without it a release
  tag would be the first machine that ever compiled it.

### Fixed

- **A correction form opened empty.** Every form, including the one behind
  Medicines, started blank and so quietly cleared any field left untouched. A
  form that updates an existing record now opens on that record's current
  values, and a form that has nothing to fill it from says so.
- `Hospital.Screens` never embedded its `module.json`, so the node refused to
  boot while the test suite stayed green. Every module assembly is now checked
  for one.
- Console writes returned 500 after validating, because a `System.Text.Json`
  `JsonElement` cannot be bound as a SQLite parameter. Values are normalised
  before validation and writing.
- An insert wrote `NULL` for declared fields nobody filled in, which overrides
  a column's own `DEFAULT` and turned `NOT NULL DEFAULT 0` into a constraint
  violation. Only fields actually submitted are written.
- The patients list rendered all 32 columns, `branch_id` and `rev` included.
  Lists now show the columns the cloud declares for a row.

[Unreleased]: https://github.com/AlfaCode-Team/hospital-cs/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/AlfaCode-Team/hospital-cs/releases/tag/v0.1.0
