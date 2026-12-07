using System;
using System.Collections.Generic;
using System.Linq;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Domain;

/// <summary>
/// Where a visit is, and where it may go next.
/// </summary>
/// <remarks>
/// <para>
/// THESE TEN STRINGS ARE THE CLOUD'S, COPIED FROM IT, and that is the whole
/// point of the file. <c>hms_visits</c> is a SYNCED table: a row written here is
/// read by the PHP side after a push, where <c>VisitStatus::parse()</c> is
/// <c>tryFrom() ?? throw</c> — so a status this node invents is not a cosmetic
/// difference, it is a <c>DomainException</c> on the cloud the moment the row
/// lands, and a visit that arrives from the cloud in a status this node does not
/// know appears in no queue at all.
/// </para>
/// <para>
/// SOURCE OF TRUTH, to re-read before changing anything here:
/// <c>hkm-plugin-hospital/Domain/ValueObjects/VisitStatus.php</c> for the values
/// and <c>Domain/Services/VisitTransition.php</c> for <see cref="Onward"/> and
/// <see cref="Owner"/>. <c>VocabularyTests</c> pins both against those files.
/// </para>
/// <para>
/// THE QUEUE A DEPARTMENT SEES *IS* A STATUS — the triage queue is every live
/// visit sitting on <c>waiting_triage</c>. There is no second queue table to
/// drift out of step with the visit it describes.
/// </para>
/// </remarks>
public static class VisitStatus
{
    public const string Registered = "registered";
    public const string WaitingTriage = "waiting_triage";
    public const string WaitingDoctor = "waiting_doctor";
    public const string InConsultation = "in_consultation";
    public const string WaitingLab = "waiting_lab";
    public const string LabDone = "lab_done";
    public const string WaitingPayment = "waiting_payment";
    public const string WaitingPharmacy = "waiting_pharmacy";
    public const string Closed = "closed";
    public const string Cancelled = "cancelled";

    /// <summary>
    /// The ordinary onward moves — SRS 4.2's "who moves it forward" column.
    /// </summary>
    /// <remarks>
    /// THE NORMAL PATH, NOT THE ONLY PATH. The SRS says in the same breath that
    /// "a receptionist can manually send a patient to any queue at any time",
    /// because a hospital is not a state machine and the receptionist is the
    /// person who knows the lab closed early. <see cref="MayMove"/> is where
    /// those two rules meet; this table is only the first half.
    /// </remarks>
    private static readonly Dictionary<string, string[]> Onward = new(StringComparer.Ordinal)
    {
        [Registered] = [WaitingTriage, WaitingDoctor, WaitingLab, Cancelled],
        [WaitingTriage] = [WaitingDoctor, Cancelled],
        [WaitingDoctor] = [InConsultation, Cancelled],
        [InConsultation] = [WaitingLab, WaitingPayment, WaitingPharmacy, Closed, Cancelled],
        [WaitingLab] = [LabDone, Cancelled],

        // Back to the doctor after results: the commonest path in an outpatient
        // department, and a one-way flow would model it wrongly.
        [LabDone] = [InConsultation, WaitingDoctor, WaitingPayment, Cancelled],
        [WaitingPayment] = [WaitingPharmacy, Closed, Cancelled],
        [WaitingPharmacy] = [Closed, Cancelled],

        // Nothing. A finished visit is a finished record.
        [Closed] = [],
        [Cancelled] = [],
    };

    /// <summary>
    /// The role the SRS names as moving a visit OUT of each status.
    /// </summary>
    /// <remarks>
    /// FOR EXPLAINING A REFUSAL, NOT FOR ENFORCING ONE. This node carries no
    /// permission matrix (the cloud owns it), so this table's only job is to put
    /// a department's name in the sentence a clerk reads.
    /// </remarks>
    private static readonly Dictionary<string, string> Owner = new(StringComparer.Ordinal)
    {
        [Registered] = "the receptionist",
        [WaitingTriage] = "the triage nurse",
        [WaitingDoctor] = "the doctor",
        [InConsultation] = "the doctor",
        [WaitingLab] = "the lab technician",
        [LabDone] = "the doctor",
        [WaitingPayment] = "the cashier",
        [WaitingPharmacy] = "the cashier",
    };

