using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data.Printing;

/// <summary>One rendered document waiting for, or finished with, a printer.</summary>
public sealed record PrintJob
{
    public const string Pending = "pending";

    public const string Delivered = "delivered";

    /// <summary>Given up on by a person, not by the node.</summary>
    public const string Abandoned = "abandoned";

    public string Id { get; init; } = "";

    /// <summary>The <c>hms_print_log</c> row this job is the paper for.</summary>
    public string? PrintLogId { get; init; }

    public string? PrinterId { get; init; }

    public required string Document { get; init; }

    public required string DocumentId { get; init; }

    public int Copy { get; init; } = 1;

    public required string Kind { get; init; }

    public byte[] Payload { get; init; } = [];

    public string State { get; init; } = Pending;

    public int Attempts { get; init; }

    public string? LastError { get; init; }

    public string QueuedAt { get; init; } = "";

    public string? QueuedBy { get; init; }

    public string? DeliveredAt { get; init; }

    /// <summary>What a spooler or a folder should call this job.</summary>
    public string Title =>
        Copy > 1
            ? $"{Document} {DocumentId} (copy {Copy})"
            : $"{Document} {DocumentId}";

    public PrintPayload ToPayload() =>
        new() { Kind = Kind, Bytes = Payload, Title = Title };
}

/// <summary>
/// Documents that have been rendered but have not reached paper —
/// <c>node_print_queue</c>.
/// </summary>
/// <remarks>
/// <para>
/// PRN-5: "If the printer is offline, the app shows an error and allows retry or
/// save as PDF. It never loses the sale." This table is what makes the last
/// sentence true. The payment is committed, the document is rendered, and then
/// the bytes are parked here until a printer takes them — so a thermal printer
/// switched off over lunch costs a delay and not a receipt.
/// </para>
/// <para>
/// THE RENDERED BYTES ARE STORED, NOT THE INPUTS. Re-rendering on retry would
/// re-read a bill that may have been edited in between, and the paper that
/// finally came out would not be the receipt the cashier read aloud. What was
/// rendered is what prints, months later if necessary.
/// </para>
/// <para>
/// NOTHING HERE IS DELETED ON SUCCESS. A delivered row is the evidence that the
/// bytes in it are the bytes that printed, which is the only way to answer "is
/// the receipt the patient is holding the one we issued".
/// </para>
/// </remarks>
public sealed class PrintQueue
{
    private const string Columns =
        "id, print_log_id, printer_id, document, document_id, copy, kind, payload, state, "
        + "attempts, last_error, queued_at, queued_by, delivered_at";

    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;

    public PrintQueue(IDatabasePort db, IClockPort clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>Park a job. Returns its id.</summary>
    public async Task<string> AddAsync(PrintJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        var id = string.IsNullOrWhiteSpace(job.Id) ? UnitOfWork.NewId() : job.Id;

        await _db.ExecuteAsync(
            """
            INSERT INTO node_print_queue
                (id, print_log_id, printer_id, document, document_id, copy, kind, payload,
                 state, attempts, last_error, queued_at, queued_by, delivered_at)
            VALUES
                (:id, :print_log_id, :printer_id, :document, :document_id, :copy, :kind, :payload,
                 :state, :attempts, :last_error, :queued_at, :queued_by, :delivered_at)
            """,
            new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = id,
                ["print_log_id"] = job.PrintLogId,
                ["printer_id"] = job.PrinterId,
                ["document"] = job.Document,
                ["document_id"] = job.DocumentId,
                ["copy"] = job.Copy,
                ["kind"] = job.Kind,
                ["payload"] = job.Payload,
                ["state"] = job.State,
                ["attempts"] = job.Attempts,
                ["last_error"] = job.LastError,
                ["queued_at"] = string.IsNullOrEmpty(job.QueuedAt)
                    ? LocalStore.Stamp(_clock.UtcNow)
                    : job.QueuedAt,
                ["queued_by"] = job.QueuedBy,
                ["delivered_at"] = job.DeliveredAt,
            },
            cancellationToken).ConfigureAwait(false);

        return id;
    }

    /// <summary>It printed.</summary>
    public Task DeliveredAsync(string id, CancellationToken cancellationToken = default) =>
        _db.ExecuteAsync(
            "UPDATE node_print_queue SET state = :state, delivered_at = :at, "
            + "attempts = attempts + 1, last_error = NULL WHERE id = :id",
            new Dictionary<string, object?>(3)
            {
                ["state"] = PrintJob.Delivered,
                ["at"] = LocalStore.Stamp(_clock.UtcNow),
                ["id"] = id,
            },
            cancellationToken);

