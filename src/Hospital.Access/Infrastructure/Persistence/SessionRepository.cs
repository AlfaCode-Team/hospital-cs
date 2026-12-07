using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;

namespace Hospital.Access.Infrastructure.Persistence;

/// <summary>One live session, as this node stores it.</summary>
public sealed record LocalSession
{
    public required string Id { get; init; }

    public required string UserId { get; init; }

    public required string Username { get; init; }

    public required string FullName { get; init; }

    public string? BranchId { get; init; }

    public required string ExpiresAt { get; init; }

    public required string LastSeenAt { get; init; }

    public bool MustChangePassword { get; init; }

    public IReadOnlyList<string> Roles { get; init; } = [];
}

/// <summary>
/// Sessions and the people in them — <see cref="IDatabasePort"/> only.
/// </summary>
/// <remarks>
/// <para>
/// <c>hms_sessions</c> IS ONE OF THE THREE TABLES THAT NEVER SYNC, and that is
/// what makes this the right place for a session. A login on this branch server
/// means nothing in the cloud and nothing at another branch; shipping it would be
/// moving a credential between sites for no benefit. The consequence is the one
/// that matters here: these rows survive the line going down, so the node keeps
/// authenticating all shift without reaching anything.
/// </para>
/// <para>
/// THE TOKEN IS NEVER STORED, only its SHA-256 digest — the same discipline the
/// cloud applies to the same token. So a copy of this branch's database is not a
/// set of live logins, which matters more here than it does in a data centre: the
/// branch machine is the one in a back office that can be carried out of the
/// building. The digest is looked up directly, so nothing secret is compared in
/// managed code and there is nothing to leak by timing.
/// </para>
/// <para>
/// THE USER IS READ, NEVER WRITTEN BY THIS MODULE'S OWN ACTIONS. Users arrive by
/// synchronisation (redacted) or are refreshed from a sign-in response; nothing
/// here creates, edits, deactivates or unlocks one. There is no
/// user-administration surface on a branch node, by design.
/// </para>
/// </remarks>
/// <summary>A session that is open on this node now.</summary>
public sealed record OpenSession
{
    public string Id { get; init; } = "";

    public string UserId { get; init; } = "";

    public string Username { get; init; } = "";

    public string FullName { get; init; } = "";

    /// <summary>What the client called itself at sign-in — "Triage tablet".</summary>
    public string? ClientName { get; init; }

    public string? Ip { get; init; }

    public string LastSeenAt { get; init; } = "";

    public string ExpiresAt { get; init; } = "";
}

public sealed class SessionRepository
{
    private readonly IDatabasePort _db;

    public SessionRepository(IDatabasePort db) => _db = db ?? throw new ArgumentNullException(nameof(db));

