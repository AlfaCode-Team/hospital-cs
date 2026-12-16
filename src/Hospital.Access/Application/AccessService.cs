using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Access.Api.Contracts;
using Hospital.Access.Infrastructure;
using Hospital.Access.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;
using Hospital.Sync.Api.Contracts;

namespace Hospital.Access.Application;

/// <summary>What this module reads from configuration.</summary>
public sealed record AccessSettings
{
    public required string BranchId { get; init; }

    public required string BranchCode { get; init; }

    /// <summary>The cloud's base URL. Empty means nobody can sign in here.</summary>
    public string PeerUrl { get; init; } = "";

    public bool AllowInsecure { get; init; }

    /// <summary>Minutes of inactivity before a session goes cold — SRS 3.4's default is 15.</summary>
    public int IdleTimeoutMinutes { get; init; } = 15;

    /// <summary>
    /// How many exchanges a FIRST sign-in will wait through to fill an empty node.
    /// </summary>
    /// <remarks>
    /// Generous on purpose. A first hydration moves a hospital's whole dataset at
    /// the batch size, and a budget that runs out leaves a node that looks signed
    /// in and is missing its medicine list. The timer picks up whatever is left, so
    /// the only cost of a high ceiling is how long the first sign-in takes.
    /// </remarks>
    public int FirstSyncRounds { get; init; } = 500;

    public bool PeerConfigured => PeerUrl.Length > 0;
}

/// <summary>
/// Sign-in, sessions, and the download that makes a node useful.
/// </summary>
/// <remarks>
/// <para>
/// THE ORDER OF THE THREE STEPS IS THE DESIGN, so it is worth stating why:
/// </para>
/// <para>
/// 1. THE CLOUD VERIFIES THE PASSWORD. Always, with no local fallback and no
///    cached credential. There is no code path in this type that can accept a
///    password without a round trip, which is the only way such a promise holds —
///    a fallback that exists "for emergencies" is the path every outage takes.
/// </para>
/// <para>
/// 2. THE DATA COMES DOWN. On a node that has never pulled, sign-in does not
///    return until the branch's dataset is here, and a failure FAILS THE SIGN-IN:
///    a console signed in against eighty empty tables cannot register a patient
///    and would report the emptiness as "no medicines configured" rather than as
///    the download that did not happen. On a node that already holds data, the
///    top-up is best-effort and its errors are reported alongside a successful
///    sign-in — the shift must start.
/// </para>
/// <para>
/// 3. THE SESSION IS WRITTEN LOCALLY. Only now, and only if the first two
///    succeeded, so a half-finished sign-in leaves no usable token behind.
/// </para>
/// <para>
/// THIS NODE IS A TENANT NODE AND NOTHING MORE. There is no action here to create
/// a user, change anyone's password, assign a role, unlock an account, edit
/// settings or administer a branch. Each of those is the cloud's, and each is
/// absent deliberately rather than pending: a branch replica holds no password
/// hash to change (see <c>SyncRedaction</c>), and a second place to edit a role
/// would be a second answer to who may do what.
/// </para>
/// </remarks>
public sealed class AccessService : IAccessService
{
    private readonly SessionRepository _sessions;
    private readonly NodeState _state;
    private readonly ISyncService _sync;
    private readonly IClockPort _clock;
    private readonly IPermits _permits;
    private readonly AccessSettings _settings;
    private readonly ILoggerPort? _logger;
    private readonly Func<CloudIdentity>? _cloudFactory;

    /// <summary>
    /// The audit trail, when the node wired one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SIGN-IN IS THE ONE ACT THE FALLBACK STAGE CANNOT CATCH. Every other write
    /// runs as a known user, so <see cref="AuditFallbackStage"/> can attribute it.
    /// The login route is unguarded by definition — there is no identity until it
    /// succeeds — and the person it concerns is named in the request rather than on
    /// the session, so these three lines are written by hand.
    /// </para>
    /// <para>
    /// OPTIONAL, LIKE THE LOGGER. Every test in the suite builds this service
    /// directly; a required parameter would have meant editing all of them to assert
    /// nothing new. A null trail writes no lines and changes no behaviour, which is
    /// what a unit test of sign-in wants.
    /// </para>
    /// </remarks>
    private readonly AuditTrail? _audit;

    /// <summary>
    /// How stale a session's <c>last_seen_at</c> may get before it is rewritten.
    /// </summary>
    /// <remarks>
    /// THE IDLE WINDOW SLIDES, BUT NOT ON EVERY REQUEST. A console polling queues
    /// and a dashboard makes several authenticated calls per screen; touching the
    /// row on each one turns every read in the hospital into a write. Throttling
    /// cannot shorten anybody's session — a touch happens whenever a minute has
    /// passed, so the window is always at least as long as it claims.
    /// </remarks>
    private static readonly TimeSpan TouchAfter = TimeSpan.FromMinutes(1);

