using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;
using Hospital.Sync.Domain;

namespace Hospital.Sync.Infrastructure;

/// <summary>What applying one incoming row did.</summary>
public enum ApplyOutcome
{
    Inserted,
    Updated,

    /// <summary>A collision this node lost, or an audit line already held.</summary>
    Ignored,
}

/// <summary>One page of changes, as a peer receives it.</summary>
public sealed record ChangeBatch
{
    /// <summary>Table to rows, in catalogue order.</summary>
    public IReadOnlyDictionary<string, List<Dictionary<string, object?>>> Rows { get; init; }
        = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);

    /// <summary>The revision this page covers up to, inclusive.</summary>
    public long Through { get; init; }

    public int Count { get; init; }

    public bool HasMore { get; init; }
}

/// <summary>The node's own sync bookkeeping.</summary>
public sealed record SyncState
{
    public long CurrentRev { get; init; }

    public long PushedThrough { get; init; }

    public long PulledThrough { get; init; }

    public string? LastPushAt { get; init; }

    public string? LastPullAt { get; init; }

    public string? LastSuccessAt { get; init; }

    public string? LastError { get; init; }

    public string? LastErrorAt { get; init; }
}

/// <summary>
/// Reading rows OUT for a push, and writing rows IN from a pull.
/// </summary>
/// <remarks>
/// <para>
/// The exchange is deliberately dumb: whole rows, by revision, in order. All the
/// judgement is in the two rules <see cref="SyncCatalogue"/> encodes and in the
/// upsert below.
/// </para>
/// <para>
/// SYNC-5, IDEMPOTENCE, IS THE ONE THAT MATTERS MOST. Every row arrives with the
/// primary key it was born with — a UUID minted where the row was created — so
/// applying it twice is an UPDATE of the row it already created. There is no
/// insert-if-not-exists race to lose and no generated key to diverge, which is
/// what makes a dropped connection mid-batch safe to simply retry from the last
/// cursor.
/// </para>
/// </remarks>
public sealed class SyncRepository
{
    private readonly IDatabasePort _db;

    /// <summary>
    /// Column names per table, read once.
    /// </summary>
    /// <remarks>
    /// Cached for the process: the schema does not change while a node runs
    /// (<c>LocalStore</c> applies it before anything resolves this type), and the
    /// alternative is a <c>PRAGMA table_info</c> per table per batch — 76 extra
    /// round trips on every exchange.
    /// </remarks>
    private readonly ConcurrentDictionary<string, string[]> _columns = new(StringComparer.Ordinal);

    public SyncRepository(IDatabasePort db) => _db = db ?? throw new ArgumentNullException(nameof(db));


    /// <summary>How many rows are waiting to go up — SYNC-9's "records waiting".</summary>
    public async Task<int> PendingCountAsync(
        string? branchId,
        long sinceRev,
        CancellationToken cancellationToken = default)
    {
        var pending = 0;

        // OUTBOUND, NOT All — the same list the page builder walks. Counting a
        // table this node will never send would report records waiting that no
        // exchange can ever clear, and SYNC-9's "records waiting" is the number
        // an operator watches to decide whether sync is working.
        foreach (var table in SyncRedaction.Outbound)
        {
            var sql = new StringBuilder("SELECT COUNT(*) AS total FROM ")
                .Append(Identifier(table))
                .Append(" WHERE rev > :rev");

            var parameters = new Dictionary<string, object?> { ["rev"] = sinceRev };

            if (branchId is not null)
            {
                sql.Append(" AND branch_id = :branch");
                parameters["branch"] = branchId;
            }

            pending += await _db.ScalarAsync<int>(sql.ToString(), parameters, cancellationToken).ConfigureAwait(false);
        }

        return pending;
    }

