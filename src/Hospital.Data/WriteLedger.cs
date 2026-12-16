using System;
using System.Threading;

namespace Hospital.Data;

/// <summary>
/// Whether the act now running changed anything, and whether it said so.
/// </summary>
/// <remarks>
/// <para>
/// THIS EXISTS SO THAT NO WRITE CAN BE SILENT. Services audit by name —
/// <c>patient.registered</c>, <c>visit.opened</c> — and that is what the owner
/// wants to read. But a service that forgets, or one written next year, commits
/// a change nobody can attribute, and nothing reports a problem. The ledger
/// records the two facts a fallback needs: something was written, and no audit
/// line was recorded for it. <see cref="AuditFallbackStage"/> acts on them.
/// </para>
/// <para>
/// WHY AMBIENT AND NOT INJECTED. <see cref="UnitOfWork"/> is CONSTRUCTED by each
/// module rather than resolved — the kernel keeps one owner per type, so Clinical
/// binds it and Screens builds its own copy (see <c>ScreensModule.Register</c>).
/// There is therefore no per-action instance to ask, and no constructor to thread
/// a ledger through without touching every module. An ambient value reaches all
/// of them without changing one signature.
/// </para>
/// <para>
/// WHY <see cref="AsyncLocal{T}"/> AND NOT A STATIC FIELD. A static would be
/// shared by every request in the process, so two tablets writing at once would
/// read each other's marks and the node would attribute one clerk's change to
/// another's action — a wrong audit line, which is worse than a missing one.
/// AsyncLocal flows down one request's await chain and no further, so each act
/// sees only its own. The earlier design compared <c>hms_sync_state.current_rev</c>
/// before and after an action instead; it was abandoned for exactly this reason,
/// and it cost two queries per request that this costs nothing.
/// </para>
/// <para>
/// NOTHING HERE TOUCHES THE DATABASE. It is two booleans. A ledger that is not
/// open — a job, a CLI command, a test calling a service directly — makes every
/// method on this class a no-op rather than an error, because recording the
/// bookkeeping is not a precondition of doing the work.
/// </para>
/// </remarks>
public sealed class WriteLedger
{
    private static readonly AsyncLocal<WriteLedger?> Ambient = new();

    private WriteLedger()
    {
    }

    /// <summary>The ledger for the act now running, if one was opened.</summary>
    public static WriteLedger? Current => Ambient.Value;

    /// <summary>Something was written and committed.</summary>
    public bool Wrote { get; private set; }

    /// <summary>An audit line was recorded for it.</summary>
    public bool Audited { get; private set; }

    /// <summary>
    /// A change was committed without an audit line to explain it.
    /// </summary>
    public bool IsSilent => Wrote && !Audited;

    /// <summary>
    /// Open a ledger for one act, and close it again when the scope is disposed.
    /// </summary>
    /// <remarks>
    /// THE PREVIOUS VALUE IS RESTORED, NOT CLEARED. Nesting is not expected — an
    /// action is not run inside another action — but a scope that cleared on exit
    /// would silently stop recording for the remainder of an outer act if one ever
    /// appeared, which is the failure this class exists to prevent.
    /// </remarks>
    public static Scope Begin()
    {
        var previous = Ambient.Value;
        var ledger = new WriteLedger();
        Ambient.Value = ledger;

        return new Scope(ledger, previous);
    }

    /// <summary>Record that a transaction committed. Called by <see cref="UnitOfWork"/>.</summary>
    public static void NoteWrite()
    {
        if (Ambient.Value is { } ledger)
        {
            ledger.Wrote = true;
        }
    }

    /// <summary>
    /// Record that an audit line was written for this act.
    /// </summary>
    /// <remarks>
    /// An audit line is itself a write, so this leaves <see cref="Wrote"/> alone
    /// rather than trying to discount it: <see cref="IsSilent"/> asks whether the
    /// act was EXPLAINED, and a line that explains it answers that whatever else
    /// was written.
    /// </remarks>
    public static void NoteAudit()
    {
        if (Ambient.Value is { } ledger)
        {
            ledger.Audited = true;
        }
    }

    /// <summary>The open ledger, closed on dispose.</summary>
    public readonly struct Scope : IDisposable
    {
        private readonly WriteLedger _ledger;
        private readonly WriteLedger? _previous;

        internal Scope(WriteLedger ledger, WriteLedger? previous)
        {
            _ledger = ledger;
            _previous = previous;
        }

        /// <summary>What was recorded while this scope was open.</summary>
        public WriteLedger Ledger => _ledger;

        public void Dispose() => Ambient.Value = _previous;
    }
}
