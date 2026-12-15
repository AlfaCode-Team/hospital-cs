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

### Fixed

- **A correction form opened empty.** Every form, including the one behind
  Medicines, started blank and so quietly cleared any field left untouched. A
  form that updates an existing record now opens on that record's current
  values, and a form that has nothing to fill it from says so.

### Changed

- The favicon is now square and `#005499`, matching the sign-in mark and the
  Windows icon. It was a rounded teal square — the only curve and the only
  colour outside the palette in the whole console.
- `NumberSequence` moved from `Hospital.Clinical` to `Hospital.Data` and knows
  17 document kinds, each with a distinct letter.
- CI builds the Windows installer on every pull request. Without it a release
  tag would be the first machine that ever compiled it.

### Fixed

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

## [0.1.0]

### Added

- The offline-first hospital branch node: a full local copy of one tenant's
  database, the clinical API served from it with no network, and
  revision-based synchronisation with the HKM Hospital cloud.
- Sign-in verified by the cloud on every attempt, with no local credential
  store and no fallback. A session survives a dead link; a new sign-in does not.
- Service registration for the Windows Service Control Manager and macOS
  launchd, from the executable's own path.

[Unreleased]: https://github.com/AlfaCode-Team/hospital-cs/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/AlfaCode-Team/hospital-cs/releases/tag/v0.1.0
