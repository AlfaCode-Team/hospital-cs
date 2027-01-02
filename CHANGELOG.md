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

- **The installer finds the branch on the cloud instead of asking for its id.**
  A new *Connect to your hospital* page, before the branch page, takes the
  cloud's address and a hospital administrator's sign-in, and Next lists that
  hospital's branches to pick from - the same list the node's setup screen
  shows. The pick fills in the branch id and code on the branch page, where
  only the sync key is still typed. The sign-in is used once, signed out again
  and saved nowhere. *Type it in* skips the page for an install with no network
  yet, an upgrade that already knows its branch goes straight to the branch
  page, and a silent `msiexec` install is unchanged.

- **The cloud address needs no https:// and no port.** On both installer
  pages and on the node's setup screen, `redsea.hms.local` or
  `redsea.hms.local:8411` is accepted: https is tried first and then http, and
  the form that answered is what reaches `.env` - the setup screen puts it back
  in the box after *Test the connection* or *Fetch the branches*, and completes
  it the same way on save. Both use one source file (`CloudUrl.cs`), so they
  agree on every address. A typed port is kept, the scheme's own port is dropped, and a console
  page copied from the browser (`/app`, `/auth/login`) is trimmed off.

- **A till left open past its shift closes itself.** Once a minute the node
  looks for tills still open after their deadline (the end of the day or night
  shift, or the time an administrator extended it to) and closes them, as the
  cloud does for its own: closed at the deadline rather than when it was
  noticed, with the expected cash worked out and the drawer marked as not
  counted, and the administrators told. It runs whether or not the branch can
  reach the cloud, since an offline branch is the one nobody upstairs is
  watching.

- **The till works on the branch node: My till and Today's sales.** A cashier
  opens their till on the node ("Open my till", with the opening float),
  takes money, and closes it by counting the drawer; My till shows the
  deadline, what was taken and the expected cash, and after closing it shows
  the count and the difference. Today's sales shows the open till's sales.
  The shift type and business date come from the hospital's day and night
  start times, and a night till opened after midnight keeps the date the night
  began, as in the cloud. An administrator can let a till stay open longer.
  A till closed over or short tells the administrators. Tills are pushed up
  to the cloud like every branch record. Until now the node refused all three
  till actions, and a till opened in the cloud never reached the branch, so
  both screens could only say that no till was open.
- **Taking a payment follows the cloud's rules.** It needs an open till ("Open
  your till before taking any money"), cannot be more than the bill still
  owes, and the cash handed over must cover it. The payment records who took
  it, the till, and the change given, and an expense ticked "Paid out of my
  till" comes off the drawer.

- **The twelve screens of figures work on the branch node.** Dashboard,
  Reports, Queues, Screening, Today's sales, My till, Sync, Morbidity,
  Maternity figures, Fridge, Mobile money reconciliation and DHIS2 connection
  used to answer "'…' is a screen this node knows but cannot read: it has no
  query spec", because the cloud computes them in its services rather than
  declaring a list. The node now computes each one from its own database, in
  the cloud's shape and under the same permission gate — the dashboard shaped
  by role as upstairs (a cashier sees her own takings; a branch-wide role sees
  the month, debt, queues and staff), today's money split by category, a till's
  reconciliation and closing deadline, morbidity by ICD-10 chapter. Screens
  over a period carry Day or From/To boxes that open on today or this month so
  far, and a queue figure opens that queue on the Queues tab. Days are the
  hospital's own: a payment at 01:00 counts on that day, not the UTC one.
  The Reports screen lists the eighteen reports with what each shows; running
  them stays in the cloud.
- **The console is a Windows program now, not a browser tab.** The desktop and
  Start-menu icons open *Hospital console* (`HospitalConsole.exe`): its own
  window with the hospital icon in the taskbar and no address bar, around the
  same console the service serves, so nothing about the screens changes and
  printing works as before. It waits with a "starting" page while the service
  comes up after a reboot, sends links to other sites to the normal browser,
  and opens only one window per person - a second double-click brings the open
  one forward. It is .NET Framework 4.8 and the WebView2 runtime, both part of
  Windows 10 and 11, so it adds about 1.5 MB; where WebView2 is missing it says
  so and opens the console in the browser instead.