    /// <summary>
    /// One page of changes to send up — incremental, batched and resumable.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE CURSOR IS A REVISION, AND THAT IS WHY THIS IS NOT A ROW WINDOW.
    /// </para>
    /// <para>
    /// The caller records <see cref="ChangeBatch.Through"/> and the next page asks
    /// for everything above it, so <c>Through</c> may only advance past a
    /// revision whose rows have ALL been handed over — every row, in every table.
    /// A revision spans tables by design: one transaction writes a visit, its
    /// bill and the bill's lines, and <see cref="WriteStamp"/> gives them one
    /// revision so they travel together.
    /// </para>
    /// <para>
    /// A PAGE BUILT BY WALKING TABLE BY TABLE UNTIL A ROW BUDGET RUNS OUT CANNOT
    /// HONOUR THAT, and this is the trap worth naming. Fill the budget on
    /// <c>hms_medicines</c> and the loop stops before it ever looks at
    /// <c>hms_bills</c> — yet <c>Through</c> has moved to the highest medicine
    /// revision taken, so every bill at or below it is skipped for ever. Silent,
    /// permanent, and invisible until the owner's cloud is short a day's takings.
    /// </para>
    /// <para>
    /// So the page is chosen as a set of WHOLE REVISIONS: ask every table which
    /// revisions it holds above the cursor, merge them ascending, read every row
    /// of every candidate from every table, keep revisions from the bottom while
    /// the budget allows — and always keep the first, because a transaction
    /// larger than the budget still has to cross whole. <paramref name="limit"/>
    /// therefore bounds a page APPROXIMATELY. That is the right trade: a page one
    /// row over budget costs nothing, and a cursor one revision ahead of what was
    /// sent loses data.
    /// </para>
    /// </remarks>
    public async Task<ChangeBatch> ChangesSinceAsync(
        string? branchId,
        long sinceRev,
        int limit,
        CancellationToken cancellationToken = default)
    {
        limit = Math.Max(1, limit);

        // One more candidate than the budget, so "is there anything after this
        // page" is answered without a second count over every table.
        var candidates = await RevisionsAfterAsync(branchId, sinceRev, limit + 1, cancellationToken)
            .ConfigureAwait(false);

        if (candidates.Count == 0)
        {
            return new ChangeBatch { Through = sinceRev, Count = 0, HasMore = false };
        }

        var truncated = candidates.Count > limit;

        if (truncated)
        {
            candidates = candidates.GetRange(0, limit);
        }

        var highest = candidates[^1];

        // Every row of every candidate revision, table by table. The window is
        // closed at both ends, so this reads no more than the candidates cover
        // however much work sits above them.
        var fetched = new List<(string Table, List<Dictionary<string, object?>> Rows)>();
        var perRevision = new Dictionary<long, int>(candidates.Count);

        foreach (var revision in candidates)
        {
            perRevision[revision] = 0;
        }

        foreach (var table in SyncRedaction.Outbound)
        {
            var sql = new StringBuilder("SELECT * FROM ")
                .Append(Identifier(table))
                .Append(" WHERE rev > :since AND rev <= :through");

            var parameters = new Dictionary<string, object?>
            {
                ["since"] = sinceRev,
                ["through"] = highest,
            };

            if (branchId is not null)
            {
                sql.Append(" AND branch_id = :branch");
                parameters["branch"] = branchId;
            }

            sql.Append(" ORDER BY rev ASC, id ASC");

            var rows = await _db.QueryAsync(sql.ToString(), parameters, cancellationToken).ConfigureAwait(false);

            if (rows.Count == 0)
            {
                continue;
            }

            var materialised = new List<Dictionary<string, object?>>(rows.Count);

            foreach (var row in rows)
            {
                var values = new Dictionary<string, object?>(row.Columns.Count, StringComparer.Ordinal);

                foreach (var column in row.Columns)
                {
                    values[column] = row[column];
                }

                materialised.Add(values);

                var revision = row.Field<long>("rev");

                if (perRevision.ContainsKey(revision))
                {
                    perRevision[revision]++;
                }
            }

            fetched.Add((table, materialised));
        }

        // Spend the budget on whole revisions, and always take the first one.
        var through = candidates[0];
        var taken = perRevision[candidates[0]];

        for (var i = 1; i < candidates.Count; i++)
        {
            if (taken + perRevision[candidates[i]] > limit)
            {
                break;
            }

            through = candidates[i];
            taken += perRevision[candidates[i]];
        }

        var batch = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);
        var count = 0;

        foreach (var (table, rows) in fetched)
        {
            var kept = rows.FindAll(row => Convert.ToInt64(row["rev"], CultureInfo.InvariantCulture) <= through);

            if (kept.Count > 0)
            {
                batch[table] = kept;
                count += kept.Count;
            }
        }

