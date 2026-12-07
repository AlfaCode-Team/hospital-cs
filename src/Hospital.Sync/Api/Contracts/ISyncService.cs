using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Hospital.Sync.Api.Contracts;

/// <summary>What a node did, or tried to do, in one exchange.</summary>
public sealed record SyncOutcome
{
    /// <summary>Rows handed to the cloud.</summary>
    public int Pushed { get; init; }

    /// <summary>Rows the cloud handed back and this node applied.</summary>
    public int Pulled { get; init; }

    /// <summary>
    /// What went wrong, in words an administrator can act on.
    /// </summary>
    /// <remarks>
    /// A FAILED EXCHANGE IS A RESULT, NOT AN EXCEPTION. The timer that drives
    /// this has nobody on the stack to catch anything, and a branch that cannot
    /// reach the cloud must keep working (SYNC-1). So the errors are carried
    /// back and recorded, and the caller decides whether anyone is told.
    /// </remarks>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>True when the push leg still has rows waiting after this run.</summary>
    public bool HasMore { get; init; }

    public bool Succeeded => Errors.Count == 0;
}

/// <summary>SYNC-9's three facts, as the admin screen shows them.</summary>
public sealed record SyncStatus
{
    public string BranchCode { get; init; } = "";

    public bool PeerConfigured { get; init; }

    public long CurrentRev { get; init; }

    public long PushedThrough { get; init; }

    public long PulledThrough { get; init; }

    /// <summary>"number of records waiting", counted across every synced table.</summary>
    public int PendingRecords { get; init; }

    /// <summary>
    /// Rows one side refused that nobody has dealt with.
    /// </summary>
    /// <remarks>
    /// ON THE STATUS, SO IT CANNOT BE MISSED. This is the number that used to be
    /// zero-by-construction because a rejection was never written down. A node
    /// with one of these is a node whose copy of the hospital's data and the
    /// cloud's disagree, and nothing else on this screen says so — the cursors
    /// are both current and <c>last_error</c> was cleared by the same leg that
    /// reported the refusal.
    /// </remarks>
    public int RejectedRecords { get; init; }

    public string? LastSuccessAt { get; init; }

    public string? LastPushAt { get; init; }

    public string? LastPullAt { get; init; }

    public string? LastError { get; init; }

    public string? LastErrorAt { get; init; }

    /// <summary>Sync has not succeeded for more than 24 hours, and work is waiting.</summary>
    public bool IsStale { get; init; }
}

/// <summary>
/// Two-way synchronisation between this node and the cloud — SRS 7.
/// </summary>
/// <remarks>
/// <para>
/// THIS NODE IS A BRANCH, AND ONLY A BRANCH. The PHP implementation runs both
/// roles off one environment variable because the same code serves and receives;
/// this one dials out and never answers. That is not a shortcut — a node sitting
/// in a hospital behind a domestic router has no reachable address, which is the
/// whole reason the exchange is initiated from this side.
/// </para>
/// <para>
/// NOTHING HERE IS ON THE PATH OF A CLINICAL OR CASH OPERATION (SYNC-1). The
/// node writes to its local database and returns; this runs afterwards, on a
/// timer, and can be down for a week without a till stopping.
/// </para>
/// </remarks>
/// <summary>A refused row, as the node screen shows one.</summary>
public sealed record RejectDto
{
    public string Id { get; init; } = "";

    /// <summary>"push" — the cloud refused ours. "pull" — we refused the cloud's.</summary>
    public string Direction { get; init; } = "";

    public string? Table { get; init; }

    public string? RowId { get; init; }

    public long? Rev { get; init; }

    public string Reason { get; init; } = "";

    /// <summary>The whole refused row, as JSON — the only thing that makes it re-submittable.</summary>
    public string? Payload { get; init; }

    public string OccurredAt { get; init; } = "";
}

public interface ISyncService
{
    /// <summary>Rows one side refused and nobody has dealt with, newest first.</summary>
    Task<IReadOnlyList<RejectDto>> RejectsAsync(int limit = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// Mark a refused row as dealt with.
    /// </summary>
    /// <remarks>
    /// CLEARED, NOT DELETED, AND IT DOES NOT RESEND ANYTHING. Clearing says "a
    /// person has seen this"; the remedy for the collision that causes it is to
    /// rename something and save it again, which is an edit, not a retry.
    /// </remarks>
    Task<bool> ClearRejectAsync(string id, string? userId, CancellationToken cancellationToken = default);

    /// <summary>Last success, records waiting, last error.</summary>
    Task<SyncStatus> StatusAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Exchange with the cloud once: push this branch's work, then pull the
    /// owner's setup data.
    /// </summary>
    /// <remarks>
    /// PUSH FIRST, ALWAYS. The branch's own work is the data that exists nowhere
    /// else in the world; shared data coming down can always be fetched again.
    /// If only one leg can run before the connection drops, it must be that one.
    /// </remarks>
    Task<SyncOutcome> SyncNowAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Push, pull, repeat until the cloud says there is nothing more.
    /// </summary>
    /// <param name="maxRounds">
    /// A ceiling, because a node that has been offline for a month has more
    /// pages than one timer tick should spend. Reaching it is normal and is
    /// reported through <see cref="SyncOutcome.HasMore"/>, not as an error.
    /// </param>
    Task<SyncOutcome> DrainAsync(int maxRounds = 20, CancellationToken cancellationToken = default);
}