    /// <summary>Every status, in the order a day runs.</summary>
    public static IReadOnlyList<string> All =>
    [
        Registered, WaitingTriage, WaitingDoctor, InConsultation,
        WaitingLab, LabDone, WaitingPayment, WaitingPharmacy,
        Closed, Cancelled,
    ];

    public static bool Exists(string status) => Onward.ContainsKey(status);

    /// <summary>A visit that is finished. Nothing may be ordered or charged on it.</summary>
    public static bool IsFinal(string status) =>
        status is Closed or Cancelled;

    /// <summary>Is this the ordinary next step?</summary>
    public static bool IsOnward(string from, string to) =>
        Onward.TryGetValue(from, out var next) && Array.IndexOf(next, to) >= 0;

    /// <summary>
    /// May a person holding these roles make this move?
    /// </summary>
    /// <remarks>
    /// <para>
    /// A FINISHED VISIT STAYS FINISHED, for everybody including an owner. Its
    /// bill is settled and its receipt is printed; reopening it would put new
    /// charges behind a receipt the patient is already holding. Corrections are
    /// made the cloud's way — void with a reason, issue a new one.
    /// </para>
    /// <para>
    /// EVERYTHING ELSE A CASHIER OR AN ADMINISTRATOR MAY DO. That is not a hole
    /// in the model, it is SRS 4.2 in one line, and the status-change log is
    /// what makes it accountable rather than silent.
    /// </para>
    /// </remarks>
    public static bool MayMove(string from, string to, IEnumerable<string>? roles)
    {
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return false;
        }

        if (IsFinal(from))
        {
            return false;
        }

        return IsOnward(from, to) || MayOverride(roles);
    }

    /// <summary>SRS 4.2: the receptionist's manual send, and an admin's cancel.</summary>
    public static bool MayOverride(IEnumerable<string>? roles)
    {
        if (roles is null)
        {
            return false;
        }

        foreach (var role in roles)
        {
            if (role is Role.Cashier or Role.Admin or Role.Owner)
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<string> NextFrom(string from) =>
        Onward.TryGetValue(from, out var next) ? next : [];

    /// <summary>Human label, the cloud's: underscores out, first letter up.</summary>
    public static string Label(string status) =>
        status.Length == 0
            ? status
            : char.ToUpperInvariant(status[0]) + status.Replace('_', ' ')[1..];

    /// <summary>
    /// The status behind a department's short queue name.
    /// </summary>
    /// <remarks>
    /// Mirrors the cloud's <c>VisitStatus::forQueue()</c>, so a screen may ask
    /// for "triage" without knowing that the stored value is "waiting_triage".
    /// </remarks>
    public static string? ForQueue(string queue) =>
        queue.Trim().ToLowerInvariant() switch
        {
            "triage" => WaitingTriage,
            "doctor" => WaitingDoctor,
            "lab" => WaitingLab,
            "payment" => WaitingPayment,
            "pharmacy" => WaitingPharmacy,
            _ => null,
        };

    /// <summary>Why a refused move was refused, in a sentence a clerk can act on.</summary>
    public static string Explain(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return $"This visit is already {Label(from)}.";
        }

        if (IsFinal(from))
        {
            return $"This visit is {Label(from)} and cannot be reopened. "
                + "Register a new visit for the patient instead.";
        }

        return $"A visit at \"{Label(from)}\" normally moves to {Readable(NextFrom(from))}, "
            + $"and only {(Owner.TryGetValue(from, out var who) ? who : "the department holding it")} "
            + $"or an administrator may send it to \"{Label(to)}\".";
    }

    private static string Readable(IReadOnlyList<string> statuses)
    {
        if (statuses.Count == 0)
        {
            return "nowhere";
        }

        var labels = statuses.Select(s => "\"" + Label(s) + "\"").ToList();

        if (labels.Count == 1)
        {
            return labels[0];
        }

        var last = labels[^1];

        return string.Join(", ", labels[..^1]) + " or " + last;
    }
}
