using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Security;

namespace Hospital.Data.Policy;

/// <summary>
/// Who is doing this.
/// </summary>
/// <remarks>
/// <para>
/// ONE PARAMETER INSTEAD OF THREE. Every service method used to take a
/// <c>string? userId</c>, and the two that needed them also took
/// <c>IReadOnlyCollection&lt;string&gt;? roles</c> — so adding a permission
/// check meant adding a third to every signature, and the audit trail had
/// nowhere to get a username from and was writing null. Those three facts
/// always travel together and always come from the same place.
/// </para>
/// <para>
/// THE MISSING-IDENTITY CASE IS NAMED, NOT DEFAULTED. <see cref="Guest"/> is
/// somebody not signed in and holds no roles; <see cref="System"/> is the node
/// itself — the sync timer, the <c>check</c> verb — and is allowed everything.
/// Writing those as two distinct things is what stops "no identity" quietly
/// becoming "permitted", which is the shape the hole takes every time.
/// </para>
/// </remarks>
public sealed record Caller
{
    /// <summary>Null for somebody not signed in — <c>created_by</c> is nullable and null is what it means.</summary>
    public string? UserId { get; init; }

    /// <summary>For the audit line, which reads better with a name than an id.</summary>
    public string? Username { get; init; }

    public IReadOnlyCollection<string> Roles { get; init; } = [];

    /// <summary>The node acting on its own behalf. See <see cref="System"/>.</summary>
    public bool IsSystem { get; init; }

    /// <summary>Nobody signed in: an author of null and no roles at all.</summary>
    public static readonly Caller Guest = new();

    /// <summary>
    /// The node itself.
    /// </summary>
    /// <remarks>
    /// USE IT ONLY WHERE THERE IS GENUINELY NO PERSON: the sync timer, a
    /// start-up check, a test that is not testing permissions. Reaching for it
    /// to make a failing permission check pass is how a permission system stops
    /// meaning anything.
    /// </remarks>
    public static readonly Caller System = new() { IsSystem = true, Username = "node" };

    /// <summary>
    /// The caller behind a request.
    /// </summary>
    /// <remarks>
    /// AN UNAUTHENTICATED IDENTITY IS A GUEST, not a partially trusted user. The
    /// kernel hands a controller whatever it resolved; a token that failed to
    /// resolve arrives as an identity with <c>IsAuthenticated</c> false, and
    /// taking its roles would be trusting a session the node has already
    /// rejected.
    /// </remarks>
    public static Caller Of(Identity? identity) =>
        identity is { IsAuthenticated: true }
            ? new Caller
            {
                UserId = identity.UserId,

                // EMPTY BECOMES NULL. The kernel's Identity defaults these to
                // "" rather than null, and an empty string in an audit line's
                // username column reads as a user whose name is blank.
                Username = string.IsNullOrWhiteSpace(identity.Username)
                    ? (string.IsNullOrWhiteSpace(identity.FullName) ? null : identity.FullName)
                    : identity.Username,
                Roles = identity.Roles,
            }
            : Guest;
}

/// <summary>
/// Turns a <see cref="Caller"/> into a <see cref="Permit"/>.
/// </summary>
/// <remarks>
/// <para>
/// THE ONE THING A SERVICE TAKES, so that reading the temporary grants out of
/// <c>hms_access_grants</c> does not make every service depend on a repository
/// it has no other use for. The roles alone would be enough for the matrix; the
/// grants are what make SRS 3.4's "temporary access, with an expiry and a
/// reason" work.
/// </para>
/// <para>
/// A LOOKUP PER ACTION, AND DELIBERATELY NOT CACHED. The table is tiny — a
/// hospital has a handful of live grants at most — the database is a local file,
/// and the alternative is a cache whose staleness window is exactly the thing an
/// expiry is for. A grant revoked at ten past two must not last until a process
/// restarts.
/// </para>
/// </remarks>
public interface IPermits
{
    /// <summary>What this caller may do, matrix plus live grants.</summary>
    Task<Permit> ForAsync(Caller caller, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IPermits"/>
/// <remarks>
/// AN INTERFACE, AND THE REASON IS THE CONTAINER. Three modules need this —
/// clinical, access and sync — and each of them used to bind its own copy with
/// <c>BindInternal&lt;Permits&gt;</c>. The kernel's ModuleContainer keeps ONE
/// owner per type, so the last module to register owned it and the other two
/// got a ScopeViolationException the moment they resolved it: measured, on
/// <c>sync.status</c>, as "Cannot resolve internal Permits from scope
/// [sync.offline]". Every unit test passed throughout, because each one built
/// the service by hand.
///
/// It is stateless and reads a local file, so it belongs in the
/// application-lifetime container — and <c>PortBinder.Bind</c> refuses a
/// concrete type on purpose. Hence the contract.
/// </remarks>
public sealed class Permits : IPermits
{
    private readonly GrantStore _grants;

    public Permits(GrantStore grants) => _grants = grants ?? throw new ArgumentNullException(nameof(grants));

    public async Task<Permit> ForAsync(Caller caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        if (caller.IsSystem)
        {
            return Permit.AsSystem();
        }

        var lent = await _grants.ForUserAsync(caller.UserId, cancellationToken).ConfigureAwait(false);

        return Permit.For(caller.Roles, lent);
    }
}
