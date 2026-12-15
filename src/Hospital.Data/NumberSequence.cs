using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data;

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

    /// <summary>
    /// Every document number this branch issues: the column that carries it, the
    /// counter it comes from, the letter it is rendered with, and the table the
    /// counter can be checked against.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SPELLED OUT, NOT DERIVED, AND THE LETTERS MUST ALL DIFFER. A receipt and
    /// a referral both begin with R; derived letters would print
    /// <c>HK-R-000001</c> for both and a clerk reading one down a telephone
    /// could not say which. The letters are therefore chosen here and a test
    /// refuses a duplicate.
    /// </para>
    /// <para>
    /// THE LEDGER IS WHAT MAKES A COUNTER REPAIRABLE. It is the table and column
    /// the number lands in, so <see cref="NextAsync"/> can walk a counter that
    /// has fallen behind its rows forward instead of handing out a number the
    /// unique index will refuse in front of a patient. A kind with no ledger
    /// still issues numbers; it simply cannot be repaired that way.
    /// </para>
    /// </remarks>
    public static readonly IReadOnlyDictionary<string, Document> Documents =
        new Dictionary<string, Document>(StringComparer.Ordinal)
        {
            ["patient_no"] = new(Patient, "P", "hms_patients"),
            ["visit_no"] = new(Visit, "V", "hms_visits"),
            ["admission_no"] = new("admission", "A", "hms_admissions"),
            ["appointment_no"] = new("appointment", "B", "hms_appointments"),
            ["receipt_no"] = new("receipt", "R", "hms_payments"),
            ["invoice_no"] = new("payer-invoice", "I", "hms_payer_invoices"),
            ["po_no"] = new("purchase-order", "O", "hms_purchase_orders"),
            ["bill_no"] = new("vendor-bill", "L", "hms_vendor_bills"),
            ["transfer_no"] = new("stock-transfer", "T", "hms_stock_transfers"),
            ["count_no"] = new("stock-count", "C", "hms_stock_counts"),
            ["entry_no"] = new("journal", "J", "hms_journal_entries"),
            ["request_no"] = new("approval", "Q", "hms_approval_requests"),
            ["asset_no"] = new("asset", "S", "hms_assets"),
            ["referral_no"] = new("referral", "F", "hms_referrals"),
            ["preauth_no"] = new("preauthorisation", "Z", "hms_preauthorizations"),
            ["donor_no"] = new("blood-donor", "D", "hms_blood_donors"),
            ["unit_no"] = new("blood-unit", "U", "hms_blood_units"),
        };

    /// <summary>One kind of document number: its counter, letter and ledger.</summary>
    public sealed record Document(string Kind, string Letter, string? Table);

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

        // ── AND IT MAY NOT HAND BACK A NUMBER THAT IS ALREADY IN USE ────────
        //
        // The counter is the fast answer, not the authority: the authority is
        // the unique index on (branch_id, patient_no). They can disagree — a
        // database restored from a backup taken before the last few
        // registrations is the obvious way, and it leaves the counter BEHIND the
        // rows. Without this the next registration would be refused by the index
        // with a constraint error in front of a clerk and a patient.
        //
        // Walking the counter forward is the whole repair, and it is the same
        // act the sequence performs anyway. The ceiling is here so that a
        // genuinely broken counter fails saying so, instead of spinning.
        var ledger = Ledger(kind);

        for (var skipped = 0; ; skipped++)
        {
            var candidate = Format(branchCode, kind, number);

            if (ledger is not ({ } table, { } column) || !await TakenAsync(
                table, column, branchId, candidate, cancellationToken).ConfigureAwait(false))
            {
                return candidate;
            }

            if (skipped >= MaxSkips)
            {
                throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException(
                    $"The {kind} counter for this branch is {MaxSkips} numbers behind the records it "
                    + $"numbers — the last one tried was \"{candidate}\". Somebody has to look at "
                    + "hms_number_sequences before anything else can be registered here.");
            }

            await _db.ExecuteAsync(
                "UPDATE hms_number_sequences SET last_number = last_number + 1, updated_at = :at "
                + "WHERE branch_id = :branch AND kind = :kind",
                new Dictionary<string, object?> { ["at"] = now, ["branch"] = branchId, ["kind"] = kind },
                cancellationToken).ConfigureAwait(false);

            number++;
        }
    }

    /// <summary>How far the counter may be walked forward before it is a fault.</summary>
    private const int MaxSkips = 1000;

    /// <summary>Where numbers of this kind are actually recorded, if anywhere.</summary>
    private static (string Table, string Column)? Ledger(string kind)
    {
        foreach (var (column, document) in Documents)
        {
            if (string.Equals(document.Kind, kind, StringComparison.Ordinal)
                && document.Table is { } table)
            {
                return (table, column);
            }
        }

        return null;
    }

    private async Task<bool> TakenAsync(
        string table,
        string column,
        string branchId,
        string number,
        CancellationToken cancellationToken)
    {
        // VOIDED ROWS COUNT AS TAKEN. Nothing here is deleted — a void sets a
        // flag — so the row and its unique index entry are both still there, and
        // a number freed by a void is not free at all.
        var used = await _db.ScalarAsync<long>(
            $"SELECT COUNT(*) FROM {table} WHERE branch_id = :branch AND {column} = :number",
            new Dictionary<string, object?> { ["branch"] = branchId, ["number"] = number },
            cancellationToken).ConfigureAwait(false);

        return used > 0;
    }

    /// <summary>
    /// A counter value as the number people read out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SIX DIGITS, ZERO PADDED, so the numbers sort as text in the order they
    /// were issued — which is how they are sorted everywhere they are listed,
    /// because the column is TEXT. Unpadded, patient 10 would sort before
    /// patient 9 on every screen in the hospital.
    /// </para>
    /// <para>
    /// THE TRAILING HYPHEN IS THE ISSUER MARK, AND IT IS LOAD-BEARING. The cloud
    /// renders the same counters with <c>sprintf('%s-%s%06d')</c> — no separator
    /// after the kind, and NO LETTER AT ALL for a patient. So the cloud issues
    /// <c>HK-000001</c> and <c>HK-V000001</c> where this node issues
    /// <c>HK-P-000001</c> and <c>HK-V-000001</c>.
    /// </para>
    /// <para>
    /// That looked like an accident and is the only thing keeping the two apart.
    /// <c>hms_number_sequences</c> deliberately does not synchronise — it is what
    /// lets this node number a patient with the line down — so the cloud and this
    /// node hold SEPARATE counters for the same branch and both issue from them.
    /// Measured on 14 December 2026: the cloud's patient counter stood at 6 and
    /// this node's at 3. Render both the cloud's way and the node's next patient
    /// is <c>HK-000004</c>, which the cloud gave to somebody else a week ago —
    /// refused by <c>uq_hms_patient_no</c>, at a branch, with a queue waiting.
    /// </para>
    /// <para>
    /// So the two renderings must stay unable to collide, and that invariant is
    /// now a test rather than a coincidence: see "a node number can never equal a
    /// cloud number" in ClinicalTests, which reads the format off the cloud's own
    /// <c>SequenceFormat.php</c>. Unifying the two is possible but it is not a
    /// formatting change: it needs one minting authority per branch, or disjoint
    /// counter ranges, decided first.
    /// </para>
    /// </remarks>
    internal static string Format(string branchCode, string kind, long number)
    {
        var letter = "X";

        foreach (var document in Documents.Values)
        {
            if (string.Equals(document.Kind, kind, StringComparison.Ordinal))
            {
                letter = document.Letter;

                break;
            }
        }

        var code = branchCode.Trim().ToUpperInvariant();

        // NO FALLBACK, the way the cloud has none. This used to substitute "BR"
        // for a missing branch code, which reads as defensive and is the exact
        // collision the branch code exists to prevent: two branches that both
        // forgot to set one would issue BR-P-000001 to two different people and
        // the clash would only surface when they synced. SRS 6.3, and the PHP
        // side throws here for the same reason in the same words.
        if (code.Length == 0)
        {
            throw new AlfacodeTeam.ServicePlatform.Exceptions.DomainException(
                "This branch has no code, so a number cannot be issued (SRS 6.3). "
                + "Set HMS_BRANCH_CODE and restart the node.");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{code}-{letter}-{number:D6}");
    }
}
