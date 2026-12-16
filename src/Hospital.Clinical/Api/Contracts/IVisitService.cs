using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Api.Contracts;

public sealed record OpenVisitRequest
{
    public string PatientId { get; init; } = "";

    /// <summary>walk_in | opd | ipd — the cloud's three, SRS 4.3.</summary>
    public string Type { get; init; } = "opd";

    /// <summary>
    /// Send this patient straight to the doctor, skipping triage.
    /// </summary>
    /// <remarks>
    /// ASKED FOR, NOT INFERRED, and honoured only for a walk-in. SRS 4.3 says a
    /// walk-in MAY skip triage — reading it off the type would make every
    /// walk-in skip it, which is a clinical decision taken by a default value.
    /// </remarks>
    public bool SkipTriage { get; init; }

    public string? DoctorId { get; init; }

    public string? Complaint { get; init; }

    /// <summary>The consultation this visit is being opened for, from the branch's price list.</summary>
    /// <remarks>
    /// <para>
    /// RECORDED HERE, CHARGED IN THE CLOUD. The cloud raises the consultation's
    /// price on the visit's bill in the same act as opening it; this node cannot
    /// — no action on a branch creates a bill (<c>visit.charge</c>, <c>pos.sell</c>
    /// and <c>cart.hold</c> are all refused, and there is no <c>bill.create</c>),
    /// because a branch is not a charging station. What it CAN do is record which
    /// consultation was given and what it cost, so the choice reaches the cloud
    /// with the visit instead of being dropped at the desk.
    /// </para>
    /// <para>
    /// THERE IS DELIBERATELY NO <c>FeeRequired</c> ON THIS REQUEST. Reception
    /// cannot gate a visit from here, because nothing on this node can raise the
    /// charge that would make the gate payable: the tick would produce a patient
    /// who is refused the doctor and a cashier with no bill to take money
    /// against. A gate this node HONOURS is one the cloud set — see
    /// <see cref="FeeRequired"/> on <see cref="VisitDto"/>.
    /// </para>
    /// </remarks>
    public string? ConsultationServiceId { get; init; }

    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>();

        if (string.IsNullOrWhiteSpace(PatientId))
        {
            errors["patientId"] = "A visit needs a patient.";
        }

        if (!Domain.VisitType.Exists(Type))
        {
            errors["type"] = "A visit is a walk-in, outpatient (opd) or inpatient (ipd).";
        }

        return errors;
    }
}

public sealed record MoveVisitRequest
{
    public string VisitId { get; init; } = "";

    public string To { get; init; } = "";

    public string? Note { get; init; }
}

public sealed record VisitDto
{
    public string Id { get; init; } = "";

    public string VisitNo { get; init; } = "";

    public string PatientId { get; init; } = "";

    public string PatientName { get; init; } = "";

    public string PatientNo { get; init; } = "";

    /// <summary>The patient's sex, when it was recorded.</summary>
    /// <remarks>
    /// ON THE QUEUE ROW, because a name does not identify a patient. This
    /// branch holds nine patients of whom five are "Grace Atim" and three are
    /// "Amina Nakato"; the row carried the name and the patient number alone,
    /// and a number is not what anybody reads across a counter. Sex and age are
    /// the two fields clinical staff actually use to disambiguate, and the
    /// patient row in Find already showed both — the queue simply omitted them.
    /// </remarks>
    public string? PatientSex { get; init; }

    /// <summary>The patient's age in whole years, when it is known.</summary>
    public int? PatientAgeYears { get; init; }

    /// <summary>The patient's date of birth, when age in years was not recorded.</summary>
    public string? PatientDob { get; init; }

    public string Type { get; init; } = "";

    /// <summary>"Walk-in" / "Outpatient" / "Inpatient".</summary>
    public string TypeLabel { get; init; } = "";

    public string Status { get; init; } = "";

    /// <summary>"Waiting triage", "In consultation" — the cloud's own wording.</summary>
    public string StatusLabel { get; init; } = "";

    /// <summary>Closed or cancelled: nothing more may be ordered or charged.</summary>
    public bool IsFinal { get; init; }

    public string? DoctorId { get; init; }

    public string? Complaint { get; init; }

    /// <summary>The consultation this visit was opened for, when one was named.</summary>
    public string? ConsultationServiceId { get; init; }

    /// <summary>What that consultation cost, snapshotted when the visit was opened.</summary>
    /// <remarks>
    /// A SNAPSHOT, for the reason a bill item snapshots its unit price: raising
    /// the consultation fee tomorrow must not change what today's visit was
    /// gated on.
    /// </remarks>
    public long ConsultationFee { get; init; }

