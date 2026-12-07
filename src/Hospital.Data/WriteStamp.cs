using System;
using System.Collections.Generic;

namespace Hospital.Data;

/// <summary>
/// The SRS 6.1 columns, carried as one value so no write can forget one.
/// </summary>
/// <remarks>
/// <para>
/// "Every table has: branch_id, created_at, created_by, updated_at, updated_by,
/// is_voided and a sync version field."
/// </para>
/// <para>
/// A STAMP IS MINTED ONCE PER TRANSACTION, with the revision taken inside it,
/// and every row written in that transaction carries the same one. That is
/// deliberate and load-bearing: a visit, its first status-log entry and its bill
/// all belong to one act and must cross to the cloud TOGETHER. Split across two
/// revisions, a pull page could cut between them and leave the cloud holding a
/// bill whose visit has not arrived — and because the cursor would have moved
/// past both, it would never arrive.
/// </para>
/// </remarks>
public sealed record WriteStamp
{
    private WriteStamp(string? branchId, string? userId, string deviceId, string at, long rev)
    {
        BranchId = branchId;
        UserId = userId;
        DeviceId = deviceId;
        At = at;
        Rev = rev;
    }

    public string? BranchId { get; }

    public string? UserId { get; }

    public string DeviceId { get; }

    /// <summary>'yyyy-MM-dd HH:mm:ss', UTC — see <see cref="LocalStore.Stamp"/>.</summary>
    public string At { get; }

    /// <summary>The revision reserved for this transaction, inside it.</summary>
    public long Rev { get; }

    public static WriteStamp Of(
        string? branchId,
        string? userId,
        string deviceId,
        DateTimeOffset at,
        long rev) =>
        new(branchId, userId, deviceId, LocalStore.Stamp(at), rev);

    /// <summary>
    /// A stamp for a row written on behalf of another machine — a sync push,
    /// where <c>created_by</c> is the original author and the revision is this
    /// branch's own.
    /// </summary>
    public WriteStamp AsDevice(string deviceId) => new(BranchId, UserId, deviceId, At, Rev);

    public WriteStamp WithRev(long rev) => new(BranchId, UserId, DeviceId, At, rev);

    /// <summary>The columns every INSERT carries.</summary>
    public Dictionary<string, object?> InsertColumns() => new(8, StringComparer.Ordinal)
    {
        ["branch_id"] = BranchId,
        ["rev"] = Rev,
        ["device_id"] = DeviceId,
        ["is_voided"] = 0,
        ["created_at"] = At,
        ["created_by"] = UserId,
        ["updated_at"] = At,
        ["updated_by"] = UserId,
    };

    /// <summary>
    /// The columns every UPDATE carries.
    /// </summary>
    /// <remarks>
    /// <c>created_at</c> and <c>created_by</c> are absent ON PURPOSE: an update
    /// that rewrote them would erase who registered a patient the first time a
    /// receptionist corrected a spelling.
    /// </remarks>
    public Dictionary<string, object?> UpdateColumns() => new(4, StringComparer.Ordinal)
    {
        ["rev"] = Rev,
        ["device_id"] = DeviceId,
        ["updated_at"] = At,
        ["updated_by"] = UserId,
    };
}
