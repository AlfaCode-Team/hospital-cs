using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

/// <summary>
/// SRS 3.4's audit log, written so the owner can actually read it.
/// </summary>
/// <remarks>
/// <para>
/// TWO RULES, BOTH LEARNED ON THE CLOUD SIDE AND BOTH COPIED HERE ON PURPOSE —
/// see <c>hkm-plugin-hospital/Application/Support/AuditTrail.php</c>, whose
/// class note records what went wrong there.
/// </para>
/// <para>
/// 1. EACH LINE GETS ITS OWN TRANSACTION, AND THEREFORE ITS OWN REVISION. A pull
///    is "every row whose <c>rev</c> is above the cursor you hold", and the
///    lowest cursor anyone can hold is zero — so a line written with
///    <c>rev = 0</c> satisfies <c>rev &gt; 0</c> never and stays on this branch
///    for ever. On the cloud that was thirty-three audit calls a day the owner
///    could not see, with nothing reporting a problem.
/// </para>
/// <para>
/// 2. IT NEVER THROWS. The obvious fix to rule 1 — write the line inside the
///    operation's own transaction — is the wrong one: an audit insert that
///    poisoned the transaction would roll back a sale and report success. A
///    missing line is bad; a till that will not open because logging is unhappy
///    is worse. So a failure here is swallowed and logged, and the operation it
///    describes stands.
/// </para>
/// <para>
/// WHAT IS LOGGED IS WHAT THE CLOUD LOGS, with the same action strings
/// (<c>patient.registered</c>, <c>visit.opened</c>, <c>login.success</c>, …).
/// This table synchronises, so the owner reads branch lines and cloud lines in
/// one list; two spellings of one event would read as two different events.
/// Moves are deliberately NOT audited here, because the cloud does not audit
/// them either — <c>hms_visit_status_log</c> is the record of a move, and a
/// second one would double every handover in the list.
/// </para>
/// </remarks>
public sealed class AuditTrail
{
    private readonly IDatabasePort _db;
    private readonly UnitOfWork _work;
    private readonly ILoggerPort? _logger;

    public AuditTrail(IDatabasePort db, UnitOfWork work, ILoggerPort? logger = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _work = work ?? throw new ArgumentNullException(nameof(work));
        _logger = logger;
    }

    /// <summary>Record one line. Never throws.</summary>
    /// <param name="action">
    /// The cloud's spelling — <c>entity.verb_in_past_tense</c>. Checked against
    /// <c>hkm-plugin-hospital</c>'s own strings rather than invented here.
    /// </param>
    /// <param name="details">
    /// Stored as JSON. For an edit, record what it was BEFORE as well as which
    /// fields moved: knowing a phone number changed is of no use without knowing
    /// what it changed from (FR-1.6).
    /// </param>
    public async Task RecordAsync(
        string action,
        string? entity,
        string? entityId,
        string? userId,
        string? username,
        IReadOnlyDictionary<string, object?>? details = null,
        string? ip = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // ITS OWN WriteAsync, NOT THE CALLER'S STAMP. That is the whole point
            // of this class; see rule 1 in the class note.
            await _work.WriteAsync(
                userId,
                async stamp =>
                {
                    // hms_audit_log is APPEND-ONLY — it has no updated_at,
                    // updated_by or is_voided, so the usual InsertColumns() set
                    // does not fit it. Built by hand, against the table.
                    var values = new Dictionary<string, object?>(10, StringComparer.Ordinal)
                    {
                        ["id"] = UnitOfWork.NewId(),
                        ["branch_id"] = stamp.BranchId,
                        ["user_id"] = userId,
                        ["username"] = username,
                        ["action"] = action,
                        ["entity"] = entity,
                        ["entity_id"] = entityId,
                        ["details"] = Describe(details),
                        ["ip"] = ip,
                        ["rev"] = stamp.Rev,
                        ["created_at"] = stamp.At,
                    };

                    var columns = new List<string>(values.Keys);

                    await _db.ExecuteAsync(
                        $"INSERT INTO hms_audit_log ({string.Join(", ", columns.ConvertAll(c => "\"" + c + "\""))}) "
                        + $"VALUES ({string.Join(", ", columns.ConvertAll(c => ":" + c))})",
                        values,
                        cancellationToken).ConfigureAwait(false);

                    return 0;
                },
                cancellationToken).ConfigureAwait(false);

            // THE ACT IS NOW EXPLAINED. Only after the line is actually in the
            // table: marked before the write, a failure caught below would leave
            // the act recorded as audited and the fallback would not fire —
            // turning rule 2's deliberately swallowed failure into a silent one.
            WriteLedger.NoteAudit();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // See rule 2. Logged at Warning because a log that has stopped
            // recording is worth investigating even though nothing is broken.
            _logger?.Log(
                LogLevel.Warning,
                "hospital.audit_line_lost",
                new Dictionary<string, object?>(3)
                {
                    ["action"] = action,
                    ["entityId"] = entityId,
                    ["error"] = e.Message,
                });
        }
    }

    /// <summary>
    /// The details column: compact JSON, or null when there is nothing to say.
    /// </summary>
    /// <remarks>
    /// NULL RATHER THAN "{}" when empty, so a reader can tell "no detail was
    /// recorded" from "a detail was recorded and it was empty" — and so the
    /// column matches what the cloud writes for the same action.
    /// </remarks>
    private static string? Describe(IReadOnlyDictionary<string, object?>? details)
    {
        if (details is null || details.Count == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Serialize(details);
        }
        catch (NotSupportedException)
        {
            // A value that will not serialise must not lose the whole line.
            return null;
        }
    }
}
