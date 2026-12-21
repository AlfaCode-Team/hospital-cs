#!/usr/bin/env python3
"""Regenerate the node's console manifest from the PHP cloud's declarations.

WHY A GENERATOR, AND WHY THE SAME ONE AS `sync-catalogue.py`.

The branch console has to offer the SAME screens as the cloud console, gated the
same way, or a nurse learns one console and meets another when the connection
comes back. The cloud declares all of it -- `ConsoleNav` (which screens exist and
which module gates each), `ConsoleDetail` (which records open, and the panels
inside them) and `ConsoleForms` (every action, its fields and its validation).
Those three are the contract; hand-copying them into C# would mean the two drift
apart silently, one screen at a time, with nothing to report it.

So the PHP is the source and this emits the node's copy. Run it after any change
to those three files, and commit the result.

THE OUTPUT PATH IS THE ONE Hospital.Screens.csproj EMBEDS. Writing it anywhere
else leaves the binary on the committed copy and `git diff` silent, because the
file that was written is not tracked -- which is exactly how this manifest once
sat twelve screens behind for a fortnight.

    python3 tools/console-manifest.py \
        ../hospital \
        src/Hospital.Screens/console-manifest.json

WHAT IT DOES NOT CARRY, AND WHY.

The cloud's declaration says which screens exist, not which TABLE each one
reads -- that knowledge lives in its controllers and repositories, which are
Eloquent-free PHP this node cannot run. `console-screens.json` supplies it, is
maintained by hand beside this file, and every table and column it names is
checked against the embedded schema by `ConsoleTests`. A screen named here and
missing there is a build-time failure, not a 500 at a reception desk.
"""

import json
import subprocess
import sys
from pathlib import Path

CALLS = [
    ("nav", "ConsoleNav", "sections"),
    ("detail", "ConsoleDetail", "table"),
    ("actions", "ConsoleForms", "actions"),
]

# Sections the cloud keeps OUT OF THE MENU on this deployment.
#
# READ SEPARATELY FROM `sections()` BECAUSE THE CLOUD APPLIES IT SEPARATELY.
# `ConsoleNav::HIDDEN` is consumed by `TenantConsole::nav()`, never by
# `sections()`: the cloud's other five declaration tables resolve their screens
# against `sections()`, so filtering there deletes the forms, filters and record
# pages that hang off a section instead of hiding its heading.
#
# The node has the same split, so the manifest carries the FLAG rather than a
# shortened list: `ScreenService.NavAsync` drops a hidden section from the menu,
# and `DeclarationLoader` still registers its screens so a bookmark resolves and
# is still permission-checked. Dropping the section here instead would delete
# those screens from the node outright, which is deleting, not hiding.
CONSTANTS = [("hidden", "ConsoleNav", "HIDDEN")]


def dump(project: Path) -> dict:
    """Run the cloud's own declaration methods and take their output as JSON."""
    php = ["$ns = 'Hms\\\\Infrastructure\\\\Http\\\\Support\\\\';", "$out = [];"]
    for key, cls, method in CALLS:
        php.append(
            f"$m = new ReflectionMethod($ns . '{cls}', '{method}');"
            f"$out['{key}'] = $m->invoke(null);"
        )
    for key, cls, name in CONSTANTS:
        php.append(f"$out['{key}'] = constant($ns . '{cls}::{name}');")
    php.append("echo json_encode($out, JSON_UNESCAPED_SLASHES);")

    result = subprocess.run(
        ["php", "-r", "require 'vendor/autoload.php';" + "".join(php)],
        cwd=project,
        capture_output=True,
        text=True,
    )
    body = result.stdout.strip()
    if not body.startswith("{"):
        sys.exit(
            "the cloud's declarations did not come back as JSON.\n"
            f"  stdout: {body[:400]}\n  stderr: {result.stderr[:400]}"
        )
    return json.loads(body)


def main() -> None:
    if len(sys.argv) != 3:
        sys.exit("usage: console-manifest.py <path-to-PROJECTS/hospital> <out.json>")

    project, out = Path(sys.argv[1]), Path(sys.argv[2])
    if not (project / "vendor" / "autoload.php").exists():
        sys.exit(f"{project} does not look like the cloud project (no vendor/autoload.php)")

    data = dump(project)

    # ── THE HIDE, STAMPED ON THE SECTION RATHER THAN APPLIED TO THE LIST ─────
    #
    # A flag and not a filter, because the cloud hides a MENU and keeps the
    # screens. Stamping it here keeps the whole decision in the generated half:
    # putting Blood bank back on a branch node is deleting a line from the
    # cloud's `ConsoleNav::HIDDEN` and regenerating, with nothing to edit here.
    hidden = {str(i) for i in data.pop("hidden", [])}
    unknown = hidden - {str(section["id"]) for section in data["nav"]}

    if unknown:
        # A NAME THAT MATCHES NOTHING HIDES NOTHING, SILENTLY. The cloud's own
        # boot does not check this list, so a section renamed on one side and
        # not the other would show here as a menu that simply never changed.
        sys.exit(f"ConsoleNav::HIDDEN names sections that do not exist: {sorted(unknown)}")

    for section in data["nav"]:
        section["hidden"] = str(section["id"]) in hidden

    # The nav arrives as sections; flatten to rows as well, because every lookup
    # the node does is by screen id and walking 19 sections to find one row is
    # the kind of thing that gets written once per call site.
    rows = [item for section in data["nav"] for item in section["items"]]
    ids = [r["id"] for r in rows]
    if len(ids) != len(set(ids)):
        duplicates = sorted({i for i in ids if ids.count(i) > 1})
        sys.exit(f"two screens share an id, so one would shadow the other: {duplicates}")

    manifest = {
        "generated_from": "PROJECTS/hospital ConsoleNav + ConsoleDetail + ConsoleForms",
        "sections": data["nav"],
        "screens": rows,
        "details": data["detail"],
        "actions": data["actions"],
    }

    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
    print(
        f"{out}: {len(data['nav'])} sections ({len(hidden)} hidden from the menu), "
        f"{len(rows)} screens, "
        f"{len(data['detail'])} detail types, {len(data['actions'])} actions"
    )


if __name__ == "__main__":
    main()
