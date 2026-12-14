using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Sync.Api.Contracts;
using Hospital.Sync.Domain;
using Hospital.Sync.Infrastructure;

namespace Hospital.Sync.Application;

/// <summary>Everything this node needs to know to talk to its cloud.</summary>
public sealed record SyncSettings
{
    /// <summary>This node's branch UUID, as the cloud knows it.</summary>
    public required string BranchId { get; init; }

    public required string BranchCode { get; init; }

    /// <summary>The cloud's base URL. Empty means this node never dials out.</summary>
    public string PeerUrl { get; init; } = "";

    /// <summary>This branch's own sync key.</summary>
    public string Key { get; init; } = "";

    public int BatchSize { get; init; } = 500;

    /// <summary>Permit a plain-http peer. Loopback development only.</summary>
    public bool AllowInsecure { get; init; }

    public bool PeerConfigured => PeerUrl.Length > 0 && Key.Length > 0;
}

/// <summary>
/// Two-way synchronisation, from the branch side — SRS 7.
/// </summary>
/// <remarks>
/// <para>
/// WHAT THIS GUARANTEES, AND HOW:
/// </para>
/// <para>
/// SYNC-1 Nothing here is on the path of any clinical or cash operation. The
/// rest of the node writes locally and returns; this runs on a timer and can be
/// down for a week.
/// </para>
/// <para>
/// SYNC-4 Incremental and resumable: each leg asks for everything above its own
/// cursor and the cursor advances only on success, so a dropped connection costs
/// the batch and nothing else.
/// </para>
/// <para>
/// SYNC-5 Idempotent: every row carries the UUID it was born with, so applying a
/// batch twice is an update of rows it already created.
/// </para>
/// <para>
/// SYNC-6 Transactional rows go UP only. This branch is their only writer, so
/// there is no conflict to resolve.
/// </para>
/// <para>
/// SYNC-7 Shared rows come DOWN too, and the cloud wins — the OWNER wins, not
/// the newest writer.
/// </para>
/// <para>
/// SYNC-9 Every failure is written to <c>hms_sync_state</c> in words the admin
/// screen shows. Nothing fails silently.
/// </para>
/// <para>
/// THE TWO LEGS ARE INDEPENDENTLY FAULT-TOLERANT, and that is why they each have
/// their own try block rather than sharing one. A push that fails must not stop
/// the pull: the owner's new price list is useful even on a node whose own
/// outbox cannot get out, and a single catch around both would have made a
/// transport blip on the first leg hide the second for the rest of the day.
/// </para>
/// </remarks>
public sealed class SyncService : ISyncService
{
    private readonly SyncRepository _sync;
    private readonly RejectStore _rejects;
    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;
    private readonly SyncSettings _settings;
    private readonly ILoggerPort? _logger;
    private readonly Func<CloudPeer>? _peerFactory;

