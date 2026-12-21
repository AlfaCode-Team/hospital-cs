using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Ports;
using Hospital.Data.Settings;

namespace Hospital.Data.Policy;

/// <summary>
/// The consultation a patient has already paid for, when they come back inside
/// the free window.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD'S RULE, PORTED — <c>VisitService::consultationGrace()</c> in
/// <c>hkm-plugin-hospital</c>. "Allow patients who have paid for medical
/// consultation to return within 14 days without paying another consultation
/// fee. Automatically waive the consultation fee during this period."
/// </para>
/// <para>
/// WHY A BRANCH NEEDS IT AT ALL, GIVEN THAT A BRANCH CANNOT CHARGE. It records.
/// <c>Hospital.Clinical</c>'s open-a-visit path snapshots the consultation's
/// price onto <c>hms_visits.consultation_fee</c>, and that number goes up the
/// sync and into the hospital's reports. Without this rule a branch files a fee
/// the cloud itself would never have raised, and the month-end question — why is
/// this consultation on no bill — has an answer in the cloud and none here. The
/// waiver is not about letting the patient through (a branch-opened visit is
/// never gated: see <c>VisitRepository.InsertAsync</c>); it is about the two
/// sides recording the same consultation.
/// </para>
/// <para>
/// WHAT COUNTS AS "HAVING PAID" is the same question the doctor's door asks,
/// answered by the same code: <see cref="ConsultationFee.Outstanding"/> over
/// <see cref="ConsultationFee.PaidTowardsAsync"/>. Nothing else is accepted — a
/// part-paid bill does not qualify, because the fee is cleared or it is not.
/// </para>
/// <para>
/// A WAIVED CONSULTATION GRANTS NOTHING, so one waiver cannot roll forward
/// indefinitely. That is enforced by the candidate filter and not by a flag: a
/// waived visit carries <c>consultation_fee = 0</c>, and the query only
/// considers visits whose fee was above zero. The cloud draws the line in the
/// same place.
/// </para>
/// <para>
/// THE WINDOW RUNS FROM THE VISIT AND NOT FROM THE PAYMENT. A bill settled late
/// — the relative who comes back at six with the money — would otherwise start a
/// LONGER window than one settled at the counter on the spot, which is a rule
/// nobody at reception could explain. The consultation is what was bought, so
/// the consultation's date is what the fortnight runs from.
/// </para>
/// <para>
/// A FAILED READ CHARGES THE FEE. Registration cannot be blocked by a question
/// about a discount, so anything thrown here is swallowed and the visit opens at
/// full price — the outcome the hospital had before this existed, and one a
/// cashier standing at the counter can correct. The opposite default would turn
/// a slow query into a day of free consultations.
/// </para>
/// </remarks>
public static class ConsultationGrace
{
    /// <summary>The cloud's setting, and the fortnight it defaults to.</summary>
    public const string GraceDaysKey = "consultation.grace_days";

    /// <summary>Default days. The cloud's <c>HospitalSettings</c> uses the same.</summary>
    public const int DefaultDays = 14;

    /// <summary>
    /// How many recent consultations to weigh before giving up.
    /// </summary>
    /// <remarks>
    /// The cloud's limit, kept. A patient with more than twenty fee-bearing
    /// consultations in a fortnight is a data problem rather than a discount
    /// question, and an unbounded loop at the registration desk is worse than a
    /// fee charged to somebody who can have it reversed.
    /// </remarks>
    private const int Candidates = 20;

