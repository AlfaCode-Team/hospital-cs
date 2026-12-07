using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Hospital.Sync.Domain;

/// <summary>
/// A row one side refused, kept so a person can do something about it.
/// </summary>
/// <remarks>
/// <para>
/// WHY THIS IS A RECORD AND NOT A STRING. A rejection used to reach
/// <c>SyncOutcome.Errors</c> as a sentence and nowhere else: the push cursor
/// advanced past the row — correctly, because a row the cloud will never accept
/// would otherwise bury every later row behind it for ever — and then the same
/// leg called <c>RecordSuccessAsync</c>, which sets <c>last_error</c> back to
/// NULL. So the only surviving trace was one line in a log file, and if the
/// five-minute timer did the sync rather than a person pressing a button,
/// nobody was looking at it.
/// </para>
/// <para>
/// THAT IS NOT A LOGGING PROBLEM, IT IS A DATA-LOSS PROBLEM. The tables that
/// can be refused include <c>hms_payments</c> and <c>hms_bills</c>. A payment
/// taken at a branch, refused by the cloud and silently dropped is money that
/// happened and does not exist anywhere — and the branch's own copy still shows
/// it, so the two sides disagree with nothing reporting it.
/// </para>
/// <para>
/// So the whole row is kept, as JSON, with the reason. The remedy for the
/// collision that actually happens — two offline nodes both creating a user
/// called <c>admin</c> — is for a person to rename one and submit it again, and
/// they cannot do that from a row id alone.
/// </para>
/// </remarks>
public sealed record SyncRejection
{
    /// <summary>"push" — the cloud refused ours. "pull" — we refused the cloud's.</summary>
    public required string Direction { get; init; }

    public string? Table { get; init; }

    public string? RowId { get; init; }

    public long? Rev { get; init; }

    public required string Reason { get; init; }

    /// <summary>The refused row, or null when the sender did not identify one.</summary>
    public IReadOnlyDictionary<string, object?>? Row { get; init; }

    public const string Push = "push";

    public const string Pull = "pull";

    /// <summary>The sentence an administrator reads.</summary>
    public string Describe() =>
        $"{Table ?? "?"} {RowId ?? "?"}: {(Reason.Length == 0 ? "refused without a reason" : Reason)}";

    /// <summary>
    /// The row as JSON for the <c>payload</c> column, or null.
    /// </summary>
    /// <remarks>
    /// A ROW THAT WILL NOT SERIALISE MUST NOT LOSE THE REJECTION. The reason and
    /// the id are the half that matters; returning null here keeps them.
    /// </remarks>
    public string? Payload()
    {
        if (Row is null || Row.Count == 0)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Serialize(Row);
        }
        catch (NotSupportedException)
        {
            return null;
        }
    }
}
