using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data.Policy;

/// <summary>
/// "May this person do this?" — the node's half of SRS 3.2.
/// </summary>
/// <remarks>
/// <para>
/// IT IS ASKED IN THE SERVICE LAYER, exactly where the cloud asks it
/// (<c>HospitalContext::assertCan()</c>, first line of every mutating method).
/// A controller could check instead and it would be wrong in the way that
/// matters: a second caller — the <c>check</c> command, a later screen, a job —
/// reaches the service and not the controller, and an unguarded path is
/// indistinguishable from a guarded one until somebody uses it.
/// </para>
/// <para>
/// A NULL IDENTITY IS NOT A SUPERUSER. The node dispatches some actions with no
/// identity at all — the <c>check</c> verb, the tests — and the temptation is to
/// let those through. What that produces is a permission system with a hole
/// whose shape is "however the caller arrived", which is the hole every audit
/// finds. So an unauthenticated caller holds no roles and is refused anything
/// the matrix does not give to nobody, and the places that legitimately act
/// without a person say so with <see cref="AsSystem"/>.
/// </para>
/// </remarks>
public sealed class Permit
{
    private readonly IReadOnlyCollection<string> _roles;
    private readonly IReadOnlyDictionary<string, Grant> _granted;
    private readonly bool _system;

    private Permit(
        IReadOnlyCollection<string>? roles,
        IReadOnlyDictionary<string, Grant>? granted,
        bool system)
    {
        _roles = roles ?? [];
        _granted = granted ?? new Dictionary<string, Grant>(0, StringComparer.Ordinal);
        _system = system;
    }

    /// <summary>What somebody holding these roles may do.</summary>
    public static Permit For(
        IReadOnlyCollection<string>? roles,
        IReadOnlyDictionary<string, Grant>? temporaryGrants = null) =>
        new(roles, temporaryGrants, system: false);

    /// <summary>
    /// The node acting on its own behalf.
    /// </summary>
    /// <remarks>
    /// FOR THE SYNC TIMER AND THE SCHEMA, AND SAID OUT LOUD. Those act with no
    /// person present and must not be refused; naming the case is what stops it
    /// becoming "a null identity means yes".
    /// </remarks>
    public static Permit AsSystem() => new(null, null, system: true);

    public IReadOnlyCollection<string> Roles => _roles;

    /// <summary>The grant this person holds for a module, temporary ones included.</summary>
    public Grant GrantFor(string module)
    {
        if (_system)
        {
            return Grant.Of(AccessLevel.All, Scope.Global);
        }

        var grant = PermissionMatrix.ForRoles(_roles, module);

        // A TEMPORARY GRANT WIDENS, NEVER NARROWS — hms_access_grants exists so
        // an administrator can lend somebody a module for an afternoon (3.4's
        // "temporary access, with an expiry and a reason"). Narrowing through it
        // would be a way to take away what a role gives, which belongs in the
        // cloud's role assignment and not in a grant with an expiry on it.
        return _granted.TryGetValue(module, out var lent) ? grant.WidenedBy(lent) : grant;
    }

    public bool May(string module, string level) => GrantFor(module).Allows(level);

    /// <summary>
    /// Refuse unless this person may.
    /// </summary>
    /// <remarks>
    /// THE MESSAGE NAMES THE MODULE AND NOT THE ROLE NEEDED. "You need the
    /// cashier role" is an instruction to go and get one; a hospital's answer to
    /// that question is an administrator's, and the screen should send them to a
    /// person rather than to a role name they may then ask to be given.
    /// </remarks>
    public void Require(string module, string level)
    {
        if (May(module, level))
        {
            return;
        }

        var held = GrantFor(module);

        throw new ServiceException(
            "access.not_permitted",
            held.Denied
                ? $"You do not have access to {Readable(module)} on this node. "
                    + "Ask an administrator if you need it."
                : $"You may view {Readable(module)} but not change it. "
                    + "Ask an administrator if you need to.",
            layer: "service.hospital.access",
            status: ActionStatus.Forbidden,
            context: new Dictionary<string, object?>(3)
            {
                ["module"] = module,
                ["needed"] = level,
                ["held"] = held.Level,
            });
    }