    /// <summary>
    /// The visit that earns this patient a free consultation, or null.
    /// </summary>
    public static async Task<GraceWaiver?> FindAsync(
        IDatabasePort database,
        string patientId,
        string? branchId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        try
        {
            var settings = await new SettingsRepository(database)
                .LoadAsync(branchId, cancellationToken)
                .ConfigureAwait(false);

            var days = Math.Max(0, settings.Number(GraceDaysKey, DefaultDays));

            // ZERO IS A REAL POLICY: a hospital that charges every visit sets 0
            // and no window opens. Checked before the query so that policy costs
            // nothing at the registration desk.
            if (days <= 0)
            {
                return null;
            }

            var since = LocalStore.Stamp(now.AddDays(-days));

            // THE CANDIDATE SET IS THE CLOUD'S, COLUMN FOR COLUMN:
            // `feeBearingVisitsSince` — live, this patient, this branch, a
            // consultation that was named AND priced, inside the window, newest
            // first. `rev` and `id` break a tie on `created_at` so that two
            // visits opened in the same second are weighed in a fixed order
            // rather than whichever the driver happens to return.
            var rows = await database.QueryAsync(
                    """
                    SELECT id, visit_no, fee_required, consultation_fee, created_at
                      FROM hms_visits
                     WHERE is_voided = 0
                       AND branch_id = :branch
                       AND patient_id = :patient
                       AND consultation_service_id IS NOT NULL
                       AND consultation_fee > 0
                       AND created_at >= :since
                     ORDER BY created_at DESC, rev DESC, id DESC
                     LIMIT 20
                    """,
                    new Dictionary<string, object?>(3, StringComparer.Ordinal)
                    {
                        ["branch"] = branchId,
                        ["patient"] = patientId,
                        ["since"] = since,
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            foreach (var row in rows)
            {
                var visitId = row.Field<string>("id");

                if (string.IsNullOrWhiteSpace(visitId))
                {
                    continue;
                }

                var paid = await ConsultationFee
                    .PaidTowardsAsync(database, visitId, cancellationToken)
                    .ConfigureAwait(false);

                var owed = ConsultationFee.Outstanding(
                    Flag(row, "fee_required"),
                    Whole(row, "consultation_fee"),
                    paid);

                if (owed > 0)
                {
                    continue;
                }

                var seenAt = LocalStore.Parse(row.Field<string>("created_at"));

                return new GraceWaiver(
                    visitId,
                    row.Field<string>("visit_no") ?? string.Empty,
                    seenAt is null ? 0 : Math.Max(0, (int)(now - seenAt.Value).TotalDays));
            }

            return null;
        }
        catch (Exception)
        {
            // See the note on the class: a failed read charges the fee.
            return null;
        }
    }

    /// <summary>
    /// Read a flag column, whatever the driver or the sync put in it.
    /// </summary>
    /// <remarks>
    /// The same caution as <c>ConsultationFee.Money</c> and for the same reason:
    /// this table is also written by the sync, which inserts whatever JSON the
    /// cloud sent, so a 1 can arrive as "1" and stay a string.
    /// </remarks>
    private static bool Flag(IDataRow row, string column) => Whole(row, column) != 0;

    private static long Whole(IDataRow row, string column)
    {
        var value = row[column];

        return value switch
        {
            null or DBNull => 0,
            long whole => whole,
            int small => small,
            bool yes => yes ? 1 : 0,
            double real => (long)Math.Round(real, MidpointRounding.AwayFromZero),
            decimal exact => (long)Math.Round(exact, MidpointRounding.AwayFromZero),
            string text when long.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed) => parsed,
            _ => 0,
        };
    }
}

/// <summary>
/// The visit that earned a free consultation, and how long ago it was.
/// </summary>
/// <remarks>
/// IT CARRIES THE VISIT NUMBER AND NOT JUST "WAIVED". "Already paid on visit
/// DM-V000031, 4 days ago" is a sentence reception can read out to a patient who
/// asks why there is no charge; "waived" is not, and the month-end report needs
/// the pair to explain a consultation that is on no bill.
/// </remarks>
/// <param name="VisitId">The visit that was paid for.</param>
/// <param name="VisitNo">Its number, as reception would say it.</param>
/// <param name="DaysAgo">Whole days between that visit and this one.</param>
public sealed record GraceWaiver(string VisitId, string VisitNo, int DaysAgo);
