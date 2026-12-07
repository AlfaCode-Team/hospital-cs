using System;
using System.Collections.Generic;
using System.Collections.Frozen;

namespace Hospital.Sync.Domain;

/// <summary>
/// The columns a branch replica must never hold, and the tables it must never
/// speak about.
/// </summary>
/// <remarks>
/// <para>
/// WHY THIS EXISTS SEPARATELY FROM <see cref="SyncCatalogue"/>. The catalogue
/// says WHICH TABLES CROSS and is generated from the cloud's own
/// <c>SyncCatalogue.php</c> — it is the protocol, shared by both ends, and
/// hand-editing it would make the two ends disagree about the wire. This file
/// says WHAT THIS END REFUSES TO KEEP, which is a local policy the cloud neither
/// knows nor needs to. They are different decisions and they change for different
/// reasons, so they are different files.
/// </para>
/// <para>
/// A BRANCH NODE NEVER AUTHENTICATES ANYBODY FROM ITS OWN DATABASE. Sign-in
/// always goes to the cloud (see <c>Hospital.Access</c>), so a password hash on
/// a branch machine is a credential that is never read and can still be stolen —
/// a hospital's branch server sits in a back office, not a data centre, and it is
/// the machine most likely to be carried out of the building. Nothing here is
/// needed for the node to work, which is the whole argument for dropping it: the
/// safest store for a secret is the one that does not have it.
/// </para>
/// <para>
/// THE LOCKOUT COUNTERS GO FOR A SECOND REASON. <c>failed_attempts</c> and
/// <c>locked_until</c> are the cloud's record of attempts against the cloud. A
/// branch cannot lock an account and cannot count an attempt — every attempt is
/// made against the cloud — so a copy here would be a number that is always stale
/// and reads as though it meant something.
/// </para>
/// <para>
/// REDACTING A TABLE IMPLIES NEVER PUSHING IT, and that pairing is the part worth
/// being careful about. A redacted <c>hms_users</c> row is no longer the whole
/// truth about that user; sending it up would publish the hole. The cloud settles
/// a shared-table collision from a branch by comparing <c>updated_at</c> as a
/// string, so a redacted row with a newer stamp would WIN and overwrite the real
/// bcrypt hash with the empty one — locking every member of staff out of the
/// system, from a node that was only trying to be tidy. Hence
/// <see cref="Outbound"/>: the push side walks that list, never
/// <see cref="SyncCatalogue.All"/>.
/// </para>
/// </remarks>
public static class SyncRedaction
{
    /// <summary>
    /// Tables this node replicates READ-ONLY: redacted coming down, never sent up.
    /// </summary>
    /// <remarks>
    /// Both are owner-owned shared data. The node has no screen that edits either
    /// — there are deliberately no user-administration or role-assignment actions
    /// here — so excluding them from the push costs nothing it could otherwise do.
    /// </remarks>
    public static readonly IReadOnlyList<string> OwnerOnly =
    [
        "hms_users",
        "hms_user_roles",
    ];

    private static readonly FrozenSet<string> OwnerOnlySet =
        OwnerOnly.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Per table, the columns to overwrite on the way in, and what with.
    /// </summary>
    /// <remarks>
    /// THE SUBSTITUTE IS NOT ALWAYS NULL, because the schema is the cloud's
    /// schema verbatim and <c>password_hash</c> is <c>TEXT NOT NULL</c> there. An
    /// empty string satisfies the column and can never verify against any
    /// password: bcrypt's <c>$2y$…</c> prefix is absent, so every comparison
    /// fails closed. That is a stronger position than a plausible-looking dummy
    /// hash, which fails closed only for as long as nobody knows the dummy.
    /// </remarks>
    private static readonly FrozenDictionary<string, FrozenDictionary<string, object?>> Rules =
        new Dictionary<string, FrozenDictionary<string, object?>>(StringComparer.OrdinalIgnoreCase)
        {
            ["hms_users"] = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["password_hash"] = "",
                ["failed_attempts"] = 0L,
                ["locked_until"] = null,
            }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every table the push side may send, in catalogue order.
    /// </summary>
    /// <remarks>
    /// ORDER IS A CORRECTNESS PROPERTY, inherited from the catalogue: parents
    /// before children, so a receiver walking the batch in order can report a
    /// genuinely orphaned row instead of creating one.
    /// </remarks>
    public static readonly IReadOnlyList<string> Outbound = BuildOutbound();

    /// <summary>Does this node refuse to send this table upward?</summary>
    public static bool IsOwnerOnly(string table) => OwnerOnlySet.Contains(table);

    /// <summary>Is there anything to strip from a row of this table?</summary>
    public static bool Redacts(string table) => Rules.ContainsKey(table);

    /// <summary>
    /// Strip an incoming row, in place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// APPLIED TO THE ROW THAT IS ABOUT TO BE WRITTEN, not to the response as it
    /// is parsed. The write is the only place that matters and the only place that
    /// cannot be bypassed by a second caller.
    /// </para>
    /// <para>
    /// A COLUMN ALREADY ABSENT IS SET ANYWAY, which is deliberate on an UPDATE: a
    /// row written by an earlier build of this node — before this file existed —
    /// still holds a real hash, and a redaction that only touched columns the
    /// cloud happened to send would leave it there for ever.
    /// </para>
    /// </remarks>
    public static void Apply(string table, IDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (!Rules.TryGetValue(table, out var rules))
        {
            return;
        }

        foreach (var (column, substitute) in rules)
        {
            row[column] = substitute;
        }
    }

    private static List<string> BuildOutbound()
    {
        var outbound = new List<string>(SyncCatalogue.All.Count);

        foreach (var table in SyncCatalogue.All)
        {
            if (!OwnerOnlySet.Contains(table))
            {
                outbound.Add(table);
            }
        }

        return outbound;
    }
}