- **The printer is chosen by its make, and the Xprinter is on the list.** The
  printer form asked for a transport, a role and a paper kind, which meant
  knowing that `roll80` is the 80mm roll — three decisions in a vocabulary
  nobody at a reception desk has. It now asks the question that can be answered
  from the label on the case: which printer is this? *Xprinter 80mm (XP-80,
  XP-Q200, XP-N160)* and *Xprinter 58mm (XP-58, XP-58IIH)* are offered first,
  with generic ESC/POS entries, one for firmware whose cutter only answers the
  older command, and one for an office printer on A4 behind them. Choosing a
  make fills in the paper, the cut and the drawer; every field can still be
  changed afterwards, because the next branch will buy something that is not on
  the list. The makes are served by the node, so the browser holds no copy of
  them. Nothing in the bytes is Xprinter-specific — an Xprinter speaks ESC/POS
  and always did — but a receipt printer nobody can set up prints nothing.
- **The test page says what the paper is about to do.** It already named the
  printer, the transport, the address and the width, and carried a ruler exactly
  as wide as the paper is configured to be. It now also names the make, says
  whether the paper will be cut or feed out to be torn off, and reports the cash
  drawer. A printer that is not cutting looks exactly like a printer that was
  told not to; this is the page that tells them apart.
- **A Hospital console icon on the desktop.** The installer now puts the same
  link the Start menu has on the shared desktop, so reception staff have
  something to double-click. Uninstalling removes it.
- **The installer checks the branch id before it moves on.** Next on the branch
  page refuses anything that is not a branch id — 36 characters with dashes, as
  listed under Administration → Branches — and says what one looks like, with
  the page still open to correct it. The 32-digit form without dashes is
  accepted and written in the cloud's dashed lowercase form. A silent
  `msiexec /qn` install gets the same check from `configure.ps1`, with the same
  explanation in the install log. Before this, a 31-character id was accepted,
  installed and only failed later as a branch the cloud had never heard of.

- **A setup screen on first open, instead of a refusal to start.** A node that
  has never been told which branch it is now serves a form at the address it
  would have served the console on — `http://127.0.0.1:8787` — where the cloud's
  address, this branch's sync key, the branch itself, the database location, the
  port and the idle timeout are all filled in and saved to the settings file.
  `Hospital.Node setup` opens the same screen later, for a hospital that moved
  its cloud or re-keyed a branch. The branch identifier is **fetched**, not
  typed: sign in as an administrator and the screen lists the real branches,
  because that identifier goes on every row this node will ever write and a
  transposed character produces a node that works perfectly and files its work
  under a branch that does not exist. A prepared `.env` can be loaded or pasted
  instead, and the typed boxes win over it. Nothing a service does changes —
  under the Windows service manager and launchd a misconfigured node still
  refuses to start with the same exit code, because there is nobody there to
  fill in a form and a process that stayed up serving one would report itself as
  running while the branch did not exist.

  The surface is its own route table with **no kernel, no modules and no
  database**: opening the branch database here would create one stamped with a
  branch id nobody has chosen yet. It binds loopback whatever `HMS_HTTP_BIND`
  says, because it accepts a branch key and an administrator's password and is
  unauthenticated by necessity — it is where the first credential comes from.
  Secrets travel inwards only: the screen is told a sync key *is* set and never
  what it is, so a screenshot in a support ticket cannot leak one. The password
  buys one request and is dropped.

- **The four documents a branch actually prints.** A receipt, an invoice, a
  prescription and a shift summary, on this node, through its own printer —
  which is the whole reason this program exists, since the cloud is in another
  country from the paper. The receipt is keyed on the **payment**, not the bill:
  a part-paid bill has several receipts and each has its own copy count, so
  keying on the bill would stamp the second payment's receipt DUPLICATE. The
  shift summary is a reprint rather than a reconciliation — the branch has no
  till lifecycle, so every figure on it comes from the synced shift row.