    /// <summary>
    /// It did not print, and it stays pending.
    /// </summary>
    /// <remarks>
    /// STILL PENDING, DELIBERATELY. A failure here is "the printer is off", and
    /// a job that moved itself out of the queue on the first failure would need
    /// somebody to find it again. Only a person abandons a job — see
    /// <see cref="AbandonAsync"/>.
    /// </remarks>
    public Task FailedAsync(string id, string problem, CancellationToken cancellationToken = default) =>
        _db.ExecuteAsync(
            "UPDATE node_print_queue SET attempts = attempts + 1, last_error = :problem WHERE id = :id",
            new Dictionary<string, object?>(2) { ["problem"] = problem, ["id"] = id },
            cancellationToken);

    /// <summary>
    /// Somebody has decided this will never print.
    /// </summary>
    /// <remarks>
    /// THE COPY NUMBER IS RELEASED BY THE CALLER, not here. Abandoning the paper
    /// means the print did not happen, so the <c>hms_print_log</c> row has to be
    /// voided or the next attempt comes out stamped DUPLICATE — and that
    /// decision belongs with the service that owns the log, not with a queue
    /// table. <c>PrintService.AbandonAsync</c> does both.
    /// </remarks>
    public Task AbandonAsync(string id, CancellationToken cancellationToken = default) =>
        _db.ExecuteAsync(
            "UPDATE node_print_queue SET state = :state WHERE id = :id AND state = :pending",
            new Dictionary<string, object?>(3)
            {
                ["state"] = PrintJob.Abandoned,
                ["pending"] = PrintJob.Pending,
                ["id"] = id,
            },
            cancellationToken);

    public async Task<PrintJob?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        var row = await _db.QueryOneAsync(
            "SELECT " + Columns + " FROM node_print_queue WHERE id = :id",
            new Dictionary<string, object?>(1) { ["id"] = id },
            cancellationToken).ConfigureAwait(false);

        return row is null ? null : Read(row);
    }

    /// <summary>
    /// Jobs still waiting, oldest first.
    /// </summary>
    /// <remarks>
    /// OLDEST FIRST, because a queue of receipts is a queue of people and the
    /// one who has been waiting longest is the one at the counter.
    /// </remarks>
    public async Task<IReadOnlyList<PrintJob>> PendingAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.QueryAsync(
            "SELECT " + Columns + " FROM node_print_queue WHERE state = :state "
            + "ORDER BY queued_at, id LIMIT :limit",
            new Dictionary<string, object?>(2)
            {
                ["state"] = PrintJob.Pending,
                ["limit"] = Math.Clamp(limit, 1, 500),
            },
            cancellationToken).ConfigureAwait(false);

        var jobs = new List<PrintJob>(rows.Count);

        foreach (var row in rows)
        {
            jobs.Add(Read(row));
        }

        return jobs;
    }

    /// <summary>How many are waiting — what the console shows as a badge.</summary>
    public async Task<int> PendingCountAsync(CancellationToken cancellationToken = default)
    {
        var total = await _db.ScalarAsync<long>(
            "SELECT COUNT(*) FROM node_print_queue WHERE state = :state",
            new Dictionary<string, object?>(1) { ["state"] = PrintJob.Pending },
            cancellationToken).ConfigureAwait(false);

        return (int)total;
    }

    private static PrintJob Read(IDataRow row) => new()
    {
        Id = row.Field<string>("id") ?? "",
        PrintLogId = row.Field<string>("print_log_id"),
        PrinterId = row.Field<string>("printer_id"),
        Document = row.Field<string>("document") ?? "",
        DocumentId = row.Field<string>("document_id") ?? "",
        Copy = row.Field<int>("copy", 1),
        Kind = row.Field<string>("kind") ?? PrintPayload.TextKind,
        Payload = row.Field<byte[]>("payload") ?? [],
        State = row.Field<string>("state") ?? PrintJob.Pending,
        Attempts = row.Field<int>("attempts"),
        LastError = row.Field<string>("last_error"),
        QueuedAt = row.Field<string>("queued_at") ?? "",
        QueuedBy = row.Field<string>("queued_by"),
        DeliveredAt = row.Field<string>("delivered_at"),
    };
}
