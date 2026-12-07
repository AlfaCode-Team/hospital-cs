using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data;

namespace Hospital.Clinical.Infrastructure.Persistence;

/// <summary>
/// The branch's own counters: patient numbers, visit numbers, receipt numbers.
/// </summary>
/// <remarks>
/// <para>
/// THIS IS WHY THE NODE CAN TRADE WHILE OFFLINE, and it is worth being explicit
/// about. <c>hms_number_sequences</c> is one of exactly three tables that do NOT
/// synchronise. Each branch owns its counters outright, so this node can issue
/// the next patient number with no network at all — and a cloud copy overwriting
/// one would issue a receipt number twice, which is the single failure that
/// numbering exists to prevent.
/// </para>
/// <para>
/// THE BRANCH CODE IS IN THE NUMBER, which is what keeps two offline branches
/// from colliding without either asking the other. <c>RS-P-000412</c> is
/// branch RS's four-hundred-and-twelfth patient and can be nothing else.
/// </para>
/// <para>
/// IT MUST BE CALLED INSIDE A TRANSACTION. The read-modify-write is one UPDATE
/// followed by one SELECT, so it is safe against another writer; what it is not
/// safe against is being rolled back by the caller after the number has been
/// handed out, which simply burns a number. A gap in receipt numbers is a
/// question an auditor asks, so the caller taking a number should be the same
/// act that commits the row using it.
/// </para>
/// </remarks>
public sealed class NumberSequence
{
    /// <summary>Kinds, as the PHP side spells them.</summary>
    public const string Patient = "patient";
    public const string Visit = "visit";

    private readonly IDatabasePort _db;
    private readonly IClockPort _clock;

    public NumberSequence(IDatabasePort db, IClockPort clock)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>Take the next number of <paramref name="kind"/> for a branch.</summary>
    public async Task<string> NextAsync(
        string branchId,
        string branchCode,
        string kind,
        CancellationToken cancellationToken = default)
    {
        var now = LocalStore.Stamp(_clock.UtcNow);

        // The unique index is on (branch_id, kind), so this creates the counter
        // the first time and leaves an existing one entirely alone.
        await _db.UpsertAsync(
            "hms_number_sequences",
            new Dictionary<string, object?>
            {
                ["id"] = UnitOfWork.NewId(),
                ["branch_id"] = branchId,
                ["kind"] = kind,
                ["last_number"] = 0L,
                ["created_at"] = now,
                ["updated_at"] = now,
            },
            conflictColumns: ["branch_id", "kind"],
            updateColumns: [],
            cancellationToken).ConfigureAwait(false);

        await _db.ExecuteAsync(
            "UPDATE hms_number_sequences SET last_number = last_number + 1, updated_at = :at "
            + "WHERE branch_id = :branch AND kind = :kind",
            new Dictionary<string, object?> { ["at"] = now, ["branch"] = branchId, ["kind"] = kind },
            cancellationToken).ConfigureAwait(false);

        var number = await _db.ScalarAsync<long>(
            "SELECT last_number FROM hms_number_sequences WHERE branch_id = :branch AND kind = :kind",
            new Dictionary<string, object?> { ["branch"] = branchId, ["kind"] = kind },
            cancellationToken).ConfigureAwait(false);

        return Format(branchCode, kind, number);
    }

    /// <summary>
    /// A counter value as the number people read out.
    /// </summary>
    /// <remarks>
    /// SIX DIGITS, ZERO PADDED, so the numbers sort as text in the order they
    /// were issued — which is how they are sorted everywhere they are listed,
    /// because the column is TEXT. Unpadded, patient 10 would sort before
    /// patient 9 on every screen in the hospital.
    /// </remarks>
    internal static string Format(string branchCode, string kind, long number)
    {
        var letter = kind switch
        {
            Patient => "P",
            Visit => "V",
            _ => kind.Length > 0 ? kind[..1].ToUpperInvariant() : "X",
        };

        var code = branchCode.Trim().ToUpperInvariant();

        if (code.Length == 0)
        {
            code = "BR";
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{code}-{letter}-{number:D6}");
    }
}
