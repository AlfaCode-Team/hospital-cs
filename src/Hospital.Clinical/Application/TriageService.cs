using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Domain;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Application;

/// <summary>Recording triage measurements, and the move they cause.</summary>
public sealed class TriageService : ITriageService
{
    private readonly VitalsRepository _vitals;
    private readonly VisitRepository _visits;
    private readonly UnitOfWork _work;
    private readonly AuditTrail _audit;
    private readonly IPermits _permits;

    public TriageService(
        VitalsRepository vitals,
        VisitRepository visits,
        UnitOfWork work,
        AuditTrail audit,
        IPermits permits)
    {
        _permits = permits;
        _vitals = vitals;
        _visits = visits;
        _work = work;
        _audit = audit;
    }

    /// <summary>
    /// Record one set of measurements, and send the patient on if they were
    /// waiting for triage.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE MOVE HAPPENS ONLY FROM <c>waiting_triage</c>, and that restriction is
    /// the point rather than an optimisation. Vitals are taken again on an
    /// inpatient, before theatre, after a drip — and a rule that moved the visit
    /// every time would drag a patient back out of the lab and into the doctor's
    /// queue because a nurse recorded a temperature.
    /// </para>
    /// <para>
    /// THE WRITE AND THE MOVE ARE ONE UNIT OF WORK. Half of this — vitals
    /// recorded, visit left in triage — is a patient who has been seen and is
    /// still being called; the other half is a move with no measurements behind
    /// it. Both are worse than the whole thing failing and being retried.
    /// </para>
    /// </remarks>
    public async Task<TriageResult> RecordAsync(
        RecordVitalsRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // CREATE. In SRS 3.2 'vitals' is A for triage and the nurse, V for the
        // doctor and the administrator — so a doctor READS the chart and does
        // not fill it in, which is the division of labour the paper form has.
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("vitals", AccessLevel.Create);

        var errors = request.Validate();

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        // NOT A FIELD ERROR ON ONE BOX, because no single field is at fault:
        // the form was submitted empty. It is reported against `weight` only
        // because a 422 with no field at all scrolls a long form to nowhere.
        if (request.IsEmpty)
        {
            throw ValidationException.ForField("weight", "Record at least one measurement.");
        }

        var visit = await _visits.FindAsync(request.VisitId, cancellationToken).ConfigureAwait(false);

        if (visit is null)
        {
            throw new ServiceException(
                "visit.not_found",
                "There is no visit with that id on this node.",
                layer: "service.hospital.triage",
                status: ActionStatus.NotFound);
        }

        // A FINISHED VISIT TAKES NO MORE MEASUREMENTS. Its bill is settled and
        // its record is closed; a reading added afterwards is a reading nobody
        // acted on, filed where it looks as though somebody did.
        if (VisitStatus.IsFinal(visit.Status))
        {
            throw new ServiceException(
                "visit.closed",
                $"{visit.VisitNo} is {visit.StatusLabel.ToLowerInvariant()}, so no more vitals can be recorded on it. "
                + "Register a new visit for the patient instead.",
                layer: "service.hospital.triage",
                status: ActionStatus.Conflict);
        }

        var bmi = VitalSigns.Bmi(request.Weight, request.Height);
        var id = UnitOfWork.NewId();
        var moving = string.Equals(visit.Status, VisitStatus.WaitingTriage, StringComparison.Ordinal);

        await _work.WriteAsync(caller.UserId, async stamp =>
        {
            await _vitals
                .InsertAsync(id, request, bmi, stamp, cancellationToken)
                .ConfigureAwait(false);

            if (moving)
            {
                await _visits
                    .MoveAsync(
                        request.VisitId,
                        VisitStatus.WaitingTriage,
                        VisitStatus.WaitingDoctor,
                        "Vitals recorded",
                        stamp,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);

        var written = await _vitals.LatestAsync(request.VisitId, cancellationToken).ConfigureAwait(false);
        var after = await _visits.FindAsync(request.VisitId, cancellationToken).ConfigureAwait(false);

        return new TriageResult
        {
            // READ BACK, NOT ECHOED. The BMI, the recorded_at and the flags all
            // come from the stored row, so what the screen shows is what the
            // next person reading this visit will see.
            Vitals = written ?? throw new ServiceException(
                "vitals.record.failed",
                "The vitals were written but could not be read back.",
                layer: "service.hospital.triage"),
            Visit = VisitRepository.Waiting(after ?? visit, _work.Instant),
            MovedOn = moving,
        };
    }

    public async Task<IReadOnlyList<VitalsDto>> HistoryAsync(
        string visitId,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("vitals", AccessLevel.View);

        return await _vitals.ForVisitAsync(visitId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Void a set of vitals.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE VISIT IS NOT MOVED BACK. Recording vitals in triage sends the patient
    /// to the doctor; voiding them does not fetch the patient back out of the
    /// doctor's room, because by then a person has physically moved and the
    /// screen is not the authority on where they are. What it DOES undo is the
    /// chart and the urgency sort, which is what the void is for.
    /// </para>
    /// <para>
    /// IT IS AUDITED EVEN THOUGH THE CLOUD HAS NO SUCH ACTION YET, under the
    /// spelling the cloud uses for every other void it has
    /// (<c>bill.voided</c>, <c>expense.voided</c>) — so when that endpoint is
    /// added the two sides already agree. Taking back a clinical reading is
    /// exactly the event an audit log exists for.
    /// </para>
    /// </remarks>
    public async Task<TriageResult> VoidAsync(
        VoidVitalsRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // ALL, NOT CREATE. Taking a clinical reading back is the destructive
        // half of this module, and the matrix grants A on 'vitals' to exactly
        // the two roles that take them: triage and the nurse.
        var permit = await Permit(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("vitals", AccessLevel.All);

        var errors = request.Validate();

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var visitId = await _vitals.VisitOfAsync(request.Id, cancellationToken).ConfigureAwait(false);

        if (visitId is null)
        {
            // ONE ANSWER FOR "NEVER EXISTED" AND "ALREADY VOIDED". Both mean
            // there is nothing live to take back, and distinguishing them would
            // tell a caller which ids have been used.
            throw new ServiceException(
                "vitals.not_found",
                "There is no live set of vitals with that id on this node.",
                layer: "service.hospital.triage",
                status: ActionStatus.NotFound);
        }

        var reason = request.Reason.Trim();

        var affected = await _work.WriteAsync(
            caller.UserId,
            stamp => _vitals.VoidAsync(request.Id, reason, stamp, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        if (affected == 0)
        {
            throw new ServiceException(
                "vitals.void.raced",
                "Somebody else took that reading back while this was open.",
                layer: "service.hospital.triage",
                status: ActionStatus.Conflict);
        }

        await _audit.RecordAsync(
            "vitals.voided",
            "vitals",
            request.Id,
            caller.UserId,
            caller.Username,
            new Dictionary<string, object?>(2)
            {
                ["visit_id"] = visitId,
                ["reason"] = reason,
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var visit = await _visits.FindAsync(visitId, cancellationToken).ConfigureAwait(false);

        return new TriageResult
        {
            // WHATEVER IS LATEST NOW — which may be an earlier set, or nothing at
            // all. A screen that kept showing the voided numbers would be the one
            // place in the hospital where the void had not happened.
            Vitals = await _vitals.LatestAsync(visitId, cancellationToken).ConfigureAwait(false) ?? new VitalsDto(),
            Visit = visit is null ? new VisitDto() : VisitRepository.Waiting(visit, _work.Instant),
            MovedOn = false,
        };
    }

    private Task<Permit> Permit(Caller caller, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);

        return _permits.ForAsync(caller, cancellationToken);
    }
}