- **A Print button where the thing to print is.** On a bill, a receipt, a
  prescription and a shift, in the list and on the record, and never on a voided
  row.

- **The unread alert count, and a short tone when it rises.** The badge is the
  alerts screen's **own query**, not a second endpoint, so the number beside
  Alerts and the list behind it cannot disagree — which is the exact fault the
  cloud measured. It clears when the screen is opened, and the tone is two sine
  tones synthesised in the browser, so it needs no file and no internet.

- **A hospital colour, separate from this machine's brightness.** The cloud's
  `appearance.theme` — slate, maroon, blue or green — paints the sidebar and the
  accents through `data-scheme`, while light/dark stays on `data-theme` where
  whoever is at the machine chose it. A night nurse may darken a maroon console
  without turning it grey.


- **Whether a lab test has been paid for, said in one word on the row.** The
  cloud grew a deposit policy — `billing.deposit_release_percent` — so work is
  released on a part payment or on an administrator's approval and no longer
  only on a zero balance, and the lab queue says which of the five it is:
  `unknown` (no live bill), `paid`, `approved`, `deposit` or `unpaid`. The
  default is 100 per cent, which is exactly the old rule, so a hospital that
  never sets the policy sees no change. The deposit rounds **up** — half of 999
  is 500 — and `unknown` is deliberately not `unpaid`: a test nobody has been
  charged for must not be held up, and one nobody will be charged for must not
  be worked on by mistake either.
- **The doctor on the patients grid.** The latest visit that *had* a doctor, not
  the latest visit — a patient seen on Monday and sent to the laboratory on
  Tuesday with nobody assigned is still that doctor's patient as far as the desk
  is concerned, and an empty cell would read as nobody.
- **The free consultation window, as the cloud applies it.** A patient who paid
  for a consultation inside the hospital's window — `consultation.grace_days`,
  a fortnight by default — is opened again at no charge, and the waiver is
  written on the audit line naming the visit that earned it. A branch cannot
  raise a bill, so this is not about letting anybody through a door; it is about
  what the branch **records**. Without it a branch filed a fee the cloud itself
  would never have raised, and the month-end question — why is this consultation
  on no bill — had an answer in the cloud and none here. A part-paid
  consultation does not qualify, a waived one earns nothing further, and a read
  that fails charges the fee rather than refusing the patient.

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

### Changed

- **The menu shows each person their own work.** A section is in the menu when
  it is Overview, Messages, or a department the person can work in (create or
  more). Departments they can only look at are kept behind a "Show other
  departments" switch at the bottom of the menu, and a "Find a screen" box
  searches all of them. A cashier now sees 7 sections instead of 16.
