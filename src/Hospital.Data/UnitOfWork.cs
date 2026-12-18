using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

/// <summary>
/// One act, one transaction, one revision.
/// </summary>
/// <remarks>
/// <para>
/// THIS TYPE EXISTS SO THAT NO SERVICE HAS TO REMEMBER THE RULE. A visit, its
/// first status-log entry and its bill belong to one act: they must commit
/// together, and they must carry ONE revision so that synchronisation moves them
/// together too. Split across two revisions, a pull page can cut between them
/// and leave the cloud holding a bill whose visit has not arrived — and because
/// the cursor has moved past both, it never will.
/// </para>
/// <para>
/// THE REVISION IS RESERVED INSIDE THE TRANSACTION, which is the only place it
/// can be correct. Reserved before the BEGIN and the number is already published
/// to the next writer while this one may still roll back, leaving a gap that a
/// peer's cursor steps over. Reserved after the writes and the writes have
/// nothing to carry.
/// </para>
/// <para>
/// IT IS NOT THE KERNEL'S <c>TransactionManager</c>, and the difference is the
/// stamp. TransactionManager counts nesting and nothing else; this adds the one
/// invariant this schema has — that every row written together shares a
/// revision — and hands it to the body as the only way to get a stamp at all.
/// </para>
/// </remarks>
public sealed class UnitOfWork
{
    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;
    private readonly string _branchId;
    private readonly string _deviceId;

    public UnitOfWork(IDatabasePort db, IClockPort clock, string branchId, string deviceId = "node")
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _branchId = branchId ?? throw new ArgumentNullException(nameof(branchId));
        _deviceId = deviceId;
    }

    /// <summary>The branch every row written through this unit belongs to.</summary>
    public string BranchId => _branchId;

    /// <summary>Now, in the one format this schema stores.</summary>
    public string Now() => LocalStore.Stamp(_clock.UtcNow);

    public DateTimeOffset Instant => _clock.UtcNow;

    /// <summary>Run <paramref name="body"/> in a transaction with a fresh stamp.</summary>
    public Task WriteAsync(
        string? userId,
        Func<WriteStamp, Task> body,
        CancellationToken cancellationToken = default) =>
        WriteAsync<object?>(userId, async stamp =>
        {
            await body(stamp).ConfigureAwait(false);

            return null;
        }, cancellationToken);

    /// <summary>Run <paramref name="body"/> in a transaction and return its value.</summary>
    public async Task<T> WriteAsync<T>(
        string? userId,
        Func<WriteStamp, Task<T>> body,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(body);

        await _db.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var rev = await NextRevAsync(cancellationToken).ConfigureAwait(false);
            var stamp = WriteStamp.Of(_branchId, userId, _deviceId, _clock.UtcNow, rev);

            var result = await body(stamp).ConfigureAwait(false);

            await _db.CommitAsync(cancellationToken).ConfigureAwait(false);

            // AFTER THE COMMIT, NEVER BEFORE IT. An act that rolled back changed
            // nothing, and marking the ledger earlier would have the node write a
            // "something happened here" audit line for a transaction that did not
            // happen. See WriteLedger for what reads this.
            WriteLedger.NoteWrite();

            return result;
        }
        catch
        {
            // ROLLBACK BEFORE RE-THROWING, ALWAYS. The adapter holds its gate for
            // the life of the transaction, so an exception that escaped without
            // ending it would not merely leave data half-written — it would
            // wedge every later statement in the process behind a transaction
            // nobody owns any more.
            await _db.RollbackAsync(cancellationToken).ConfigureAwait(false);

            throw;
        }
    }

    /// <summary>
    /// Reserve the next revision for this node.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ONE STATEMENT, so two writers cannot be handed the same number. The
    /// adapter's gate already serialises writes, but relying on that would couple
    /// this invariant to one adapter's concurrency choice — and this is the
    /// number that decides whether the cloud receives a day's takings.
    /// </para>
    /// <para>
    /// <c>hms_sync_state</c> IS NOT ITSELF SYNCHRONISED. It holds this node's
    /// own counters, and a cloud copy overwriting them would rewind the cursors
    /// and resend everything the branch has ever recorded.
    /// </para>
    /// </remarks>
    public async Task<long> NextRevAsync(CancellationToken cancellationToken = default)
    {
        await EnsureStateRowAsync(cancellationToken).ConfigureAwait(false);

        await _db.ExecuteAsync(
            "UPDATE hms_sync_state SET current_rev = current_rev + 1, updated_at = :at WHERE branch_id = :branch",
            new Dictionary<string, object?> { ["at"] = Now(), ["branch"] = _branchId },
            cancellationToken).ConfigureAwait(false);

        return await _db.ScalarAsync<long>(
            "SELECT current_rev FROM hms_sync_state WHERE branch_id = :branch",
            new Dictionary<string, object?> { ["branch"] = _branchId },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Create this node's sync-state row if it is not there.
    /// </summary>
    /// <remarks>
    /// The empty update list is the whole point: an existing row holds the
    /// cursors and must be left exactly as it stands. Writing zeroes here would
    /// rewind them.
    /// </remarks>
    public async Task EnsureStateRowAsync(CancellationToken cancellationToken = default)
    {
        var now = Now();

        await _db.UpsertAsync(
            "hms_sync_state",
            new Dictionary<string, object?>
            {
                ["id"] = _branchId,
                ["branch_id"] = _branchId,
                ["current_rev"] = 0L,
                ["pushed_through"] = 0L,
                ["pulled_through"] = 0L,
                ["created_at"] = now,
                ["updated_at"] = now,
            },
            conflictColumns: ["branch_id"],
            updateColumns: [],
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A fresh id for a new row.
    /// </summary>
    /// <remarks>
    /// A UUID, MINTED WHERE THE ROW IS CREATED, and this is what makes the whole
    /// offline story work. Because the id is decided here and never by the
    /// database, a row created on a node that has been offline for a week is
    /// already the row the cloud will hold — applying it is an upsert on a key
    /// that cannot collide with another node's. An auto-increment column would
    /// make two offline nodes mint the same id and one of them lose.
    /// </remarks>
    public static string NewId() => Guid.NewGuid().ToString();
}