    public AccessService(
        SessionRepository sessions,
        NodeState state,
        ISyncService sync,
        IClockPort clock,
        IPermits permits,
        AccessSettings settings,
        ILoggerPort? logger = null,
        Func<CloudIdentity>? cloudFactory = null,
        AuditTrail? audit = null)
    {
        _audit = audit;

        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _permits = permits ?? throw new ArgumentNullException(nameof(permits));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger;

        // Injectable so the tests can drive a fake cloud over a message handler
        // rather than a socket. Built per sign-in by default: a node moves
        // between networks, and a client held for the process lifetime never
        // notices a DNS change.
        _cloudFactory = cloudFactory;
    }

    /// <inheritdoc />
    public async Task<LoginResult> LoginAsync(
        LoginRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_settings.PeerConfigured)
        {
            throw new ServiceException(
                "access.peer.unconfigured",
                "This node has not been paired with a hospital cloud yet, so nobody can sign in here. "
                + "Set HMS_SYNC_PEER_URL and HMS_SYNC_KEY and restart it.",
                layer: "service.hospital.access",
                status: ActionStatus.Unavailable);
        }

        var username = request.Username.Trim();

        // ── 1. The cloud decides ──────────────────────────────────────────────
        CloudSession session;

        try
        {
            using var cloud = _cloudFactory is null
                ? new CloudIdentity(_settings.PeerUrl, _settings.AllowInsecure)
                : _cloudFactory();

            session = await cloud.SignInAsync(
                username,
                request.Password,
                request.ClientName.Length > 0
                    ? request.ClientName
                    : $"hkm-hospital-node/{_settings.BranchCode}",
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A REFUSED SIGN-IN IS THE LINE WORTH HAVING. Repeated failures against
            // one username on one branch machine is what somebody reviewing the log
            // is looking for, and it is the only trace of an attempt that left no
            // session behind. The exception is re-thrown untouched: the caller's
            // 401 and its message are not this method's to change.
            //
            // NO USER ID, BECAUSE THERE IS NONE. Nobody signed in, so there is
            // nobody to attribute it to; the username as TYPED is the evidence, and
            // it goes in the details rather than the username column so that a
            // mistyped or invented name cannot be mistaken for a known account.
            await RecordAsync(
                "login.failed",
                userId: null,
                username: null,
                details: new Dictionary<string, object?>(3, StringComparer.Ordinal)
                {
                    ["attempted"] = username,
                    ["client"] = request.ClientName.Length > 0 ? request.ClientName : null,
                    ["reason"] = e.Message,
                },
                cancellationToken).ConfigureAwait(false);

            throw;
        }

        // ── 2. Bring the tenant down ──────────────────────────────────────────
        var hydration = await HydrateAsync(cancellationToken).ConfigureAwait(false);

        // ── 3. Only now is there a session ────────────────────────────────────
        var now = _clock.UtcNow;
        var stamp = LocalStore.Stamp(now);
        var expires = LocalStore.Stamp(now.AddMinutes(Math.Max(1, _settings.IdleTimeoutMinutes)));

        var userId = session.UserId;

        if (userId.Length == 0)
        {
            throw new GatewayException(
                "The cloud accepted the sign-in but did not say who signed in.",
                layer: "gateway.hospital.identity");
        }

        await _sessions.UpsertUserAsync(
            userId,
            session.Username.Length > 0 ? session.Username : username,
            session.FullName,
            session.BranchId ?? _settings.BranchId,
            session.MustChangePassword,
            session.Roles,
            stamp,
            cancellationToken).ConfigureAwait(false);

        await _sessions.OpenAsync(
            Guid.NewGuid().ToString(),
            userId,
            session.Token,
            request.ClientName.Length > 0 ? request.ClientName : null,
            session.BranchId ?? _settings.BranchId,
            expires,
            stamp,
            cancellationToken).ConfigureAwait(false);

        // AFTER THE SESSION EXISTS, NOT AFTER THE CLOUD SAID YES. Between those two
        // points the hydration can fail and this method can still throw, and a
        // "signed in" line for a sign-in that did not finish is a line that makes
        // the log wrong. From here the session is in the table and the person is in.
        await RecordAsync(
            "login.success",
            userId,
            session.Username.Length > 0 ? session.Username : username,
            new Dictionary<string, object?>(2, StringComparer.Ordinal)
            {
                ["client"] = request.ClientName.Length > 0 ? request.ClientName : null,
                ["idleMinutes"] = Math.Max(1, _settings.IdleTimeoutMinutes),
            },
            cancellationToken).ConfigureAwait(false);

        // ── THIS COMPUTER'S CLOCK ─────────────────────────────────────────────
        //
        // MEASURED HERE BECAUSE SIGN-IN IS THE ONE CALL THAT ALWAYS REACHES THE
        // CLOUD. Every row written on this node is stamped from the local clock,
        // and a machine set hours out writes hours-wrong clinical times while
        // everything else — including synchronisation, which counts revisions
        // rather than seconds — works perfectly. The cloud's Date header is a
        // free second opinion, and the start of a shift is when somebody is
        // present to act on it.
        var clockWarning = await CheckClockAsync(session, cancellationToken).ConfigureAwait(false);

        _logger?.Log(
            LogLevel.Notice,
            "access.signed_in",
            new Dictionary<string, object?>(5)
            {
                ["username"] = session.Username.Length > 0 ? session.Username : username,
                ["firstSync"] = hydration.WasFirstSync,
                ["pulled"] = hydration.Pulled,
                ["syncErrors"] = hydration.Errors.Count,
                ["clock"] = clockWarning is null ? "ok" : "out",
            });

        return new LoginResult
        {
            // THE CLOUD'S TOKEN, PASSED THROUGH. One token the holder can present
            // to either end, and this node stores only its digest. Minting a
            // second one here would leave a client holding two tokens with
            // different lifetimes and no way to tell which had expired.
            Token = session.Token,
            ExpiresAt = expires,
            User = new SignedInUser
            {
                UserId = userId,
                Username = session.Username.Length > 0 ? session.Username : username,
                FullName = session.FullName,
                BranchId = session.BranchId ?? _settings.BranchId,
                BranchCode = session.BranchCode.Length > 0 ? session.BranchCode : _settings.BranchCode,
                Roles = session.Roles,
                MustChangePassword = session.MustChangePassword,
                Permissions = Allowed(session.Roles),
            },
            Settings = session.Settings,
            Branch = session.Branch,
            Sync = hydration,
            ClockWarning = clockWarning,
            ClockSkewSeconds = session.CloudTime is null
                ? null
                : Math.Round(ClockCheck.SkewSeconds(session.CloudTime.Value, _clock.UtcNow), 1),
        };
    }