    /// <summary>Must the fee be cleared before a doctor may open this visit?</summary>
    /// <remarks>
    /// SET BY THE CLOUD, ENFORCED HERE. This node never raises it — see
    /// <see cref="OpenVisitRequest.ConsultationServiceId"/> — but it refuses the
    /// consultation of any visit that arrives carrying it until the money is in,
    /// so a branch cannot be the way round a hospital's own gate. False on every
    /// visit opened before the gate existed, which is what was true of them.
    /// </remarks>
    public bool FeeRequired { get; init; }

    public string CreatedAt { get; init; } = "";

    /// <summary>
    /// The latest triage measurements, when there are any.
    /// </summary>
    /// <remarks>
    /// ON THE VISIT, because a queue is read to decide WHO TO CALL NEXT and
    /// that decision is made on the numbers. A screen that had to fetch them
    /// per row would either not bother or turn one queue into forty requests.
    /// Null means none were recorded, which is itself the useful signal on a
    /// triage queue.
    /// </remarks>
    public VitalsDto? Vitals { get; init; }

    /// <summary>
    /// Where this visit may go next, so a screen can render the buttons.
    /// </summary>
    /// <remarks>
    /// THE ORDINARY ONWARD STEPS ONLY. A cashier or an administrator may send a
    /// visit to any queue (SRS 4.2) and the node accepts that, but it is not in
    /// this list: a manual send is an exception a person chooses, and putting it
    /// in the ordinary button row would make it the easiest thing to do.
    /// </remarks>
    public IReadOnlyList<string> NextStatuses { get; init; } = [];

    /// <summary>
    /// When this visit entered the queue it is in now.
    /// </summary>
    /// <remarks>
    /// NOT <see cref="CreatedAt"/>, AND THE DIFFERENCE IS THE WHOLE POINT. A
    /// patient who arrived three hours ago and reached the doctor two minutes
    /// ago has waited two minutes for the doctor; showing three hours on the
    /// doctor's queue is the number a nurse uses to decide who to call next,
    /// wrong. Read from <c>hms_visit_status_log</c>; falls back to the visit's
    /// own creation time for a row written before the node logged the opening
    /// move.
    /// </remarks>
    public string? EnteredAt { get; init; }

    /// <summary>
    /// How long this patient has been in this queue, in whole minutes.
    /// </summary>
    /// <remarks>
    /// FR-3.1 wants the waiting time on the doctor's queue, and the cloud
    /// publishes exactly this field under exactly this name — so a client that
    /// talks to both gets one answer. COMPUTED IN C# RATHER THAN SQL for the
    /// reason the cloud computes it in PHP: date arithmetic is the part of SQL
    /// the engines spell differently, and this node's clock is injectable while
    /// the database's is not.
    /// </remarks>
    public int WaitingMinutes { get; init; }
}

/// <summary>One line of a visit's trail — who sent it where, and whether that
/// was the ordinary next step or somebody reaching in.</summary>
public sealed record VisitMoveDto
{
    public string? From { get; init; }

    public string To { get; init; } = "";

    public string ToLabel { get; init; } = "";

    public string? Note { get; init; }

    public string At { get; init; } = "";

    public string? By { get; init; }

    /// <summary>
    /// The move was outside the usual order — SRS 4.2's manual send.
    /// </summary>
    public bool WasManual { get; init; }
}

public interface IVisitService
{
    /// <summary>Open a visit and put the patient in the first queue.</summary>
    Task<VisitDto> OpenAsync(
        OpenVisitRequest request,
        Caller caller,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Move a visit to another queue.
    /// </summary>
    /// <param name="caller">
    /// Carries the mover's ROLES as well as their id. SRS 4.2 lets a
    /// receptionist/cashier or an administrator send a patient to ANY queue at
    /// any time, so the roles are part of the decision and not decoration —
    /// without them this node would be stricter than the cloud it replicates,
    /// and refuse moves the cloud allows.
    /// </param>
    Task<VisitDto> MoveAsync(
        MoveVisitRequest request,
        Caller caller,
        CancellationToken cancellationToken = default);

    /// <summary>Who is waiting in one queue, most urgent and longest-waiting first.</summary>
    Task<IReadOnlyList<VisitDto>> QueueAsync(
        string status,
        Caller caller,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default);

    /// <summary>How many are waiting in each queue.</summary>
    Task<IReadOnlyDictionary<string, int>> QueueCountsAsync(
        Caller caller,
        CancellationToken cancellationToken = default);

    Task<VisitDto?> FindAsync(string id, Caller caller, CancellationToken cancellationToken = default);

    /// <summary>Everywhere this visit has been, oldest first.</summary>
    Task<IReadOnlyList<VisitMoveDto>> TrailAsync(
        string visitId,
        Caller caller,
        CancellationToken cancellationToken = default);
}