    /// <summary>The digest a token is stored under.</summary>
    public static string Digest(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>
    /// Record the user the cloud just vouched for.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WHY WRITE A USER ROW AT ALL, when synchronisation brings users down
    /// anyway: because sign-in must not depend on the pull having happened. The
    /// very first sign-in on a fresh node runs BEFORE any data has arrived, and a
    /// session pointing at a user row that is not there yet would resolve to
    /// nothing one millisecond after a successful login. So the one user who just
    /// signed in is written from the cloud's own answer about them.
    /// </para>
    /// <para>
    /// WITH AN EMPTY <c>password_hash</c>, ALWAYS. The cloud's login response
    /// does not contain the hash and this node must never hold one; the column is
    /// <c>NOT NULL</c> in the schema it inherited, so it gets the empty string,
    /// which no bcrypt comparison can ever match. The row is deliberately NOT
    /// stamped with a new revision: <c>hms_users</c> is owner-only and is never
    /// pushed, so a revision here would be a record waiting to go up for ever.
    /// </para>
    /// </remarks>
    public async Task UpsertUserAsync(
        string userId,
        string username,
        string fullName,
        string? branchId,
        bool mustChangePassword,
        IReadOnlyList<string> roles,
        string now,
        CancellationToken cancellationToken = default)
    {
        var existing = await _db.QueryOneAsync(
            "SELECT id FROM hms_users WHERE id = :id",
            new Dictionary<string, object?> { ["id"] = userId },
            cancellationToken).ConfigureAwait(false);

        var values = new Dictionary<string, object?>
        {
            ["id"] = userId,
            ["username"] = username,
            ["full_name"] = fullName,
            ["branch_id"] = branchId,
            ["must_change_password"] = mustChangePassword ? 1L : 0L,
            ["now"] = now,
        };

        if (existing is null)
        {
            await _db.ExecuteAsync(
                "INSERT INTO hms_users "
                + "(id, username, password_hash, full_name, is_active, must_change_password, "
                + " branch_id, rev, is_voided, created_at, updated_at) "
                + "VALUES (:id, :username, '', :full_name, 1, :must_change_password, "
                + " :branch_id, 0, 0, :now, :now)",
                values,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _db.ExecuteAsync(
                "UPDATE hms_users SET username = :username, full_name = :full_name, "
                + "branch_id = :branch_id, must_change_password = :must_change_password, "
                + "is_active = 1, password_hash = '', updated_at = :now WHERE id = :id",
                values,
                cancellationToken).ConfigureAwait(false);
        }

        await ReplaceRolesAsync(userId, branchId, roles, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// This user's roles, as the cloud just stated them.
    /// </summary>
    /// <remarks>
    /// REPLACED WHOLESALE, not merged. A role REMOVED in the cloud is the change
    /// that matters: merging would leave a revoked role in place on this node for
    /// as long as the row survived, which is the one direction an access list must
    /// never fail in.
    /// </remarks>
    private async Task ReplaceRolesAsync(
        string userId,
        string? branchId,
        IReadOnlyList<string> roles,
        string now,
        CancellationToken cancellationToken)
    {
        await _db.ExecuteAsync(
            "DELETE FROM hms_user_roles WHERE user_id = :user",
            new Dictionary<string, object?> { ["user"] = userId },
            cancellationToken).ConfigureAwait(false);

        foreach (var role in roles)
        {
            if (role.Length == 0)
            {
                continue;
            }

            await _db.ExecuteAsync(
                "INSERT INTO hms_user_roles (id, user_id, role, branch_id, rev, is_voided, created_at, updated_at) "
                + "VALUES (:id, :user, :role, :branch, 0, 0, :now, :now)",
                new Dictionary<string, object?>
                {
                    ["id"] = Guid.NewGuid().ToString(),
                    ["user"] = userId,
                    ["role"] = role,
                    ["branch"] = branchId,
                    ["now"] = now,
                },
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Open a session for a token this node did not mint.
    /// </summary>
    /// <remarks>
    /// <para>
    /// IDEMPOTENT, BECAUSE <c>token_hash</c> IS UNIQUE AND A TOKEN CAN ARRIVE
    /// TWICE. A bare INSERT here failed with a raw SQLite constraint error — a
    /// 500 reading "UNIQUE constraint failed: hms_sessions.token_hash" handed to
    /// somebody trying to sign in. The cloud mints a fresh token per sign-in, so
    /// this is not the common path; it is the retried one — a client that replays
    /// a login it never saw the answer to, or a cloud that returns a cached
    /// response. Everywhere else in this node a repeated act is an update of what
    /// it already created (SYNC-5), and a session is no different.
    /// </para>
    /// <para>
    /// THE EXISTING ROW KEEPS ITS ID. The id is what <c>TouchAsync</c> addresses
    /// and what a session list shows; replacing it would orphan nothing but would
    /// make one continuous session look like two.
    /// </para>
    /// </remarks>
    public async Task OpenAsync(
        string sessionId,
        string userId,
        string token,
        string? clientName,
        string? branchId,
        string expiresAt,
        string now,
        CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, object?>
        {
            ["id"] = sessionId,
            ["user"] = userId,
            ["hash"] = Digest(token),
            ["client"] = clientName,
            ["expires"] = expiresAt,
            ["branch"] = branchId,
            ["now"] = now,
        };

        var existing = await _db.QueryOneAsync(
            "SELECT id FROM hms_sessions WHERE token_hash = :hash",
            new Dictionary<string, object?> { ["hash"] = values["hash"] },
            cancellationToken).ConfigureAwait(false);

        if (existing is not null)
        {
            // Revived as well as refreshed: `ended_at` is cleared, so re-presenting
            // a token after a sign-out that the client never registered works
            // rather than failing in a way nobody could diagnose.
            await _db.ExecuteAsync(
                "UPDATE hms_sessions SET user_id = :user, client_name = :client, "
                + "last_seen_at = :now, expires_at = :expires, ended_at = NULL, "
                + "branch_id = :branch, is_voided = 0, updated_at = :now, updated_by = :user "
                + "WHERE token_hash = :hash",
                values,
                cancellationToken).ConfigureAwait(false);

            return;
        }

        await _db.ExecuteAsync(
            "INSERT INTO hms_sessions "
            + "(id, user_id, token_hash, client_name, last_seen_at, expires_at, "
            + " branch_id, rev, device_id, is_voided, created_at, created_by, updated_at, updated_by) "
            + "VALUES (:id, :user, :hash, :client, :now, :expires, "
            + " :branch, 0, :client, 0, :now, :user, :now, :user)",
            values,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The session a token names, if it is live and unexpired.
    /// </summary>
    /// <remarks>
    /// EXPIRY IS COMPARED IN SQL, AS A STRING, which works because every stamp in
    /// this schema is written by <see cref="LocalStore.Stamp"/> in one UTC format
    /// that sorts lexicographically in the same order it sorts chronologically. A
    /// row read and then compared in managed code would be the same answer with an
    /// extra round trip.
    /// </remarks>
    public async Task<LocalSession?> FindAsync(
        string token,
        string now,
        CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            "SELECT s.id AS session_id, s.user_id, s.expires_at, s.last_seen_at, s.branch_id, "
            + "       u.username, u.full_name, u.must_change_password "
            + "FROM hms_sessions s "
            + "JOIN hms_users u ON u.id = s.user_id "
            + "WHERE s.token_hash = :hash "
            + "  AND s.ended_at IS NULL "
            + "  AND s.is_voided = 0 "
            + "  AND s.expires_at > :now "
            // A member of staff deactivated in the cloud stops working here as
            // soon as that row comes down, without anybody ending the session.
            + "  AND u.is_active = 1 "
            + "  AND u.is_voided = 0",
            new Dictionary<string, object?>
            {
                ["hash"] = Digest(token),
                ["now"] = now,
            },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var userId = row.Field<string>("user_id") ?? "";

        return new LocalSession
        {
            Id = row.Field<string>("session_id") ?? "",
            UserId = userId,
            Username = row.Field<string>("username") ?? "",
            FullName = row.Field<string>("full_name") ?? "",
            BranchId = row.Field<string>("branch_id"),
            ExpiresAt = row.Field<string>("expires_at") ?? "",
            LastSeenAt = row.Field<string>("last_seen_at") ?? "",
            MustChangePassword = row.Field<long>("must_change_password") != 0,
            Roles = await RolesOfAsync(userId, cancellationToken).ConfigureAwait(false),
        };
    }

    /// <summary>Slide the idle window forward.</summary>
    public Task TouchAsync(
        string sessionId,
        string now,
        string expiresAt,
        CancellationToken cancellationToken = default) =>
        _db.ExecuteAsync(
            "UPDATE hms_sessions SET last_seen_at = :now, expires_at = :expires, updated_at = :now "
            + "WHERE id = :id",
            new Dictionary<string, object?>
            {
                ["id"] = sessionId,
                ["now"] = now,
                ["expires"] = expiresAt,
            },
            cancellationToken);

    /// <summary>End a session. A token nobody holds is not an error.</summary>
    public Task EndAsync(string token, string now, CancellationToken cancellationToken = default) =>
        _db.ExecuteAsync(
            "UPDATE hms_sessions SET ended_at = :now, updated_at = :now "
            + "WHERE token_hash = :hash AND ended_at IS NULL",
            new Dictionary<string, object?>
            {
                ["hash"] = Digest(token),
                ["now"] = now,
            },
            cancellationToken);

    /// <summary>
    /// Who is signed in on this node right now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// LIVE ONLY — not ended, not expired. A list that included yesterday's
    /// sessions would be a list of everybody who has ever used the machine,
    /// which answers a different question and buries this one.
    /// </para>
    /// <para>
    /// NO TOKEN AND NO DIGEST LEAVES THIS METHOD. The digest is what the node
    /// stores INSTEAD of the token, and handing it to a screen would make it a
    /// credential that travels. The id is enough to end a session.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<OpenSession>> OpenSessionsAsync(
        string now,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            "SELECT s.id, s.user_id, s.client_name, s.ip, s.last_seen_at, s.expires_at, "
            + "u.username, u.full_name "
            + "FROM hms_sessions s LEFT JOIN hms_users u ON u.id = s.user_id "
            + "WHERE s.ended_at IS NULL AND s.is_voided = 0 AND s.expires_at > :now "
            + "ORDER BY s.last_seen_at DESC LIMIT 50",
            new Dictionary<string, object?>(1) { ["now"] = now },
            cancellationToken).ConfigureAwait(false);

        var open = new List<OpenSession>(rows.Count);

        foreach (var row in rows)
        {
            open.Add(new OpenSession
            {
                Id = row.Field<string>("id") ?? "",
                UserId = row.Field<string>("user_id") ?? "",
                Username = row.Field<string>("username") ?? "",
                FullName = row.Field<string>("full_name") ?? "",
                ClientName = row.Has("client_name") ? row.Field<string>("client_name") : null,
                Ip = row.Has("ip") ? row.Field<string>("ip") : null,
                LastSeenAt = row.Field<string>("last_seen_at") ?? "",
                ExpiresAt = row.Field<string>("expires_at") ?? "",
            });
        }

        return open;
    }

    /// <summary>
    /// End one session by its id.
    /// </summary>
    /// <remarks>
    /// BY ID, BECAUSE THE CALLER HAS NO TOKEN. <see cref="EndAsync"/> ends the
    /// caller's OWN session from the token they are holding; this is somebody
    /// signing another person's session out, and they could not have the token
    /// — that is the point of storing only its digest.
    /// </remarks>
    public Task<int> EndByIdAsync(string id, string now, CancellationToken cancellationToken = default) =>
        _db.ExecuteAsync(
            "UPDATE hms_sessions SET ended_at = :now, updated_at = :now "
            + "WHERE id = :id AND ended_at IS NULL",
            new Dictionary<string, object?>(2) { ["id"] = id, ["now"] = now },
            cancellationToken);

    public async Task<IReadOnlyList<string>> RolesOfAsync(
        string userId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            "SELECT role FROM hms_user_roles WHERE user_id = :user AND is_voided = 0 ORDER BY role ASC",
            new Dictionary<string, object?> { ["user"] = userId },
            cancellationToken).ConfigureAwait(false);

        var roles = new List<string>(rows.Count);

        foreach (var row in rows)
        {
            if (row.Field<string>("role") is { Length: > 0 } role)
            {
                roles.Add(role);
            }
        }

        return roles;
    }
}