    /// <summary>
    /// Compare this machine's clock with the cloud's, keep the answer, and
    /// return the sentence to show — or null when it is close enough.
    /// </summary>
    /// <remarks>
    /// IT NEVER FAILS THE SIGN-IN. A problem writing the measurement down, or a
    /// cloud that sent no Date header, must not stop a shift starting: the whole
    /// point of this is that a wrong clock is a warning, and a warning that can
    /// refuse a login is not a warning.
    /// </remarks>
    private async Task<string?> CheckClockAsync(CloudSession session, CancellationToken cancellationToken)
    {
        if (session.CloudTime is null)
        {
            return null;
        }

        var skew = ClockCheck.SkewSeconds(session.CloudTime.Value, _clock.UtcNow);

        try
        {
            await _state
                .SetNumberAsync(NodeState.ClockSkewSeconds, skew, cancellationToken)
                .ConfigureAwait(false);

            await _state
                .SetAsync(NodeState.ClockCheckedAt, LocalStore.Stamp(_clock.UtcNow), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger?.Log(
                LogLevel.Warning,
                "hospital.clock_note_lost",
                new Dictionary<string, object?>(1) { ["error"] = e.Message });
        }

        if (!ClockCheck.IsWorthSaying(skew))
        {
            return null;
        }

        _logger?.Log(
            ClockCheck.IsSevere(skew) ? LogLevel.Error : LogLevel.Warning,
            "hospital.clock_out_of_step",
            ClockCheck.Facts(skew, session.CloudTime.Value));

        return ClockCheck.Explain(skew);
    }

    /// <inheritdoc />
    public async Task<SignedInUser?> ResolveAsync(
        string token,
        bool slide = true,
        CancellationToken cancellationToken = default)
    {
        // A token of the wrong shape is a malformed client, not a lookup. The
        // cloud mints 32 random bytes as lower-case hex; anything else cannot be
        // in the table and must not cost a query.
        if (!LooksLikeToken(token))
        {
            return null;
        }

        var now = _clock.UtcNow;
        var stamp = LocalStore.Stamp(now);

        var session = await _sessions.FindAsync(token, stamp, cancellationToken).ConfigureAwait(false);

        if (session is null)
        {
            return null;
        }

        // A REQUEST THE SOFTWARE MADE ON ITS OWN DOES NOT SLIDE THE WINDOW, and
        // nothing else about it changes: it still resolves, still answers, still
        // fails once the session has expired. Without this the console's own
        // twenty-second poll held every session open indefinitely, so the
        // fifteen-minute timeout only ever fired on a closed browser.
        if (slide && ShouldTouch(session.LastSeenAt, now))
        {
            await _sessions.TouchAsync(
                session.Id,
                stamp,
                LocalStore.Stamp(now.AddMinutes(Math.Max(1, _settings.IdleTimeoutMinutes))),
                cancellationToken).ConfigureAwait(false);
        }

        return new SignedInUser
        {
            UserId = session.UserId,
            Username = session.Username,
            FullName = session.FullName,
            BranchId = session.BranchId,
            BranchCode = _settings.BranchCode,
            Roles = session.Roles,
            MustChangePassword = session.MustChangePassword,
            Permissions = Allowed(session.Roles),
        };
    }

    /// <summary>
    /// The matrix for one person, flattened to module → level.
    /// </summary>
    /// <remarks>
    /// THE SCOPE IS LEFT OUT ON PURPOSE. A level answers the only question the
    /// console asks — draw this control or not — whereas a scope ("your own
    /// shift", "this branch") is a filter the SERVER applies to the rows it
    /// returns. Sending it would invite a client to filter, and a client-side
    /// scope filter is a list that looks complete and is not.
    /// </remarks>
    private static Dictionary<string, string> Allowed(IReadOnlyCollection<string> roles)
    {
        var described = PermissionMatrix.Describe(roles);
        var flat = new Dictionary<string, string>(described.Count, StringComparer.Ordinal);

        foreach (var (module, grant) in described)
        {
            flat[module] = grant.Level;
        }

        return flat;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<OpenSessionDto>> SessionsAsync(
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        // 'admin' IS THE MATRIX'S ROW FOR THIS, at View. Seeing who else is
        // signed in on the machine in front of you is administration of the
        // branch, which SRS 3.2 gives to the owner and the administrator —
        // and a cell of '' for everybody else, so a clerk cannot enumerate
        // the staff who have used this terminal.
        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("admin", AccessLevel.View);

        var open = await _sessions
            .OpenSessionsAsync(LocalStore.Stamp(_clock.UtcNow), cancellationToken)
            .ConfigureAwait(false);

        var list = new List<OpenSessionDto>(open.Count);

        foreach (var session in open)
        {
            list.Add(new OpenSessionDto
            {
                Id = session.Id,
                UserId = session.UserId,
                Username = session.Username,
                FullName = session.FullName,
                ClientName = session.ClientName,
                Ip = session.Ip,
                LastSeenAt = session.LastSeenAt,
                ExpiresAt = session.ExpiresAt,

                // MARKED, NOT FILTERED OUT. A list that silently omitted the
                // caller's own session would read as "somebody else is signed
                // in here" when the only session is theirs.
                IsMine = caller.UserId is { Length: > 0 }
                    && string.Equals(session.UserId, caller.UserId, StringComparison.Ordinal),
            });
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<bool> EndSessionAsync(
        string id,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("admin", AccessLevel.All);

        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var ended = await _sessions
            .EndByIdAsync(id, LocalStore.Stamp(_clock.UtcNow), cancellationToken)
            .ConfigureAwait(false);

        // ALREADY ENDED IS false, NOT AN EXCEPTION. Two people looking at the
        // same screen is the ordinary cause; refusing the second would suggest
        // something went wrong.
        return ended > 0;
    }

    /// <inheritdoc />
    /// <remarks>
    /// THE SESSION IS READ BEFORE IT IS ENDED, only so the line can name who left.
    /// <see cref="SessionRepository.EndAsync"/> addresses the row by token digest
    /// and reports nothing about its owner, and a sign-out attributed to nobody
    /// would be the one audit line that cannot be joined to the sign-in it closes.
    /// It is one indexed read on a path that runs once a shift.
    /// </remarks>
    public async Task LogoutAsync(string token, CancellationToken cancellationToken = default)
    {
        if (!LooksLikeToken(token))
        {
            return;
        }

        var now = LocalStore.Stamp(_clock.UtcNow);

        // BEFORE THE END, because afterwards the row no longer matches: FindAsync
        // filters on `ended_at IS NULL`.
        var session = _audit is null
            ? null
            : await _sessions.FindAsync(token, now, cancellationToken).ConfigureAwait(false);

        await _sessions.EndAsync(token, now, cancellationToken).ConfigureAwait(false);

        if (session is not null)
        {
            await RecordAsync(
                "logout",
                session.UserId,
                session.Username,
                details: null,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Write one access line, if this node has an audit trail.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE ACTION STRINGS ARE THE CLOUD'S — <c>login.success</c>,
    /// <c>login.failed</c>, <c>logout</c> — checked against
    /// <c>hkm-plugin-hospital</c>'s own rather than invented here. This table
    /// synchronises, so the owner reads branch lines and cloud lines in one list,
    /// and two spellings of one event would read as two different events.
    /// </para>
    /// <para>
    /// <see cref="AuditTrail.RecordAsync"/> ALREADY SWALLOWS ITS OWN FAILURES, so
    /// there is no try here: a sign-in must not fail because a log line did, and
    /// adding a second guard would only hide which of the two swallowed it.
    /// </para>
    /// </remarks>
    private Task RecordAsync(
        string action,
        string? userId,
        string? username,
        IReadOnlyDictionary<string, object?>? details,
        CancellationToken cancellationToken) =>
        _audit is null
            ? Task.CompletedTask
            : _audit.RecordAsync(
                action,
                entity: "hms_sessions",
                entityId: null,
                userId: userId,
                username: username,
                details: details,
                ip: null,
                cancellationToken: cancellationToken);

    /// <summary>
    /// Fetch this branch's data, and decide how hard to insist.
    /// </summary>
    /// <remarks>
    /// THE TEST FOR "NEVER HYDRATED" IS <c>PulledThrough == 0</c>: nothing has
    /// ever come down. It is not the same as an empty database — a node that has
    /// pulled a genuinely empty tenant has a cursor above zero and is correctly
    /// treated as hydrated, so a brand new hospital with no medicines yet does not
    /// re-download nothing on every sign-in.
    /// </remarks>
    private async Task<HydrationReport> HydrateAsync(CancellationToken cancellationToken)
    {
        var status = await _sync.StatusAsync(cancellationToken).ConfigureAwait(false);
        var first = status.PulledThrough == 0;

        if (!status.PeerConfigured)
        {
            // Sign-in already refused an unconfigured peer, so reaching here means
            // the sync key alone is missing: the password was checked, and nothing
            // can be fetched. Worth saying, not worth failing a sign-in over.
            return new HydrationReport
            {
                WasFirstSync = first,
                Errors = ["No sync key is set on this node, so no data could be fetched. Set HMS_SYNC_KEY."],
            };
        }

        SyncOutcome outcome;

        try
        {
            outcome = await _sync
                .DrainAsync(first ? Math.Max(1, _settings.FirstSyncRounds) : 20, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            if (first)
            {
                throw new ServiceException(
                    "access.hydration.failed",
                    "Signed in, but this node could not download the hospital's data and so has "
                    // THE EXCEPTION'S OWN MESSAGE, NOT ITS PublicMessage.
                    // GatewayException.PublicMessage is the fixed sentence "A
                    // service this needs is not responding", which makes a
                    // wrong sync key read identically to a cloud outage — two
                    // failures with completely different fixes.
                    + "nothing to work with. " + e.Message,
                    layer: "service.hospital.access",
                    status: ActionStatus.Unavailable,
                    innerException: e);
            }

            return new HydrationReport { WasFirstSync = false, Errors = [e.Message] };
        }

        if (first && outcome.Errors.Count > 0)
        {
            throw new ServiceException(
                "access.hydration.failed",
                "Signed in, but this node could not finish downloading the hospital's data: "
                + string.Join("; ", outcome.Errors),
                layer: "service.hospital.access",
                status: ActionStatus.Unavailable);
        }

        return new HydrationReport
        {
            WasFirstSync = first,
            Pulled = outcome.Pulled,
            Pushed = outcome.Pushed,
            Errors = outcome.Errors,
            HasMore = outcome.HasMore,
        };
    }

    private static bool ShouldTouch(string lastSeenAt, DateTimeOffset now) =>
        !DateTimeOffset.TryParse(
            lastSeenAt,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal
                | System.Globalization.DateTimeStyles.AdjustToUniversal,
            out var seen)
        || now - seen >= TouchAfter;

    /// <summary>64 lower-case hex characters, which is what the cloud mints.</summary>
    private static bool LooksLikeToken(string? token)
    {
        if (token is not { Length: 64 })
        {
            return false;
        }

        foreach (var character in token)
        {
            if (character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }
}
