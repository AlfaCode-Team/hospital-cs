using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Ports;

namespace Hospital.Data.Policy;

/// <summary>
/// The gate on the doctor's door: a consultation that was charged for is not
/// opened until the charge has been cleared.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD'S RULE, PORTED — <c>Visit::assertConsultationFeeCleared()</c> and
/// <c>Visit::feeOutstanding()</c> in <c>hkm-plugin-hospital</c>. A hospital that
/// charges for a consultation needs the money before the consultation, not
/// after it: once the patient has been seen there is nothing left to withhold.
/// So the visit refuses to open rather than the doctor being trusted to check —
/// a doctor reading a queue of thirty cannot cross-reference a bill for each.
/// </para>
/// <para>
/// IT IS DELIBERATELY NOT A PERMISSION, on this side for the same reason as on
/// the cloud: an administrator is not more entitled to treat an unpaid patient
/// than a doctor is. Waiving the fee is its own visible gesture — reception
/// opens the visit without the tick, or the cashier settles the bill — and both
/// leave a record. A permission check would let the gate be stepped over
/// silently.
/// </para>
/// <para>
/// WHY IT LIVES IN <c>Hospital.Data</c>. Two unrelated paths reach a
/// consultation and the rule has to hold for both: the hand-written
/// <c>/visits/{id}/status</c> route in <c>Hospital.Clinical</c> and the
/// declarative <c>visit.consultation</c> write in <c>Hospital.Screens</c>.
/// Neither project references the other; both reference this one. The cloud
/// solved the same problem by putting the rule in the entity that both of its
/// entry points already had.
/// </para>
/// </remarks>
public static class ConsultationFee
{
    /// <summary>
    /// What is still owed on the consultation fee, given what has been taken.
    /// </summary>
    /// <remarks>
    /// Zero when nothing was required, when the fee was free, and when enough
    /// has been taken. A part payment is not enough: the cloud's comment is
    /// explicit that it does not open the door, because a patient who has paid
    /// half of a consultation has not paid for one.
    /// </remarks>
    public static long Outstanding(bool feeRequired, long consultationFee, long paid)
    {
        if (!feeRequired)
        {
            return 0;
        }

        return Math.Max(0, consultationFee - Math.Max(0, paid));
    }

    /// <summary>Refuse an unpaid consultation, naming the shortfall.</summary>
    /// <remarks>
    /// <para>
    /// THE SHORTFALL IS IN THE SENTENCE because "the fee has not been cleared"
    /// does not tell a cashier how much to take. The wording is the cloud's,
    /// word for word, so a branch and the cloud refuse the same thing in the
    /// same words — staff move between the two.
    /// </para>
    /// <para>
    /// 409 RATHER THAN THE CLOUD'S 422. The cloud raises a DomainException,
    /// which its error pipeline maps to 422. This node answers every "that
    /// cannot be done to this visit" with Conflict — see the transition refusal
    /// in <c>VisitService.MoveAsync</c> — and one visit refusal answering 409
    /// while its neighbour answers 422 would be a distinction the console does
    /// not draw and nobody asked for.
    /// </para>
    /// </remarks>
    /// <exception cref="ServiceException">When money is still owed.</exception>
    public static void AssertCleared(bool feeRequired, long consultationFee, long paid)
    {
        var owed = Outstanding(feeRequired, consultationFee, paid);

        if (owed == 0)
        {
            return;
        }

        throw new ServiceException(
            "visit.fee.unpaid",
            string.Format(
                CultureInfo.InvariantCulture,
                "The consultation fee on this visit has not been cleared. {0} of {1} is still owed, "
                + "so the patient has to settle it at the cashier before a doctor can open the visit.",
                owed.ToString("N0", CultureInfo.InvariantCulture),
                consultationFee.ToString("N0", CultureInfo.InvariantCulture)),
            layer: "policy.hospital.consultation_fee",
            status: ActionStatus.Conflict,
            context: new Dictionary<string, object?>(2)
            {
                ["owed"] = owed,
                ["fee"] = consultationFee,
            });
    }

    /// <summary>
    /// What this branch can see has been paid towards a visit's bill.
    /// </summary>
    /// <remarks>
    /// <para>
    /// NOT <c>hms_bills.paid</c> ALONE, WHICH IS WHAT THE CLOUD READS. On the
    /// cloud that column is maintained by the service that takes the payment.
    /// On this node a payment is taken by the DECLARATIVE writer, which inserts
    /// one row into one table and maintains no total anywhere — so a cashier who
    /// takes the fee at the branch desk moves <c>hms_payments</c> and leaves
    /// <c>hms_bills.paid</c> exactly as the cloud last sent it. A gate reading
    /// only that column would never open, however much money changed hands, and
    /// the patient would be sent back to a cashier who had already been paid.
    /// </para>
    /// <para>
    /// SO IT IS THE GREATER OF THE TWO: the total the cloud asserts, and the
    /// payments this branch can actually count. Each is a floor under the other
    /// — the cloud's total covers money taken by routes that write no payment
    /// row here (a write-off, an insurer's share), and the payment rows cover
    /// money taken since the last sync. Taking the greater can only ever be more
    /// permissive than either, which is the right direction to err for a rule
    /// whose failure mode is a paid patient standing outside a doctor's door.
    /// </para>
    /// <para>
    /// VOIDED BILLS AND VOIDED PAYMENTS COUNT FOR NOTHING, which matches the
    /// cloud: voiding a bill unwinds the charge, so there is no longer a settled
    /// fee behind it.
    /// </para>
    /// </remarks>
    public static async Task<long> PaidTowardsAsync(
        IDatabasePort database,
        string visitId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);

        var rows = await database.QueryAsync(
                """
                SELECT
                    COALESCE(MAX(b.paid), 0) AS asserted,
                    COALESCE((
                        SELECT SUM(p.amount)
                          FROM hms_payments p
                          JOIN hms_bills pb ON pb.id = p.bill_id
                         WHERE pb.visit_id = :visit
                           AND pb.is_voided = 0
                           AND p.is_voided = 0
                    ), 0) AS counted
                  FROM hms_bills b
                 WHERE b.visit_id = :visit
                   AND b.is_voided = 0
                """,
                new Dictionary<string, object?>(1) { ["visit"] = visitId },
                cancellationToken)
            .ConfigureAwait(false);

        if (rows.Count == 0)
        {
            return 0;
        }

        var asserted = Money(rows[0], "asserted");
        var counted = Money(rows[0], "counted");

        return Math.Max(asserted, counted);
    }

    /// <summary>
    /// Read one money column, whatever shape the driver hands it back in.
    /// </summary>
    /// <remarks>
    /// SUM() AND MAX() DO NOT PROMISE A TYPE. The columns are INTEGER, but an
    /// aggregate over an empty set is NULL (hence COALESCE) and SQLite is free
    /// to return the result as long or as double depending on what it added.
    /// A cast that assumed one of them would be an InvalidCastException at the
    /// doctor's door.
    /// </remarks>
    private static long Money(IDataRow row, string column)
    {
        var value = row[column];

        return value switch
        {
            null or DBNull => 0,
            long whole => whole,
            int small => small,
            double real => (long)Math.Round(real, MidpointRounding.AwayFromZero),
            decimal exact => (long)Math.Round(exact, MidpointRounding.AwayFromZero),

            // A STRING IS NOT HYPOTHETICAL HERE. This table is also written by
            // the sync, which inserts whatever JSON the cloud sent, so an amount
            // can arrive as "1500" into an INTEGER column and stay a string.
            string text when long.TryParse(
                text,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed) => parsed,
            _ => 0,
        };
    }
}
