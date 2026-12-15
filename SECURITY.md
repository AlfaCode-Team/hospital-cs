# Security policy

This node holds a hospital branch's **patient records**. Please read the
reporting rules before anything else — the wrong kind of bug report is itself a
disclosure.

## Reporting a vulnerability

**Do not open a public issue.** Use GitHub's private vulnerability reporting on
this repository: **Security → Report a vulnerability**. That channel is visible
only to the maintainers.

Tell us what you can reach, how you reached it, and what it exposes. A proof of
concept is welcome; a patch is not required.

We will acknowledge a report within **5 working days** and give you an
assessment within **15**. If we disagree that something is a vulnerability we
will say so plainly and explain why, rather than letting the report go quiet.

### Never attach any of these

| Do not send | Send instead |
|---|---|
| A node database (`*.sqlite`) | The schema is public — name the table and column |
| A `.env` or `.env.local` | The variable **name** |
| `HMS_SYNC_KEY`, a TLS key or PFX password | "the sync key", "the certificate password" |
| Real patient names, numbers or notes | Invented data with the same shape |
| An unredacted node log | The log line with identifiers replaced |

If you have already sent one of these, say so in the report. We would rather
rotate a key than not know.

## Supported versions

Only the **latest release** is supported. This is a 0.x project: there are no
backports, and a fix ships as a new release.

## What this project already assumes

These are known and deliberate. They are not vulnerabilities on their own, but
an attack that *depends* on one is still worth reporting.

- **A branch node never holds a credential.** No password hash, no user
  administration, no role assignment. Sign-in is verified by the cloud on every
  attempt, with no local fallback. `ActionPlanner` refuses by name any console
  action that would write a credential column.
- **`HMS_SYNC_KEY` is the branch's whole identity to the cloud.** Anyone who
  reads it can push rows as this hospital. It lives in `.env`, which the node
  warns about if it is group- or world-readable, the Windows installer locks to
  SYSTEM and the local administrators, and the `.deb` installs `root:hkm-hospital`
  at mode 0640.
- **The console binds to loopback by default.** Serving it to a LAN is opt-in
  (`HMS_HTTP_BIND`), and doing so in plaintext needs a second, separate opt-in.
- **Releases are not code-signed.** No Authenticode on the `.exe` or `.msi`, no
  Apple Developer ID on the `.pkg`. Verify a download against `SHA256SUMS` on
  the release page. A forged installer is a real risk and we are not yet
  mitigating it.
- **The database is not encrypted at rest.** Protect the machine, and set
  `HMS_DB_PATH` somewhere the operating system protects.

## Scope

In scope: this repository, its installers and its packaging scripts.

Out of scope, and belonging to their own projects: the HKM Hospital PHP cloud,
the `AlfacodeTeam.ServicePlatform` kernel and its plugins, and anything in a
dependency. If a flaw here is only reachable because of one of those, report it
here anyway and say so — we will route it.