- **A cleaner, modern look.** Rounded cards and tiles with soft shadows, a
  dark navy menu (or the hospital's own colour scheme), an underlined tab
  strip, a signed-in user chip with initials and roles, a filled blue primary
  button, and a redesigned sign-in page. Dark mode and the WCAG AA contrast
  targets are kept.

### Fixed

- **The installer stopped at the branch page on PCs with .NET 3.5.** Pressing
  Next ran the branch id check, which Windows loaded into the oldest .NET on
  the machine; with .NET 3.5 enabled that failed, and setup "ended
  prematurely". The check now names .NET 4, which every supported Windows has.
  Installs that pass every setting on the command line were never affected.
- **The test suite no longer fills the disk.** Each test's temporary database
  folder was left behind on Windows, about 2.5 MB a test, because the closed
  connection still held the file open in the connection pool.

- **Every record page crashed** with "Cannot read properties of undefined
  (reading 'toLowerCase')". Two functions in the console were both called
  `field`, and the second replaced the first everywhere; opening a bill, a
  patient or any other record failed. A test now refuses two functions of
  the same name.
- **A bill paid at the branch kept its old balance.** Taking or voiding a
  payment now recalculates the bill's total, paid, balance and status, in
  the same transaction, as the cloud does.
- **"Show cancelled and corrected records" did nothing.** The console sent
  `voided=true` and the node only understood `voided=1`; it now takes both.
- **Every sign-in failed with "the cloud answered 500" on a node using the
  default cloud address.** The default was `https://hkm-hsm.com`, and that is
  the *platform's* address - the cloud serves each hospital on its own host,
  such as `https://redsea.hkm-hsm.com`, and the platform host has no hospital's
  users behind it, so it answers every sign-in with "Failed to read a user for
  sign-in". There is no default any more: the installer, `configure.ps1`,
  `.env.example`, the setup screen and the README all ask for the hospital's
  own address. And when a sign-in, a sync or the setup screen's test fails, the
  node now asks the cloud's `/ping` which hospital the address belongs to; when
  the answer is none, it says the address is the platform's and gives the shape
  of the right one, instead of "check this machine's connection".
- **The cash drawer never opened, and "cut the paper" decided nothing.** Both
  settings were stored on the printer, shown on its row and offered in its form,
  and neither reached a printer: the document builder cut every roll
  unconditionally and the drawer-kick command was called from nowhere in the
  codebase at all. A till whose drawer is wired to the printer — which is how
  they are wired — simply never opened, and that does not look like a broken
  setting. It looks like a drawer nobody connected. Both are now appended to the
  stream for the printer the copy is actually going to, which is also the one
  place that knows whether the make has a cutter at all; a queued job carries
  them, so a receipt that prints tomorrow morning cuts as it would have today.
  The cut and the kick are no longer part of the document, so the screen
  preview, the PDF and an A5 reprint are unchanged by them.
- **The schema upgrade pass silently dropped a column whose comment contained a
  comma.** It split each `CREATE TABLE` on top-level commas and only then
  discarded the `--` lines, so a comma inside a comment cut the comment in two
  and the half carrying the column that followed began with prose instead of a
  quoted name. The column was skipped without a word — on nodes already
  installed in a clinic, which is exactly the failure the pass exists to
  prevent. Three real columns were being lost this way:
  `hms_visits.consultation_service_id` (the one the cloud gates the doctor on),
  `hms_users.email` and `hms_shifts.extended_until`. Comments now come off
  before the split, with quoting tracked so a `--` or a comma inside a string
  default is left alone.
- **The Windows installer failed on every machine with error 1722** ("There is a
  problem with this Windows Installer package") and rolled itself back. Four
  separate faults, each enough on its own:
  - The branch page was never shown. It was chained in on
    `WIXUI_INSTALLDIR_VALID`, a WiX 3 property WiX 6 no longer sets, so Next
    went from the folder page straight to Ready, and the install ran with no
    branch id.
  - `configure.ps1` did not parse in Windows PowerShell 5.1. It was UTF-8
    without a byte-order mark, which 5.1 reads as Windows-1252, and the last
    byte of an em dash in it became a closing quote. It is plain ASCII now.
  - The custom action passed `-ni` to `powershell.exe`, which is not one of its
    switches, so the rest of the line ran as a command and the script never
    started. It is `-noni`.
  - `$PSScriptRoot` is empty in a parameter default under `-File` in 5.1, so the
    script could not find its own folder. It is resolved in the body now.

- **Four kinds of record showed an empty heading.** A visit, an ANC pregnancy, a
  DHIS2 return and a delivery name the fields at the top of their record
  `visit.status`, `pregnancy.edd`, `return.period` — because the cloud answers
  those details as a *bundle* keyed by the thing being shown. This node answers
  one record, so the same field arrives as plain `status`, and every heading
  field on those four was an em dash under a label reading "Visit.status" while
  the row carried the value all along. The head names are generated from the
  cloud and cannot be edited, so the reader gives way: a dotted name falls back
  to its last part. A visit and a delivery also gained the patient number their
  heading asks for.
- **The till refusals said the wrong thing.** Opening, closing and extending a
  shift were already refused, and the reason given was true and misleading in
  equal measure — *"hms_shifts.shift_type cannot be left out"* invites somebody
  to add a "Day or night?" box to the form, which would fix nothing. Which shift
  a moment belongs to is arithmetic over the hospital's day and night start
  times, and the hard part is that a night shift crossing midnight keeps the
  date it *started*; closing a till counts the drawer against the shift's own
  takings, which is a sum and not a field; and an extension corrects a row the
  form names rather than creating one. All three now say so. **A branch takes
  money with no shift on it** — `bill.pay` is planned here — and those payments
  reconcile in the cloud, against the cloud's own shift.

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

- **The Windows installer's settings page was never in the installer.** The
  page that asks for the branch id, the branch code, the cloud address, the sync
  key and the console port was written, compiled and shipped three times without
  ever appearing: it lives in a `<Fragment>`, and the WiX linker drops a fragment
  that nothing references — no warning, no ICE, a clean build and a 29 MB MSI
  with the page missing. Every readable source said the feature was there; the
  README described the page, and `configure.ps1`'s own error told the operator to
  "re-run the installer and fill in the branch id". Only the Dialog table
  disagreed, and nothing opened it. So a double-clicked install asked for a
  folder, asked for nothing else, and then failed in the configuration step
  because no branch id had been given — leaving `msiexec /qn` with the properties
  typed out, which is how every branch was in fact installed. `Package.wxs` now
  carries the `UIRef` that references it, and a new check reads the built
  database the way Windows will and fails the build if the page is absent,
  unreachable, or missing the box an operator cannot proceed without.
- **An upgrade reset five settings to the installer's defaults.** `LOCAL`,
  `https://hkm-hsm.com`, `8787`, `loopback` and the ProgramData path were
  declared as MSI property defaults, and a major upgrade re-runs msiexec with
  none of the original properties — so it did not pass nothing, it passed those,
  and `configure.ps1` cannot tell a default from an answer. Its guard, *anything
  left empty keeps what the existing file says*, could never fire, because
  nothing was ever empty. The sharp end was the branch code: `HMS_DB_PATH` is
  built from its slug, so a branch installed as `KLA` came back as `LOCAL`, the
  node opened `data\local.sqlite` instead of `data\kla.sqlite`, and a clinic's
  console came up with no patients in it while `kla.sqlite` sat untouched beside
  it — nothing destroyed and everything apparently lost. The defaults have moved
  onto `HMS_PREV_*` twins that each search the registry for what the last install
  wrote, and a type-51 action copies a twin into its property only where that
  property is still empty, which orders them command line, then remembered, then
  default. Four of the six keep no default even there, because the registry memo
  starts with this version and a built-in default would have reset precisely the
  nodes already in clinics; those are carried by `.env`, which never moved. The
  sync key is deliberately never remembered — a credential does not belong in a
  key every account on the machine can read — so its box comes up empty on an
  upgrade, and the label now says that leaving it empty keeps the current one.
- **`configure.ps1` could move a branch's database when asked to change nothing.**
  The data root was resolved through a lookup for a key named `#DATAROOT`, which
  can never match, because the parser skips every line beginning with `#`. It
  read as a read-back and was not one: the answer always came from the parameter,
  which always had a value, so a reconfiguration run that did not name `-Root` —
  the documented way to rotate a sync key — rewrote `HMS_DB_PATH` to the default
  location and the node opened a new empty file there. The root now comes back
  out of the `HMS_DB_PATH` already in `.env`, two parents up, and the built-in
  path is the last resort rather than the first.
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

- **Blood bank and insurance are hidden from the menu, not deleted.** The
  manifest now carries a `hidden` flag per section, taken from the cloud's own
  `ConsoleNav::HIDDEN`, so the screens still open, still answer a bookmark and
  are still permission-checked — they are simply not offered. Dropping them from
  the manifest would have deleted thirty-odd screens outright.

- **The menu is ordered the way the cloud orders it**, including the cloud's
  rank: the landing sections are pinned first, then the person's own department,
  then everything else.

- **A list says when, in the hospital's own time.** Timestamps are matched on
  their shape rather than against a list of column names, because `SELECT t.*`
  means a column the cloud adds arrives here untouched.

- **The sidebar names the hospital by its short name** — "Red Sea", not "Red Sea
  Specialized Medical Service".

- **A cashier can find a bill by its visit number.** The search may now name a
  derived column, so a joined value is searchable rather than only displayable.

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
