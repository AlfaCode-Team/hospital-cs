using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Domain;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Application;

/// <summary>Opening visits and moving them between queues.</summary>
public sealed class VisitService : IVisitService
{
    private readonly VisitRepository _visits;
    private readonly PatientRepository _patients;
    private readonly VitalsRepository _vitals;
    private readonly NumberSequence _numbers;
    private readonly UnitOfWork _work;
    private readonly AuditTrail _audit;
    private readonly IPermits _permits;
    private readonly string _branchCode;

    public VisitService(
        VisitRepository visits,
        PatientRepository patients,
        VitalsRepository vitals,
        NumberSequence numbers,
        UnitOfWork work,
        AuditTrail audit,
        IPermits permits,
        string branchCode)
    {
        _permits = permits;
        _visits = visits;
        _patients = patients;
        _vitals = vitals;
        _numbers = numbers;
        _work = work;
        _audit = audit;
        _branchCode = branchCode;
    }

    /// <summary>
    /// Open a visit for a patient.
    /// </summary>
    /// <remarks>
    /// AN ALREADY-OPEN VISIT IS RETURNED, NOT DUPLICATED, and it is reported as a
    /// conflict so the screen can show the existing one. Opening a second visit
    /// is the commonest data-entry fault in an outpatient department — the
    /// patient is sent back to reception, who register them again — and its cost
    /// is that the day's charges split across two bills.
    /// </remarks>
    public async Task<VisitDto> OpenAsync(
        OpenVisitRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // CREATE, NOT ALL. 'visits' is C for every clinical role and A only for
        // the administrator and the cashier: a nurse opens a visit, and taking
        // one back is a different act.
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("visits", AccessLevel.Create);

        var errors = request.Validate();

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var patient = await _patients.FindAsync(request.PatientId, cancellationToken).ConfigureAwait(false);

        if (patient is null)
        {
            throw new ServiceException(
                "visit.patient.unknown",
                "There is no patient with that id on this node.",
                layer: "service.hospital.visit",
                status: AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.NotFound);
        }

        var open = await _visits.FindOpenForPatientAsync(request.PatientId, cancellationToken).ConfigureAwait(false);

        if (open is not null)
        {
            throw new ServiceException(
                "visit.already_open",
                $"{patient.FullName} already has an open visit ({open.VisitNo}, {open.StatusLabel}).",
                layer: "service.hospital.visit",
                status: AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.Conflict,
                context: new Dictionary<string, object?>(2)
                {
                    ["visitId"] = open.Id,
                    ["visitNo"] = open.VisitNo,
                });
        }

        var status = VisitType.FirstQueue(request.Type, request.SkipTriage);

        // THE PRICE IS TAKEN NOW AND KEPT, not looked up later: raising the
        // consultation fee tomorrow must not change what today's visit was
        // opened at. Validated against the consultations on this branch's price
        // list, which refuses two mistakes with one check — a service id that is
        // not a consultation at all, and one that has been withdrawn — exactly
        // as the cloud's VisitService does.
        var consultationFee = await ConsultationPriceAsync(request.ConsultationServiceId, cancellationToken)
            .ConfigureAwait(false);

        // ── THE FREE WINDOW ─────────────────────────────────────────────────
        //
        // A patient who paid for a consultation inside the hospital's window is
        // seen again without paying for another one. Checked BEFORE the price is
        // written and not at the doctor's door, for the cloud's reason: the fee
        // has to be ABSENT rather than merely un-enforced. A fee recorded and
        // then forgiven leaves a number the month-end report has to explain and
        // a line a cashier has to apologise for; a fee never recorded leaves the
        // visit saying what the patient actually owed, which is nothing.
        //
        // Looked up only when there is something to waive. A visit with no
        // consultation on it — a dressing change, a lab-only walk-in — asks the
        // question for nothing.
        var waiver = consultationFee > 0
            ? await _visits
                .GraceAsync(request.PatientId, _work.BranchId, _work.Instant, cancellationToken)
                .ConfigureAwait(false)
            : null;

        if (waiver is not null)
        {
            // The consultation itself STAYS on the visit. What was given is part
            // of the record even when it was given free, and the reports read
            // `consultation_service_id` to know which consultation it was.
            consultationFee = 0;
        }

        var id = UnitOfWork.NewId();

        await _work.WriteAsync(caller.UserId, async stamp =>
        {
            var visitNo = await _numbers
                .NextAsync(_work.BranchId, _branchCode, NumberSequence.Visit, cancellationToken)
                .ConfigureAwait(false);

            await _visits
                .InsertAsync(id, visitNo, request, status, stamp, consultationFee, cancellationToken)
                .ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        // AFTER THE WRITE, NOT INSIDE IT. The line gets its own transaction so it
        // gets a real revision and therefore reaches the cloud at all — see
        // AuditTrail. Same action string the cloud uses, with the same details.
        await _audit.RecordAsync(
            "visit.opened",
            "visit",
            id,
            caller.UserId,
            caller.Username,
            // THE WAIVER IS RECORDED ON THE VISIT THAT GOT IT, naming the visit
            // that earned it, and on the audit line rather than in a column —
            // which is where the cloud puts it, so the two trails say the same
            // thing after a sync. Without this pair the month-end question "why
            // is this consultation on no bill" has no answer anywhere.
            waiver is null
                ? new Dictionary<string, object?>(2)
                {
                    ["patient_id"] = request.PatientId,
                    ["type"] = request.Type,
                }
                : new Dictionary<string, object?>(6)
                {
                    ["patient_id"] = request.PatientId,
                    ["type"] = request.Type,
                    ["consultation_waived"] = true,
                    ["waiver_reason"] = "consultation.grace_window",
                    ["paid_on_visit"] = waiver.VisitNo,
                    ["paid_days_ago"] = waiver.DaysAgo,
                },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var created = await ReadAsync(id, cancellationToken).ConfigureAwait(false);

        return created ?? throw new ServiceException(
            "visit.open.failed",
            "The visit was written but could not be read back.",
            layer: "service.hospital.visit");
    }

    /// <summary>
    /// The price to snapshot for a named consultation, refusing one that is not.
    /// </summary>
    /// <remarks>
    /// NOTHING NAMED IS NOT AN ERROR. A visit opened without a consultation is
    /// ordinary — a follow-up inside the free window, a staff review, an
    /// NGO-funded clinic day — and the column's zero says exactly that.
    /// </remarks>
    private async Task<long> ConsultationPriceAsync(
        string? serviceId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(serviceId))
        {
            return 0;
        }

        var price = await _visits
            .ConsultationPriceAsync(serviceId.Trim(), cancellationToken)
            .ConfigureAwait(false);

        if (price is null)
        {
            throw ValidationException.ForField(
                "consultation_service_id",
                "That is not a consultation on this branch's price list.");
        }

        return price.Value;
    }

    /// <summary>
    /// Move a visit to another queue.
    /// </summary>
    /// <remarks>
    /// THE TRANSITION IS CHECKED BEFORE THE WRITE, and refused with the list of
    /// queues that WOULD be allowed. "Cannot move there" on its own sends the
    /// clerk to find somebody; naming the alternatives lets them finish the job.
    /// </remarks>
    public async Task<VisitDto> MoveAsync(
        MoveVisitRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("visits", AccessLevel.Create);

        if (string.IsNullOrWhiteSpace(request.VisitId))
        {
            throw ValidationException.ForField("visitId", "Which visit?");
        }

        if (!VisitStatus.Exists(request.To))
        {
            throw ValidationException.ForField(
                "to",
                "That is not a queue. The queues are: " + string.Join(", ", VisitStatus.All) + ".");
        }

        var visit = await _visits.FindAsync(request.VisitId, cancellationToken).ConfigureAwait(false);

        if (visit is null)
        {
            throw new ServiceException(
                "visit.not_found",
                "There is no visit with that id on this node.",
                layer: "service.hospital.visit",
                status: AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.NotFound);
        }

        if (string.Equals(visit.Status, request.To, StringComparison.Ordinal))
        {
            // ALREADY THERE IS NOT AN ERROR. A double-tap on a tablet is the
            // normal cause, and refusing it would teach staff that the button
            // sometimes fails.
            return visit;
        }

        if (!VisitStatus.MayMove(visit.Status, request.To, caller.Roles))
        {
            // THE SENTENCE COMES FROM THE DOMAIN, not from here, so the node and
            // the cloud refuse a move in the same words. It names the queues that
            // WOULD work and who may override — "cannot move there" on its own
            // sends the clerk off to find somebody.
            throw new ServiceException(
                "visit.transition.refused",
                VisitStatus.Explain(visit.Status, request.To),
                layer: "service.hospital.visit",
                status: AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.Conflict,
                context: new Dictionary<string, object?>(3)
                {
                    ["from"] = visit.Status,
                    ["allowed"] = VisitStatus.NextFrom(visit.Status),
                    ["final"] = VisitStatus.IsFinal(visit.Status),
                });
        }

        // ── THE GATE ON THE DOCTOR'S DOOR ──────────────────────────────────
        //
        // AFTER THE TRANSITION CHECK AND BEFORE THE WRITE. A visit that may not
        // move to this queue at all should be refused for that reason, not for
        // money; and a visit that is about to be let through must not be written
        // first and judged after.
        //
        // ONLY ON THE WAY INTO A CONSULTATION. Every other queue is free to
        // enter: a patient who has not paid still gets triaged, still has their
        // vitals taken, and still goes back to the cashier — the fee buys the
        // doctor's time, and gating triage would turn an unpaid patient away at
        // the door of the building rather than at the door of the room.
        //
        // THIS NODE NEVER SETS fee_required (see OpenVisitRequest), so every
        // visit this can refuse was gated in the cloud and arrived here with a
        // bill behind it — which is what the cashier takes the money against.
        if (string.Equals(request.To, VisitStatus.InConsultation, StringComparison.Ordinal) && visit.FeeRequired)
        {
            var paid = await _visits.PaidTowardsAsync(request.VisitId, cancellationToken).ConfigureAwait(false);

            ConsultationFee.AssertCleared(visit.FeeRequired, visit.ConsultationFee, paid);
        }

        // A MANUAL SEND IS RECORDED AS ONE. It is legitimate (SRS 4.2) and it is
        // also the move somebody will ask about later, so the note says it was an
        // override rather than leaving the log looking like an ordinary step.
        var note = VisitStatus.IsOnward(visit.Status, request.To)
            ? request.Note
            : string.IsNullOrWhiteSpace(request.Note)
                ? "Sent manually, outside the usual order."
                : request.Note.Trim() + " (sent manually, outside the usual order.)";

        await _work.WriteAsync(
            caller.UserId,
            stamp => _visits.MoveAsync(
                request.VisitId,
                visit.Status,
                request.To,
                note,
                stamp,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);

        // ONLY THE CLOSE IS AUDITED, and that is what the cloud does. Every move
        // is already in hms_visit_status_log, which is the record of a move and
        // synchronises; auditing them as well would double every handover in the
        // owner's list. A visit ENDING is a different kind of event.
        if (VisitStatus.IsFinal(request.To))
        {
            await _audit.RecordAsync(
                "visit.closed",
                "visit",
                request.VisitId,
                caller.UserId,
                caller.Username,
                new Dictionary<string, object?>(3)
                {
                    ["from"] = visit.Status,
                    ["to"] = request.To,
                    ["note"] = note,
                },
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        var moved = await ReadAsync(request.VisitId, cancellationToken).ConfigureAwait(false);

        return moved ?? visit;
    }

    /// <summary>
    /// Who is waiting in one queue, with each one's latest vitals.
    /// </summary>
    /// <remarks>
    /// THE VITALS COME IN ONE EXTRA QUERY FOR THE WHOLE PAGE. Attaching them
    /// per row would make a forty-person queue forty-one round trips on a
    /// screen that polls every twenty seconds; leaving them off would make the
    /// triage queue a list of names, which is not what anybody is reading it
    /// for.
    /// </remarks>
    public async Task<IReadOnlyList<VisitDto>> QueueAsync(
        string status,
        Caller caller,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("visits", AccessLevel.View);

        var visits = await _visits.QueueAsync(status, limit, offset, cancellationToken).ConfigureAwait(false);

        return await WithVitalsAsync(visits, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Attach each visit's latest vitals, in one query.</summary>
    private async Task<IReadOnlyList<VisitDto>> WithVitalsAsync(
        IReadOnlyList<VisitDto> visits,
        CancellationToken cancellationToken)
    {
        if (visits.Count == 0)
        {
            return visits;
        }

        var ids = new List<string>(visits.Count);

        foreach (var visit in visits)
        {
            ids.Add(visit.Id);
        }

        var latest = await _vitals.LatestForVisitsAsync(ids, cancellationToken).ConfigureAwait(false);
        var now = _work.Instant;
        var decorated = new List<VisitDto>(visits.Count);

        foreach (var visit in visits)
        {
            decorated.Add(VisitRepository.Waiting(
                latest.TryGetValue(visit.Id, out var vitals) ? visit with { Vitals = vitals } : visit,
                now));
        }

        return decorated;
    }


    public async Task<IReadOnlyDictionary<string, int>> QueueCountsAsync(
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("visits", AccessLevel.View);

        return await _visits.QueueCountsAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<VisitDto?> FindAsync(
        string id,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("visits", AccessLevel.View);

        return await ReadAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// One visit with its vitals and its wait, WITHOUT a permission check.
    /// </summary>
    /// <remarks>
    /// PRIVATE, AND THE REASON IS WORTH STATING. Open and Move both read the
    /// visit back after writing it, and they have already established that this
    /// caller may act on visits — asking again would be a second database round
    /// trip to answer a question whose answer cannot have changed inside one
    /// request. Every PUBLIC path goes through FindAsync, which does check.
    /// </remarks>
    private async Task<VisitDto?> ReadAsync(string id, CancellationToken cancellationToken)
    {
        var visit = await _visits.FindAsync(id, cancellationToken).ConfigureAwait(false);

        if (visit is null)
        {
            return null;
        }

        var vitals = await _vitals.LatestAsync(id, cancellationToken).ConfigureAwait(false);

        return VisitRepository.Waiting(vitals is null ? visit : visit with { Vitals = vitals }, _work.Instant);
    }

    public async Task<IReadOnlyList<VisitMoveDto>> TrailAsync(
        string visitId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("visits", AccessLevel.View);

        return await _visits.TrailAsync(visitId, cancellationToken).ConfigureAwait(false);
    }

    private Task<Permit> Permit(Caller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);

        return _permits.ForAsync(caller, cancellationToken);
    }
}
