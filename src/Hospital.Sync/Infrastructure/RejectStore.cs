using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Sync.Api.Contracts;
using Hospital.Sync.Domain;

namespace Hospital.Sync.Infrastructure;

/// <summary>
/// The refused rows, in <c>node_sync_rejects</c>.
/// </summary>
/// <remarks>
/// <para>
/// A LOCAL TABLE, AND NOT AN <c>hms_</c> ONE. The whole point is that this
/// record survives on the machine whose row was refused; sending it to the cloud
/// would be sending the rejection back to the thing that issued it. The
/// <c>node_</c> prefix is what keeps it out of <c>SyncCatalogue</c> and
/// therefore out of every push — see <c>Schema/node-local.sql</c>.
/// </para>
/// <para>
/// NOTHING HERE IS STAMPED. No revision, no branch, no void: an unsynchronised
/// table has no use for any of them, and a stamp would suggest otherwise.
/// </para>
/// </remarks>
public sealed class RejectStore
{
    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;

    public RejectStore(IDatabasePort db, IClockPort clock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>
    /// Keep a batch of rejections.
    /// </summary>
    /// <remarks>
    /// IT NEVER THROWS, for the same reason <see cref="AuditTrail"/> does not: a
    /// node that could not sync because it could not write down that it could
    /// not sync has been made worse by the bookkeeping. A failure here is
    /// returned as <c>false</c> so the caller can say so in its own errors.
    /// </remarks>
    public async Task<bool> RecordAsync(
        IEnumerable<SyncRejection> rejections,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rejections);

        var now = LocalStore.Stamp(_clock.UtcNow);
        var kept = true;

        foreach (var rejection in rejections)
        {
            try
            {
                await _db.ExecuteAsync(
                    """
                    INSERT INTO node_sync_rejects
                        (id, direction, table_name, row_id, rev, reason, payload, occurred_at)
                    VALUES (:id, :direction, :table_name, :row_id, :rev, :reason, :payload, :occurred_at)
                    """,
                    new Dictionary<string, object?>
                    {
                        ["id"] = UnitOfWork.NewId(),
                        ["direction"] = rejection.Direction,
                        ["table_name"] = rejection.Table,
                        ["row_id"] = rejection.RowId,
                        ["rev"] = rejection.Rev,
                        ["reason"] = rejection.Reason,
                        ["payload"] = rejection.Payload(),
                        ["occurred_at"] = now,
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                kept = false;
            }
        }

        return kept;
    }

    /// <summary>How many rejections nobody has dealt with yet.</summary>
    public async Task<int> OpenCountAsync(CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            "SELECT COUNT(*) AS waiting FROM node_sync_rejects WHERE cleared_at IS NULL",
            null,
            cancellationToken).ConfigureAwait(false);

        return row is null ? 0 : row.Field<int>("waiting");
    }

    /// <summary>The open rejections, newest first.</summary>
    public async Task<IReadOnlyList<RejectDto>> OpenAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            """
            SELECT id, direction, table_name, row_id, rev, reason, payload, occurred_at
            FROM node_sync_rejects
            WHERE cleared_at IS NULL
            ORDER BY occurred_at DESC, id DESC
            LIMIT :limit
            """,
            new Dictionary<string, object?> { ["limit"] = Math.Clamp(limit, 1, 500) },
            cancellationToken).ConfigureAwait(false);

        var open = new List<RejectDto>(rows.Count);

        foreach (var row in rows)
        {
            open.Add(new RejectDto
            {
                Id = row.Field<string>("id") ?? "",
                Direction = row.Field<string>("direction") ?? "",
                Table = row.Field<string>("table_name"),
                RowId = row.Field<string>("row_id"),
                Rev = row["rev"] is null ? null : row.Field<long>("rev"),
                Reason = row.Field<string>("reason") ?? "",
                Payload = row.Field<string>("payload"),
                OccurredAt = row.Field<string>("occurred_at") ?? "",
            });
        }

        return open;
    }

    /// <summary>
    /// Mark one as dealt with.
    /// </summary>
    /// <remarks>
    /// CLEARED, NOT DELETED. "Somebody looked at this and says it is handled" is
    /// itself a fact worth keeping — it is the answer to why a payment that the
    /// cloud never accepted is not being chased.
    /// </remarks>
    public async Task<int> ClearAsync(
        string id,
        string? userId,
        CancellationToken cancellationToken = default) =>
        await _db.ExecuteAsync(
            "UPDATE node_sync_rejects SET cleared_at = :now, cleared_by = :by "
            + "WHERE id = :id AND cleared_at IS NULL",
            new Dictionary<string, object?>
            {
                ["now"] = LocalStore.Stamp(_clock.UtcNow),
                ["by"] = userId,
                ["id"] = id,
            },
            cancellationToken).ConfigureAwait(false);
}