    /// <summary>Everything this person may reach, for the console's menu.</summary>
    public IReadOnlyDictionary<string, Grant> Describe()
    {
        if (_system)
        {
            var all = new Dictionary<string, Grant>(PermissionMatrix.Modules.Count, StringComparer.Ordinal);

            foreach (var module in PermissionMatrix.Modules)
            {
                all[module] = Grant.Of(AccessLevel.All, Scope.Global);
            }

            return all;
        }

        var described = new Dictionary<string, Grant>(StringComparer.Ordinal);

        foreach (var module in PermissionMatrix.Modules)
        {
            var grant = GrantFor(module);

            if (!grant.Denied)
            {
                described[module] = grant;
            }
        }

        return described;
    }

    /// <summary>A module name as a sentence uses it.</summary>
    private static string Readable(string module) => module switch
    {
        "pos" => "the pharmacy till",
        "lab" => "the laboratory",
        "admin" => "administration",
        "inpatient" => "the ward",
        "debts" => "patient debts",
        "sync" => "synchronisation",
        _ => module.Replace('_', ' '),
    };
}

/// <summary>
/// The temporary grants of SRS 3.4, read from <c>hms_access_grants</c>.
/// </summary>
/// <remarks>
/// <para>
/// READ-ONLY ON THIS NODE, AND THAT IS NOT AN OVERSIGHT. The table is
/// branch-owned in <c>SyncCatalogue</c> — pushed up, never written down — so a
/// grant an administrator makes in the cloud does not reach a branch at all.
/// Lending somebody a module is therefore a local act, and the screen for it
/// belongs with the rest of the administration module. Until that exists, this
/// honours any grant that is in the table: one written by an older build, or by
/// a sibling branch, or by whatever adds that screen.
/// </para>
/// <para>
/// EXPIRY IS CHECKED HERE AND NOT IN SQL. <c>expires_at</c> is a string in this
/// schema and comparing it as one works, but the comparison that matters is
/// against the SAME clock everything else on this node uses — the injectable
/// one, which a test can move.
/// </para>
/// </remarks>
public sealed class GrantStore
{
    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;

    public GrantStore(IDatabasePort db, IClockPort clock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Every live grant for one user, widened per module.</summary>
    public async Task<IReadOnlyDictionary<string, Grant>> ForUserAsync(
        string? userId,
        CancellationToken cancellationToken = default)
    {
        var grants = new Dictionary<string, Grant>(StringComparer.Ordinal);

        if (string.IsNullOrEmpty(userId))
        {
            return grants;
        }

        var rows = await _db.QueryAsync(
            """
            SELECT module, level, expires_at
            FROM hms_access_grants
            WHERE user_id = :user AND is_voided = 0 AND revoked_at IS NULL
            """,
            new Dictionary<string, object?> { ["user"] = userId },
            cancellationToken).ConfigureAwait(false);

        var now = LocalStore.Stamp(_clock.UtcNow);

        foreach (var row in rows)
        {
            var module = row.Field<string>("module");
            var expires = row.Field<string>("expires_at");

            if (string.IsNullOrEmpty(module))
            {
                continue;
            }

            // EXPIRED IS SKIPPED SILENTLY. A grant that ran out is not an error
            // and not a warning: it is the mechanism working.
            if (expires is { Length: > 0 } && string.CompareOrdinal(expires, now) <= 0)
            {
                continue;
            }

            string level;

            try
            {
                level = AccessLevel.Parse(row.Field<string>("level"));
            }
            catch (DomainException)
            {
                // A LEVEL THIS BUILD DOES NOT KNOW GRANTS NOTHING. The row
                // arrived from somewhere else; refusing to understand it is
                // safer than guessing which way to round.
                continue;
            }

            var grant = Grant.Of(level);

            grants[module] = grants.TryGetValue(module, out var existing)
                ? existing.WidenedBy(grant)
                : grant;
        }

        return grants;
    }
}
