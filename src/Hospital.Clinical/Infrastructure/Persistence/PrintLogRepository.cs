using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;

namespace Hospital.Clinical.Infrastructure.Persistence;

/// <summary>
/// <c>hms_print_log</c> — what was printed, when, and by whom.
/// </summary>
/// <remarks>
/// APPEND ONLY, LIKE THE AUDIT LOG. A print happened or it did not; there is
/// nothing to amend afterwards. So the insert is written out rather than going
/// through a generic row writer that would offer an update nothing should call.
/// </remarks>
public sealed class PrintLogRepository
{
    private readonly IDatabasePort _db;

    public PrintLogRepository(IDatabasePort db) => _db = db;

    /// <summary>
    /// How many live prints of this document already exist.
    /// </summary>
    /// <remarks>
    /// THE COUNT IS THE DECISION, as on the cloud — no flag is kept anywhere. A
    /// stored "has been printed" boolean would have to be maintained by every
    /// path that prints, and the one that forgets produces a second original.
    /// </remarks>
    public async Task<int> CountAsync(
        string document,
        string documentId,
        CancellationToken cancellationToken = default)
    {
        var total = await _db
            .ScalarAsync<long>(
                "SELECT COUNT(*) FROM hms_print_log "
                + "WHERE document = :doc AND document_id = :id AND is_voided = 0",
                new Dictionary<string, object?>(2) { ["doc"] = document, ["id"] = documentId },
                cancellationToken)
            .ConfigureAwait(false);

        return (int)total;
    }

    public async Task InsertAsync(
        string id,
        string document,
        string documentId,
        bool isDuplicate,
        string? printer,
        WriteStamp stamp,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stamp);

        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["document"] = document,
            ["document_id"] = documentId,

            // PRN-6: "per-PC default printer". This was a hard-coded null for
            // as long as the browser did the printing — a print dialogue chooses
            // the printer and never tells the page which one it was, so any
            // value would have been fiction. The node sends the bytes itself
            // now, so it knows, and "which printer did this come out of" is the
            // first question asked when a receipt cannot be found.
            //
            // Still nullable: a document rendered with no printer configured at
            // all is logged, because the clerk may still put it through the
            // browser.
            ["printer"] = printer,
            ["is_duplicate"] = isDuplicate ? 1 : 0,
            ["printed_by"] = stamp.UserId,
            ["printed_at"] = stamp.At,
        };

        foreach (var (column, value) in stamp.InsertColumns())
        {
            row[column] = value;
        }

        var columns = new List<string>(row.Keys);

        var sql = "INSERT INTO hms_print_log (\"" + string.Join("\", \"", columns) + "\") VALUES (:"
            + string.Join(", :", columns) + ")";

        await _db.ExecuteAsync(sql, row, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Take back a print that never reached paper.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THIS IS WHAT RELEASES THE COPY NUMBER, and it is the reason the node can
    /// own delivery at all. <see cref="CountAsync"/> counts non-voided rows, so
    /// voiding this one makes the next attempt an ORIGINAL again.
    /// </para>
    /// <para>
    /// WITHOUT IT, A PRINTER THAT WAS SWITCHED OFF PRODUCES A FRAUD PROBLEM. The
    /// log row is written before the bytes are sent — it has to be, because the
    /// copy number is printed ON the document — so a failed delivery has already
    /// consumed copy 1. The retry would then come out stamped DUPLICATE for a
    /// receipt the patient never received, and a patient holding a receipt marked
    /// DUPLICATE for a payment made once is a dispute with the cashier.
    /// </para>
    /// <para>
    /// THE COLUMN SET IS THE CLOUD'S <c>voidRow()</c>, field for field,
    /// including the <c>is_voided = 0</c> guard — so voiding twice reports
    /// "already done" rather than rewriting who did it and when.
    /// </para>
    /// </remarks>
    public Task<int> VoidAsync(
        string id,
        string reason,
        WriteStamp stamp,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stamp);

        return _db.ExecuteAsync(
            """
            UPDATE hms_print_log
               SET is_voided = 1, void_reason = :reason, voided_by = :voided_by, voided_at = :voided_at,
                   rev = :rev, device_id = :device_id, updated_at = :updated_at, updated_by = :updated_by
             WHERE id = :where_id AND is_voided = 0
            """,
            new Dictionary<string, object?>
            {
                ["reason"] = reason,
                ["voided_by"] = stamp.UserId,
                ["voided_at"] = stamp.At,
                ["rev"] = stamp.Rev,
                ["device_id"] = stamp.DeviceId,
                ["updated_at"] = stamp.At,
                ["updated_by"] = stamp.UserId,
                ["where_id"] = id,
            },
            cancellationToken);
    }
}