    /// <summary>
    /// One exchange at a time, per node.
    /// </summary>
    /// <remarks>
    /// The timer and the admin's "Sync now" button can arrive together, and two
    /// concurrent exchanges would both read the same cursor, send the same page
    /// and then each record their own <c>through</c> over the other's. The second
    /// caller waits rather than being refused: from a button, "it is already
    /// running, try again" is a worse answer than a short pause.
    /// </remarks>
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    public SyncService(
        SyncRepository sync,
        IDatabasePort db,
        IClockPort clock,
        SyncSettings settings,
        ILoggerPort? logger = null,
        Func<CloudPeer>? peerFactory = null)
    {
        _sync = sync ?? throw new ArgumentNullException(nameof(sync));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));

        // BUILT HERE RATHER THAN INJECTED, because it needs exactly what this
        // type already holds and nothing else — the same judgement the
        // UnitOfWork in ReceiveAsync is built on. One fewer constructor
        // parameter for every caller, and no way to pass a store pointed at a
        // different database than the rows it is recording rejections for.
        _rejects = new RejectStore(db, clock);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger;

        // INJECTABLE SO THE TESTS CAN DRIVE A FAKE CLOUD over a message handler
        // instead of a socket. Default is the real one, built per exchange: an
        // HttpClient held for the life of the process never notices a DNS change,
        // and a node that moves between networks is the normal case here.
        _peerFactory = peerFactory;
    }

    public async Task<SyncStatus> StatusAsync(CancellationToken cancellationToken = default)
    {
        var state = await _sync.StateAsync(_settings.BranchId, cancellationToken).ConfigureAwait(false);

        var pending = await _sync
            .PendingCountAsync(_settings.BranchId, state.PushedThrough, cancellationToken)
            .ConfigureAwait(false);

        var refused = await _rejects.OpenCountAsync(cancellationToken).ConfigureAwait(false);

        return new SyncStatus
        {
            BranchCode = _settings.BranchCode,
            PeerConfigured = _settings.PeerConfigured,
            CurrentRev = state.CurrentRev,
            PushedThrough = state.PushedThrough,
            PulledThrough = state.PulledThrough,
            PendingRecords = pending,
            RejectedRecords = refused,
            LastSuccessAt = state.LastSuccessAt,
            LastPushAt = state.LastPushAt,
            LastPullAt = state.LastPullAt,
            LastError = state.LastError,
            LastErrorAt = state.LastErrorAt,
            IsStale = IsStale(state, pending),
        };
    }

    public Task<IReadOnlyList<RejectDto>> RejectsAsync(
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        _rejects.OpenAsync(limit, cancellationToken);

    public async Task<bool> ClearRejectAsync(
        string id,
        string? userId,
        CancellationToken cancellationToken = default) =>
        await _rejects.ClearAsync(id, userId, cancellationToken).ConfigureAwait(false) > 0;

    public async Task<SyncOutcome> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (!_settings.PeerConfigured)
        {
            throw new ServiceException(
                "sync.peer.unconfigured",
                "No cloud address is configured. Set HMS_SYNC_PEER_URL and HMS_SYNC_KEY on this node.",
                layer: "service.hospital.sync");
        }

        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return await ExchangeAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public async Task<SyncOutcome> DrainAsync(int maxRounds = 20, CancellationToken cancellationToken = default)
    {
        if (!_settings.PeerConfigured)
        {
            throw new ServiceException(
                "sync.peer.unconfigured",
                "No cloud address is configured. Set HMS_SYNC_PEER_URL and HMS_SYNC_KEY on this node.",
                layer: "service.hospital.sync");
        }

        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var pushed = 0;
            var pulled = 0;
            var errors = new List<string>();
            var hasMore = false;

            for (var round = 0; round < Math.Max(1, maxRounds); round++)
            {
                var outcome = await ExchangeAsync(cancellationToken).ConfigureAwait(false);

                pushed += outcome.Pushed;
                pulled += outcome.Pulled;
                hasMore = outcome.HasMore;

                if (outcome.Errors.Count > 0)
                {
                    errors.AddRange(outcome.Errors);

                    // A FAILING LEG IS NOT RETRIED IN A TIGHT LOOP. If the cloud
                    // is down, twenty immediate rounds is twenty identical
                    // failures and a log nobody can read; the timer will come
                    // back in a few minutes, which is the right retry interval.
                    break;
                }

                // ON !hasMore ALONE. The extra `Pushed == 0 && Pulled == 0`
                // this used to carry meant a round that moved rows and was told
                // there was nothing left STILL went round again — one wasted
                // round trip per exchange, every exchange. `hasMore` is the
                // peer's own answer to "is there anything after this"; asking a
                // second time because the last page was not empty is asking the
                // question the flag exists to answer.
                if (!hasMore)
                {
                    break;
                }
            }

            return new SyncOutcome
            {
                Pushed = pushed,
                Pulled = pulled,
                Errors = errors,
                HasMore = hasMore,
            };
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>One push, then one pull.</summary>
    private async Task<SyncOutcome> ExchangeAsync(CancellationToken cancellationToken)
    {
        using var peer = _peerFactory is null
            ? new CloudPeer(_settings.PeerUrl, _settings.Key, _settings.AllowInsecure)
            : _peerFactory();

        var pushed = 0;
        var pulled = 0;
        var hasMore = false;
        var errors = new List<string>();

        // ── PUSH ──────────────────────────────────────────────────────────────
        //
        // First, always: this branch's own work is the data that exists nowhere
        // else. Shared data coming down can be fetched again tomorrow.
        try
        {
            var state = await _sync.StateAsync(_settings.BranchId, cancellationToken).ConfigureAwait(false);

            var batch = await _sync
                .ChangesSinceAsync(_settings.BranchId, state.PushedThrough, _settings.BatchSize, cancellationToken)
                .ConfigureAwait(false);

            if (batch.Count > 0)
            {
                var response = await peer.PushAsync(batch.Rows, cancellationToken).ConfigureAwait(false);

                pushed = batch.Count;
                hasMore = batch.HasMore;

                if (response.Rejected.Count > 0)
                {
                    // REJECTED ROWS DO NOT FAIL THE LEG AND THE CURSOR STILL
                    // ADVANCES PAST THEM. A rejection is the cloud's settled
                    // answer — typically a natural-key collision that needs a
                    // person to rename something — so resending it for ever
                    // would bury every later row behind one that can never land.
                    //
                    // BUT ADVANCING PAST A ROW USED TO MEAN DESTROYING IT. The
                    // sentence below went into this list, which is returned to
                    // whoever asked for the sync and then discarded; the
                    // RecordSuccessAsync three lines down sets last_error back
                    // to NULL in the same leg. So if the timer did this rather
                    // than a person, the row and the reason both vanished. The
                    // refused row is now kept with its payload — see
                    // SyncRejection and node_sync_rejects.
                    var refused = Attach(response.Rejected, batch.Rows);

                    var kept = await _rejects
                        .RecordAsync(refused, cancellationToken)
                        .ConfigureAwait(false);

                    errors.Add(
                        $"the cloud refused {response.Rejected.Count} row(s)"
                        + (kept ? " (kept on this node to be dealt with): " : " AND THEY COULD NOT BE KEPT: ")
                        + string.Join("; ", Describe(refused)));
                }
            }

            await _sync
                .RecordSuccessAsync(_settings.BranchId, "push", batch.Through, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // SYNC-9: recorded, not re-thrown. The timer has nobody on the stack
            // to catch it, and a branch that cannot reach the cloud must keep
            // working.
            var message = "push: " + Explain(e);
            errors.Add(message);

            await _sync.RecordErrorAsync(_settings.BranchId, message, cancellationToken).ConfigureAwait(false);
        }

        // ── PULL ──────────────────────────────────────────────────────────────
        try
        {
            var state = await _sync.StateAsync(_settings.BranchId, cancellationToken).ConfigureAwait(false);

            var response = await peer
                .PullAsync(state.PulledThrough, _settings.BatchSize, cancellationToken)
                .ConfigureAwait(false);

            if (response.Rows.Count > 0)
            {
                var applied = await ReceiveAsync(response.Rows, fromCloud: true, cancellationToken)
                    .ConfigureAwait(false);

                pulled = applied.Applied;

                if (applied.Rejected.Count > 0)
                {
                    // KEPT TOO, AND FOR A DIFFERENT REASON THAN THE PUSH SIDE. A
                    // row this node refused can be fetched again — the cloud
                    // still has it — but only if somebody knows it was refused.
                    // The pull cursor has already moved past it.
                    var kept = await _rejects
                        .RecordAsync(applied.Rejected, cancellationToken)
                        .ConfigureAwait(false);

                    errors.Add(
                        $"{applied.Rejected.Count} row(s) from the cloud could not be applied"
                        + (kept ? ": " : " AND THEY COULD NOT BE KEPT: ")
                        + string.Join("; ", Describe(applied.Rejected)));
                }
            }

            hasMore = hasMore || response.HasMore;

            await _sync
                .RecordSuccessAsync(_settings.BranchId, "pull", response.Through, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var message = "pull: " + Explain(e);
            errors.Add(message);

            await _sync.RecordErrorAsync(_settings.BranchId, message, cancellationToken).ConfigureAwait(false);
        }

        _logger?.Log(
            errors.Count == 0 ? LogLevel.Info : LogLevel.Warning,
            errors.Count == 0 ? "sync.completed" : "sync.failed",
            new Dictionary<string, object?>(4)
            {
                ["pushed"] = pushed,
                ["pulled"] = pulled,
                ["hasMore"] = hasMore,
                ["errors"] = errors.Count == 0 ? null : string.Join(" | ", errors),
            });

        return new SyncOutcome
        {
            Pushed = pushed,
            Pulled = pulled,
            Errors = errors,
            HasMore = hasMore,
        };
    }

    /// <summary>What applying a received batch did.</summary>
    public sealed record ReceiveResult
    {
        public int Applied { get; init; }

        public int Inserted { get; init; }

        public int Updated { get; init; }

        public int Ignored { get; init; }

        public IReadOnlyList<SyncRejection> Rejected { get; init; } = [];
    }

    /// <summary>
    /// Apply a batch of rows from a peer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WALKED IN CATALOGUE ORDER, not in the order the sender happened to
    /// serialise them: patients before visits, bills before their lines. Nothing
    /// at the database enforces it — there are deliberately no foreign keys — but
    /// applying parents first means a genuinely orphaned row can be REPORTED
    /// rather than created.
    /// </para>
    /// <para>
    /// ONE TRANSACTION, ONE STAMP, AND ONE BAD ROW DOES NOT LOSE THE OTHER FOUR
    /// HUNDRED. Each row is applied inside its own try, so a collision is named
    /// with its id and the batch continues. The whole batch shares one revision
    /// because it arrived as one logical act, which also means the rows it
    /// creates leave this node together if they are ever pushed on.
    /// </para>
    /// </remarks>
    public async Task<ReceiveResult> ReceiveAsync(
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> rows,
        bool fromCloud,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var inserted = 0;
        var updated = 0;
        var ignored = 0;
        var rejected = new List<SyncRejection>();

        var work = new UnitOfWork(_db, _clock, _settings.BranchId, deviceId: "sync");

        // ── A TABLE THIS NODE HAS NEVER HEARD OF ────────────────────────────
        //
        // The loop below walks the CATALOGUE and picks the tables it knows out
        // of the payload, so anything else was simply never looked at: not
        // applied, not refused, not counted, not logged. And the pull cursor
        // still advances to the page's `through` on success, so those rows are
        // not merely unavailable here — they are behind the cursor for good, and
        // teaching this node the table later will not bring them back without
        // resetting it.
        //
        // That is a real state today, not a hypothetical. On 14 December 2026
        // the cloud carried 101 synced tables to this node's 76: the whole of
        // maternity, theatre, the blood bank, imaging, hms_diagnoses and mobile
        // money were arriving and being dropped without a word.
        //
        // One rejection PER TABLE, not per row: a page can hold hundreds, and a
        // hundred identical lines saying "this node has no hms_theatre_cases"
        // buries the sync screen instead of explaining it. The count is in the
        // sentence, which is the part an administrator needs.
        foreach (var name in rows.Keys)
        {
            if (SyncCatalogue.IsSynced(name) || rows[name].Count == 0)
            {
                continue;
            }

            rejected.Add(new SyncRejection
            {
                Direction = fromCloud ? SyncRejection.Pull : SyncRejection.Push,
                Table = name,
                Reason = $"this node has no \"{name}\" table, so {rows[name].Count} row(s) were not applied; "
                    + "the cloud has a table this release does not know about",
            });
        }

        await work.WriteAsync(userId: null, async stamp =>
        {
            foreach (var table in SyncCatalogue.All)
            {
                if (!rows.TryGetValue(table, out var incoming) || incoming.Count == 0)
                {
                    continue;
                }

                var columns = await _sync.ColumnsOfAsync(table, cancellationToken).ConfigureAwait(false);
                var known = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);

                foreach (var row in incoming)
                {
                    if (!row.TryGetValue("id", out var id) || id is null)
                    {
                        rejected.Add(new SyncRejection
                        {
                            Direction = fromCloud ? SyncRejection.Pull : SyncRejection.Push,
                            Table = table,
                            Reason = "a row arrived with no id",
                            Row = row,
                        });

                        continue;
                    }

                    try
                    {
                        // Trimmed to what this schema holds, so a sender on a
                        // newer release does not kill the batch.
                        var trimmed = new Dictionary<string, object?>(row.Count, StringComparer.Ordinal);

                        foreach (var (key, value) in row)
                        {
                            if (known.Count == 0 || known.Contains(key))
                            {
                                trimmed[key] = value;
                            }
                        }

                        // THE LAST THING BEFORE THE WRITE. Credentials and the
                        // cloud's lockout counters never land on a branch
                        // machine — this node authenticates against the cloud
                        // and has no use for a password hash, so holding one
                        // is risk without a benefit. See SyncRedaction.
                        SyncRedaction.Apply(table, trimmed);

                        var outcome = await _sync
                            .ApplyIncomingAsync(table, trimmed, stamp, fromCloud, cancellationToken)
                            .ConfigureAwait(false);

                        switch (outcome)
                        {
                            case ApplyOutcome.Inserted:
                                inserted++;
                                break;
                            case ApplyOutcome.Updated:
                                updated++;
                                break;
                            default:
                                ignored++;
                                break;
                        }
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        rejected.Add(new SyncRejection
                        {
                            Direction = fromCloud ? SyncRejection.Pull : SyncRejection.Push,
                            Table = table,
                            RowId = id.ToString(),
                            Rev = row.TryGetValue("rev", out var rev) && rev is not null
                                && long.TryParse(rev.ToString(), out var parsed) ? parsed : null,
                            Reason = Explain(e),

                            // THE ROW AS IT ARRIVED, not the trimmed copy. If the
                            // reason it failed is a column this build does not
                            // have, the trimmed copy is missing exactly the
                            // field somebody needs to see.
                            Row = row,
                        });
                    }
                }
            }
        }, cancellationToken).ConfigureAwait(false);

        return new ReceiveResult
        {
            Applied = inserted + updated + ignored,
            Inserted = inserted,
            Updated = updated,
            Ignored = ignored,
            Rejected = rejected,
        };
    }

    /// <summary>
    /// Why something was refused, in words an administrator can act on.
    /// </summary>
    /// <remarks>
    /// THE CAUSE IS WHAT MATTERS, and the one that actually happens is a
    /// natural-key collision: two nodes that were offline both created a user
    /// called <c>admin</c>, or a branch coded <c>RS</c>. Their UUIDs differ, so
    /// neither is an update of the other, and the unique index refuses the
    /// second. That needs a person, and the message has to say so.
    /// </remarks>
    /// <summary>
    /// Put each refused row back with the rejection that names it.
    /// </summary>
    /// <remarks>
    /// THE CLOUD ANSWERS WITH A TABLE AND AN ID, NOT WITH THE ROW. Only the
    /// pusher still holds the batch it sent, so this is the one moment the two
    /// halves can be joined — after it, the row is whatever the branch's table
    /// says now, which the next edit may already have changed.
    /// </remarks>
    private static List<SyncRejection> Attach(
        IReadOnlyList<SyncRejection> rejections,
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> sent)
    {
        var attached = new List<SyncRejection>(rejections.Count);

        foreach (var rejection in rejections)
        {
            IReadOnlyDictionary<string, object?>? row = null;

            if (rejection.Table is { Length: > 0 } table
                && rejection.RowId is { Length: > 0 } id
                && sent.TryGetValue(table, out var rows))
            {
                foreach (var candidate in rows)
                {
                    if (candidate.TryGetValue("id", out var value)
                        && string.Equals(value?.ToString(), id, StringComparison.Ordinal))
                    {
                        row = candidate;
                        break;
                    }
                }
            }

            attached.Add(row is null ? rejection : rejection with { Row = row });
        }

        return attached;
    }

    private static List<string> Describe(IReadOnlyList<SyncRejection> rejections)
    {
        var sentences = new List<string>(rejections.Count);

        foreach (var rejection in rejections)
        {
            sentences.Add(rejection.Describe());
        }

        return sentences;
    }

    internal static string Explain(Exception e)
    {
        var cause = e;

        while (cause.InnerException is not null)
        {
            cause = cause.InnerException;
        }

        var detail = cause.Message.Trim();

        if (detail.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase)
            || detail.Contains("duplicate", StringComparison.OrdinalIgnoreCase))
        {
            return "A different record already holds one of this row's unique values (a username, a "
                + "branch code or a printed number). Both were created while offline, so one of them "
                + "has to be renamed by hand. " + detail;
        }

        // THE EXCEPTION'S OWN MESSAGE, NOT ITS PublicMessage. This string goes
        // to the admin screen and the node's log — an operator, not a patient —
        // and every exception this project throws carries a sentence written for
        // exactly that reader: "The cloud rejected this branch's sync key. Issue
        // a new one from Administration → Branches and set HMS_SYNC_KEY."
        //
        // PublicMessage is the kernel's FIXED end-user sentence for the layer:
        // GatewayException's is "A service this needs is not responding. Please
        // try again shortly." Preferring it replaced the one failure an operator
        // can actually fix with the one message that tells them to wait — and
        // made a wrong key indistinguishable from a cloud outage.
        return e is FrameworkException && e.Message.Length > 0
            ? e.Message
            : (detail.Length == 0 ? e.Message : detail);
    }

    /// <summary>Sync has not succeeded for more than 24 hours.</summary>
    private bool IsStale(SyncState state, int pending)
    {
        if (string.IsNullOrEmpty(state.LastSuccessAt))
        {
            // Never synced is not stale on day one; it becomes stale once there
            // is something waiting that has never got out.
            return pending > 0;
        }

        return string.CompareOrdinal(state.LastSuccessAt, LocalStore.Stamp(_clock.UtcNow.AddHours(-24))) < 0;
    }
}