        return new ChangeBatch
        {
            Rows = batch,
            Through = through,
            Count = count,

            // Either a candidate was left behind by the budget, or there were
            // more candidates than this page asked to see.
            HasMore = truncated || through < highest,
        };
    }

    /// <summary>
    /// The revisions this branch holds above a cursor, ascending, across every
    /// synchronised table.
    /// </summary>
    private async Task<List<long>> RevisionsAfterAsync(
        string? branchId,
        long sinceRev,
        int wanted,
        CancellationToken cancellationToken)
    {
        wanted = Math.Max(1, wanted);

        var revisions = new SortedSet<long>();

        // THE CANDIDATE SET AND THE FETCH MUST WALK THE SAME LIST. If this asked
        // All and the fetch asked Outbound, a revision containing only owner-only
        // rows would become a candidate, contribute zero rows to the page, and
        // still advance the cursor past itself — correct here only because
        // nothing was owed, but the kind of agreement that must be deliberate
        // rather than lucky.
        foreach (var table in SyncRedaction.Outbound)
        {
            var sql = new StringBuilder("SELECT DISTINCT rev FROM ")
                .Append(Identifier(table))
                .Append(" WHERE rev > :since");

            var parameters = new Dictionary<string, object?> { ["since"] = sinceRev };

            if (branchId is not null)
            {
                sql.Append(" AND branch_id = :branch");
                parameters["branch"] = branchId;
            }

            // Each table is asked for its own next few revisions only. The merge
            // below is what makes the result global, and the per-table limit is
            // what stops this reading a month of history to build one page.
            sql.Append(" ORDER BY rev ASC LIMIT ").Append(wanted.ToString(CultureInfo.InvariantCulture));

            var rows = await _db.QueryAsync(sql.ToString(), parameters, cancellationToken).ConfigureAwait(false);

            foreach (var row in rows)
            {
                revisions.Add(row.Field<long>("rev"));
            }
        }

        return revisions.Take(wanted).ToList();
    }

    /// <summary>
    /// Apply one row from a peer.
    /// </summary>
    /// <param name="fromCloud">
    /// Who sent it, which decides SYNC-7's tie-break. Set by the RECEIVING node
    /// from its own role — never read from the message, because a peer that could
    /// claim to be the cloud could overwrite the owner's catalogue.
    /// </param>
    /// <remarks>
    /// <para>
    /// THE SENDER'S REVISION IS NEVER STORED. Two nodes' counters are unrelated,
    /// and keeping a foreign one would make this node's own cursors meaningless.
    /// An arriving row is written at revision 0 instead — see the comment at the
    /// assignment for why that, and not a fresh local revision.
    /// </para>
    /// <para>
    /// SYNC-7's TIE-BREAK: for shared setup data a branch's edit loses to a local
    /// row that is already newer; a row from the cloud skips the check entirely,
    /// because the owner is who the SRS says is right.
    /// </para>
    /// </remarks>
    public async Task<ApplyOutcome> ApplyIncomingAsync(
        string table,
        IReadOnlyDictionary<string, object?> row,
        WriteStamp stamp,
        bool fromCloud,
        CancellationToken cancellationToken = default)
    {
        SyncCatalogue.AssertSynced(table);

        if (!row.TryGetValue("id", out var rawId) || rawId is null || rawId.ToString() is not { Length: > 0 } id)
        {
            throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException("An incoming row has no id.");
        }

        // hms_audit_log has no updated_at — it is append-only and nothing ever
        // rewrites a line, so selecting the column is an error on that one table.
        var existing = await _db.QueryOneAsync(
            SyncCatalogue.IsAppendOnly(table)
                ? $"SELECT id FROM {Identifier(table)} WHERE id = :id"
                : $"SELECT id, updated_at, rev FROM {Identifier(table)} WHERE id = :id",
            new Dictionary<string, object?> { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        var columns = new Dictionary<string, object?>(row.Count, StringComparer.Ordinal);

        foreach (var (key, value) in row)
        {
            if (!string.Equals(key, "id", StringComparison.Ordinal))
            {
                columns[key] = value;
            }
        }

        // ── A ROW THAT ARRIVED IS OWED TO NOBODY ────────────────────────────
        //
        // This used to be `stamp.Rev`, on the reasoning in the remarks above —
        // the revision is this node's own, never the sender's. That reasoning is
        // right and the conclusion was wrong, because of what `rev` MEANS on
        // this side: ChangesSinceAsync selects `rev > pushed_through`, so a
        // revision is a position in this node's OUTBOUND queue. Stamping an
        // arriving row with a fresh one put it straight back in that queue.
        //
        // MEASURED, against a live cloud on 14 December 2026. Five consecutive
        // exchanges with nothing whatsoever happening in the hospital:
        //
        //     run 1 | pushed=161 pulled=161 | rev=87 pending=161
        //     run 2 | pushed=161 pulled=161 | rev=88 pending=161
        //     run 3 | pushed=161 pulled=161 | rev=89 pending=161
        //
        // The two sides handed the same 161 rows back and forth for ever: at the
        // default five-minute timer, about 92,000 row transfers a day to move
        // nothing. No clinical content was corrupted — `updated_at` is carried
        // across untouched and the cloud wins every shared row — but the cost
        // that mattered was the COUNT. `pendingRecords` could never reach zero,
        // so the "161 waiting" on the console's sync chip and in `check` was
        // permanently meaningless, and nobody could tell real queued work from
        // the echo.
        //
        // Zero is the schema's own default and says exactly the right thing:
        // this row has never been in an outbound batch and does not need to be.
        // The selector is a strict `>`, and pushed_through is never negative, so
        // a row at 0 is excluded for ever — until somebody EDITS it here, which
        // stamps a real revision through the ordinary write path and queues it.
        //
        // IT IS UNCONDITIONAL, not `fromCloud ? … : …`, and that is the whole
        // rule: every row reaching this method arrived from the one peer this
        // node has. A node with two peers would have to ask "owed to WHICH of
        // them", which is a different design and not this one.
        columns["rev"] = 0L;

        if (existing is null)
        {
            var names = columns.Keys.ToList();

            var sql = new StringBuilder("INSERT INTO ").Append(Identifier(table)).Append(" (\"id\"");

            foreach (var name in names)
            {
                sql.Append(", ").Append(Identifier(name));
            }

            sql.Append(") VALUES (:id");

            foreach (var name in names)
            {
                sql.Append(", :").Append(name);
            }

            sql.Append(')');

            var parameters = new Dictionary<string, object?>(columns) { ["id"] = id };

            await _db.ExecuteAsync(sql.ToString(), parameters, cancellationToken).ConfigureAwait(false);

            return ApplyOutcome.Inserted;
        }

        if (SyncCatalogue.IsShared(table) && !fromCloud)
        {
            var incoming = row.TryGetValue("updated_at", out var sent) ? sent?.ToString() ?? "" : "";
            var local = existing.Field<string>("updated_at") ?? "";

            // String comparison, and that is why LocalStore.Stamp pins one
            // format: 'yyyy-MM-dd HH:mm:ss' sorts lexicographically in the same
            // order it sorts chronologically.
            if (incoming.Length > 0 && local.Length > 0 && string.CompareOrdinal(incoming, local) <= 0)
            {
                return ApplyOutcome.Ignored;
            }
        }

        if (SyncCatalogue.IsAppendOnly(table))
        {
            // A line that already exists is a retried batch, which is exactly
            // what SYNC-5 says must be harmless.
            return ApplyOutcome.Ignored;
        }

        var assignments = new StringBuilder();

        foreach (var name in columns.Keys)
        {
            if (assignments.Length > 0)
            {
                assignments.Append(", ");
            }

            assignments.Append(Identifier(name)).Append(" = :").Append(name);
        }

        var update = new Dictionary<string, object?>(columns) { ["where_id"] = id };

        await _db.ExecuteAsync(
            $"UPDATE {Identifier(table)} SET {assignments} WHERE id = :where_id",
            update,
            cancellationToken).ConfigureAwait(false);

        return ApplyOutcome.Updated;
    }

    /// <summary>
    /// The columns a table actually has.
    /// </summary>
    /// <remarks>
    /// A SENDER ON AN OLDER RELEASE MAY BE MISSING A COLUMN THIS NODE HAS, AND A
    /// NEWER ONE MAY SEND A COLUMN THIS NODE DOES NOT KNOW. Both happen during a
    /// rollout, where machines are upgraded one at a time, so the row is TRIMMED
    /// to what this schema holds rather than killing the batch. Losing one new
    /// column is recoverable; refusing every batch until the last machine is
    /// upgraded is not.
    /// </remarks>
    public async Task<string[]> ColumnsOfAsync(string table, CancellationToken cancellationToken = default)
    {
        SyncCatalogue.AssertSynced(table);

        if (_columns.TryGetValue(table, out var cached))
        {
            return cached;
        }

        var rows = await _db.QueryAsync(
            $"SELECT name FROM pragma_table_info('{table.Replace("'", "''", StringComparison.Ordinal)}')",
            null,
            cancellationToken).ConfigureAwait(false);

        var names = rows
            .Select(row => row.Field<string>("name") ?? "")
            .Where(name => name.Length > 0)
            .ToArray();

        _columns[table] = names;

        return names;
    }

    // ── The node's own bookkeeping ────────────────────────────────────────────

    public async Task<SyncState> StateAsync(string branchId, CancellationToken cancellationToken = default)
    {
        await new UnitOfWork(_db, AlfacodeTeam.ServicePlatform.Ports.SystemClock.Instance, branchId)
            .EnsureStateRowAsync(cancellationToken)
            .ConfigureAwait(false);

        var row = await _db.QueryOneAsync(
            "SELECT current_rev, pushed_through, pulled_through, last_push_at, last_pull_at, "
            + "last_success_at, last_error, last_error_at FROM hms_sync_state WHERE branch_id = :branch",
            new Dictionary<string, object?> { ["branch"] = branchId },
            cancellationToken).ConfigureAwait(false);

        if (row is null)
        {
            throw new RepositoryException("The sync state row vanished.", layer: "repository.hospital.sync");
        }

        return new SyncState
        {
            CurrentRev = row.Field<long>("current_rev"),
            PushedThrough = row.Field<long>("pushed_through"),
            PulledThrough = row.Field<long>("pulled_through"),
            LastPushAt = row.Field<string>("last_push_at"),
            LastPullAt = row.Field<string>("last_pull_at"),
            LastSuccessAt = row.Field<string>("last_success_at"),
            LastError = row.Field<string>("last_error"),
            LastErrorAt = row.Field<string>("last_error_at"),
        };
    }

    /// <summary>
    /// Record that one leg succeeded, and advance its cursor.
    /// </summary>
    /// <remarks>
    /// THE CURSOR MOVES ONLY HERE, AND ONLY ON SUCCESS. That is the whole of
    /// SYNC-4's resumability: a dropped connection costs the batch and nothing
    /// else, because the cursor still points at the last thing the peer
    /// acknowledged. The error is cleared at the same time — a failure that was
    /// fixed should stop being reported, or the admin screen cries wolf for ever.
    /// </remarks>
    public Task RecordSuccessAsync(
        string branchId,
        string leg,
        long through,
        CancellationToken cancellationToken = default)
    {
        var column = leg switch
        {
            "push" => "pushed_through",
            "pull" => "pulled_through",
            _ => throw new ArgumentOutOfRangeException(nameof(leg), leg, "A sync leg is \"push\" or \"pull\"."),
        };

        var at = leg == "push" ? "last_push_at" : "last_pull_at";

        // MAX, NOT ASSIGNMENT, AND THIS IS NOT DEFENSIVENESS — it is a measured
        // failure. A peer with nothing new to send naturally answers `through: 0`
        // (that is what an empty page's cursor is), and a plain assignment then
        // REWINDS this branch to zero. The next exchange re-pulls the entire
        // cloud; on the push side it re-pushes the entire database. Both then
        // happen again on every tick, for ever, and the symptom is a node that
        // works perfectly and saturates the hospital's uplink.
        //
        // A cursor is a high-water mark. It only ever moves forward, so the
        // database — not the caller, and not the peer — is where that is
        // guaranteed.
        return _db.ExecuteAsync(
            $"UPDATE hms_sync_state SET {column} = MAX({column}, :through), {at} = :now, "
            + "last_success_at = :now, "
            + "last_error = NULL, last_error_at = NULL, updated_at = :now WHERE branch_id = :branch",
            new Dictionary<string, object?>
            {
                ["through"] = through,
                ["now"] = Now(),
                ["branch"] = branchId,
            },
            cancellationToken);
    }

    /// <summary>Record a failure in words the admin screen shows — SYNC-9.</summary>
    public Task RecordErrorAsync(string branchId, string error, CancellationToken cancellationToken = default) =>
        _db.ExecuteAsync(
            "UPDATE hms_sync_state SET last_error = :error, last_error_at = :now, updated_at = :now "
            + "WHERE branch_id = :branch",
            new Dictionary<string, object?>
            {
                // Bounded, because this is written into a row that a status
                // endpoint returns, and an exception chain from a transport can
                // be thousands of characters of stack.
                ["error"] = error.Length > 1000 ? error[..1000] : error,
                ["now"] = Now(),
                ["branch"] = branchId,
            },
            cancellationToken);


    private static string Now() => Hospital.Data.LocalStore.Stamp(DateTimeOffset.UtcNow);

    /// <summary>
    /// An identifier, quoted.
    /// </summary>
    /// <remarks>
    /// Every table name reaching this method has been through
    /// <see cref="SyncCatalogue.AssertSynced"/> or comes from the catalogue
    /// itself, so it is one of 76 fixed strings. The quoting is the second line
    /// of that defence, not the first.
    /// </remarks>
    private static string Identifier(string name) =>
        "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
