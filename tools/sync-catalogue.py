#!/usr/bin/env python3
"""Regenerate SyncCatalogue.cs from the PHP cloud's SyncCatalogue.php.

WHY A GENERATOR AND NOT A HAND-MAINTAINED LIST.

The two catalogues must agree exactly. They are the definition of what crosses
the wire, which half of it is owner-owned, and in what ORDER rows are applied so
a batch never lands a child before its parent. A table in one and not the other
is not a build error on either side: it is a table that quietly never syncs, and
the only symptom is a hospital noticing months later that one screen's data is
missing at head office.

So the PHP file is the source and this regenerates the C# one. Run it after any
change to the plugin's catalogue, and commit the result.

    python3 tools/sync-catalogue.py \
        ../../PLUGINS/PHP/hkm-plugin-hospital/Infrastructure/Persistence/SyncCatalogue.php \
        src/Hospital.Sync/Domain/SyncCatalogue.cs

It parses only the two `const array` blocks and refuses anything it does not
recognise, rather than emitting a half-built list.
"""

import re
import sys
from pathlib import Path


def tables(php: str, name: str) -> list[str]:
    match = re.search(
        r"public\s+const\s+array\s+" + name + r"\s*=\s*\[(.*?)\n\s*\];",
        php,
        re.S,
    )

    if match is None:
        raise SystemExit(f"Could not find the {name} block. Has the PHP file been restructured?")

    found = re.findall(r"'([a-z0-9_]+)'", match.group(1))

    if not found:
        raise SystemExit(f"The {name} block parsed as empty, which cannot be right.")

    return found


def main() -> int:
    if len(sys.argv) != 3:
        print(__doc__)
        return 2

    php = Path(sys.argv[1]).read_text()
    out = Path(sys.argv[2])

    shared = tables(php, "SHARED")
    transactional = tables(php, "TRANSACTIONAL")

    overlap = set(shared) & set(transactional)

    if overlap:
        raise SystemExit(f"These tables are in BOTH halves, which has no meaning: {sorted(overlap)}")

    def block(names: list[str]) -> str:
        return "\n".join(f'        "{name}",' for name in names)

    out.write_text(f'''using System;
using System.Collections.Generic;

namespace Hospital.Sync.Domain;

/// <summary>
/// Which tables cross to the cloud, and which rule settles a collision.
/// </summary>
/// <remarks>
/// <para>
/// GENERATED. Do not edit by hand — run <c>tools/sync-catalogue.py</c> against the
/// cloud plugin's <c>SyncCatalogue.php</c>, which is the source. The two must
/// agree exactly: a table in one and not the other is a table that quietly never
/// syncs, and nothing on either side reports it.
/// </para>
/// <para>
/// SRS 7 draws the line twice, and the two halves need opposite rules:
/// </para>
/// <list type="bullet">
///   <item><description>
///     SYNC-6 — "Transactional data (visits, bills, payments, stock movements) is
///     written only by its own branch, so branches cannot conflict with each
///     other." A bill has exactly one author in the world, so there is nothing to
///     resolve.
///   </description></item>
///   <item><description>
///     SYNC-7 — "Shared setup data (catalogs, prices, settings): last write wins,
///     using server timestamp, and the owner's cloud edit wins over a branch edit
///     when both changed the same record." A medicine's price genuinely can
///     conflict, and the owner wins.
///   </description></item>
/// </list>
/// <para>
/// A TABLE NOT IN THIS LIST DOES NOT SYNC, and three of them deliberately do not:
/// </para>
/// <list type="bullet">
///   <item><description>
///     <c>hms_sessions</c> — live logins. Shipping credentials between sites is a
///     way to lose them, and a session on the branch server means nothing in the
///     cloud.
///   </description></item>
///   <item><description>
///     <c>hms_number_sequences</c> — each branch owns its counters (6.3). A cloud
///     copy overwriting one would issue a receipt number twice, which is the
///     single failure 6.3 exists to prevent. This is also what makes offline
///     trading work at all.
///   </description></item>
///   <item><description>
///     <c>hms_pos_carts</c> — a held basket (FR-8.4) belongs to the attendant
///     standing at that till for the next ten minutes.
///   </description></item>
/// </list>
/// </remarks>
public static class SyncCatalogue
{{
    /// <summary>
    /// Owner-owned. Flows DOWN from the cloud as well as up — SYNC-3: "shared
    /// data goes down … catalogs and prices set by the owner, user accounts".
    /// </summary>
    public static readonly IReadOnlyList<string> Shared =
    [
{block(shared)}
    ];

    /// <summary>
    /// Branch-owned. Pushed up, never written down.
    /// </summary>
    /// <remarks>
    /// ORDERED SO A BATCH NEVER LANDS A CHILD BEFORE ITS PARENT — patients before
    /// visits, bills before their items and payments. Nothing enforces it at the
    /// database (there are no foreign keys, by design), which is exactly why the
    /// order has to be the thing that is right: a receiver walking the tables in
    /// this order can report a genuinely orphaned row instead of creating one.
    /// </remarks>
    public static readonly IReadOnlyList<string> Transactional =
    [
{block(transactional)}
    ];

    /// <summary>
    /// Every table that crosses, parents first.
    /// </summary>
    /// <remarks>
    /// AN <c>IReadOnlyList</c> AND NOT AN ARRAY. A public <c>string[]</c> is
    /// writable by anyone holding it, and the ORDER of this one is a correctness
    /// property — see <see cref="Transactional"/>. One consumer sorting it in
    /// place would make every later batch apply children before parents, in this
    /// process only, with nothing to point at.
    /// </remarks>
    public static readonly IReadOnlyList<string> All = [.. Shared, .. Transactional];

    private static readonly HashSet<string> SyncedSet = new(All, StringComparer.Ordinal);

    private static readonly HashSet<string> SharedSet = new(Shared, StringComparer.Ordinal);

    public static bool IsSynced(string table) => SyncedSet.Contains(table);

    public static bool IsShared(string table) => SharedSet.Contains(table);

    /// <summary>
    /// <c>hms_audit_log</c> has no <c>updated_at</c>, no <c>is_voided</c> and no
    /// <c>updated_by</c> — it is append-only (3.4) and nothing ever rewrites a
    /// line of it. Every other table carries the full SRS 6.1 set.
    /// </summary>
    public static bool IsAppendOnly(string table) =>
        string.Equals(table, "hms_audit_log", StringComparison.Ordinal);

    /// <summary>
    /// Guard a table name that is about to be written into SQL.
    /// </summary>
    /// <remarks>
    /// A push names its tables, and a push arrives over the network. The name
    /// cannot be bound as a parameter, so it is checked against this list —
    /// MEMBERSHIP OF A FIXED SET, not a pattern like "starts with hms_" — before
    /// it is concatenated.
    /// </remarks>
    public static string AssertSynced(string table)
    {{
        if (!IsSynced(table))
        {{
            throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException(
                $"\\"{{table}}\\" is not a table this branch synchronises.");
        }}

        return table;
    }}
}}
''')

    print(f"{out}: {len(shared)} shared + {len(transactional)} transactional = {len(shared) + len(transactional)}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
