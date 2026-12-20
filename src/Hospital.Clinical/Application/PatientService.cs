using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Clinical.Api.Contracts;
using Hospital.Clinical.Infrastructure.Persistence;
using Hospital.Data;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Application;

/// <summary>Registering and finding patients.</summary>
public sealed class PatientService : IPatientService
{
    private readonly PatientRepository _patients;
    private readonly NumberSequence _numbers;
    private readonly UnitOfWork _work;
    private readonly AuditTrail _audit;
    private readonly IPermits _permits;
    private readonly string _branchCode;

    public PatientService(
        PatientRepository patients,
        NumberSequence numbers,
        UnitOfWork work,
        AuditTrail audit,
        IPermits permits,
        string branchCode)
    {
        _permits = permits;
        _patients = patients;
        _numbers = numbers;
        _work = work;
        _audit = audit;
        _branchCode = branchCode;
    }

    /// <summary>
    /// Register a patient and issue a patient number.
    /// </summary>
    /// <remarks>
    /// THE NUMBER IS TAKEN INSIDE THE SAME TRANSACTION AS THE INSERT. Taken
    /// outside it, a failed insert burns a patient number and leaves a gap that
    /// somebody will later try to account for; taken inside, a rollback returns
    /// it. This is also what makes registration work with the network down —
    /// nothing in this method asks anything of the cloud.
    /// </remarks>
    public async Task<PatientDto> RegisterAsync(
        RegisterPatientRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // FIRST LINE, AS ON THE CLOUD. SRS 3.2 gives 'patients' an A to the
        // administrator and the records office, a C to the cashier (reception)
        // and a V to everybody clinical — so a doctor may look a patient up and
        // may not create one.
        await RequireAsync(caller, AccessLevel.Create, cancellationToken).ConfigureAwait(false);

        var errors = request.Validate();

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var patient = await _work.WriteAsync(caller.UserId, async stamp =>
        {
            var patientNo = await _numbers
                .NextAsync(_work.BranchId, _branchCode, NumberSequence.Patient, cancellationToken)
                .ConfigureAwait(false);

            return await _patients
                .InsertAsync(UnitOfWork.NewId(), patientNo, request, stamp, cancellationToken)
                .ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

        await _audit.RecordAsync(
            "patient.registered",
            "patient",
            patient.Id,
            caller.UserId,
            caller.Username,
            new Dictionary<string, object?>(1) { ["patient_no"] = patient.PatientNo },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return patient;
    }

    /// <summary>
    /// Correct a patient's details.
    /// </summary>
    /// <remarks>
    /// THE AUDIT LINE CARRIES THE BEFORE VALUES, not just which fields moved.
    /// FR-1.6 asks for an audit trail, and "the phone number was changed" is of
    /// no use to whoever is trying to work out which of two numbers was right.
    /// </remarks>
    public async Task<PatientDto> UpdateAsync(
        UpdatePatientRequest request,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // CREATE, AS ON THE CLOUD. The matrix spells C "create/edit", and every
        // change is stamped with who made it and kept in the record's history,
        // so correcting a phone number takes nothing away. What stays at A on
        // this row is the undo half — merging two records and deciding who is
        // private — which the records office holds and the desk does not.
        await RequireAsync(caller, AccessLevel.Create, cancellationToken).ConfigureAwait(false);

        var errors = request.Validate();

        if (errors.Count > 0)
        {
            throw new ValidationException(errors);
        }

        var before = await _patients.FindAsync(request.Id, cancellationToken).ConfigureAwait(false);

        if (before is null)
        {
            throw new ServiceException(
                "patient.not_found",
                "There is no patient with that id on this node.",
                layer: "service.hospital.patient",
                status: AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.NotFound);
        }

        var columns = request.Columns();

        if (columns.Count == 0)
        {
            // NOTHING EDITED IS NOT AN ERROR — see UpdatePatientRequest.Columns().
            return before;
        }

        var changed = await _work.WriteAsync(
            caller.UserId,
            stamp => _patients.UpdateAsync(request.Id, columns, stamp, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        if (changed == 0)
        {
            throw new ServiceException(
                "patient.update.failed",
                "That patient was merged or removed while this edit was open.",
                layer: "service.hospital.patient",
                status: AlfacodeTeam.ServicePlatform.Pipelines.Actions.ActionStatus.Conflict);
        }

        var details = new Dictionary<string, object?>(3)
        {
            ["changed"] = new List<string>(columns.Keys),
            ["before"] = Was(before, columns.Keys),
        };

        if (!string.IsNullOrWhiteSpace(request.Reason))
        {
            details["reason"] = request.Reason.Trim();
        }

        await _audit.RecordAsync(
            "patient.updated",
            "patient",
            request.Id,
            caller.UserId,
            caller.Username,
            details,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var after = await _patients.FindAsync(request.Id, cancellationToken).ConfigureAwait(false);

        return after ?? before;
    }

    /// <summary>What the edited fields held before the edit.</summary>
    private static Dictionary<string, object?> Was(PatientDto patient, IEnumerable<string> columns)
    {
        var before = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var column in columns)
        {
            before[column] = column switch
            {
                "full_name" => patient.FullName,
                "sex" => patient.Sex,
                "dob" => patient.Dob,
                "age_years" => patient.AgeYears,
                "phone" => patient.Phone,
                "address" => patient.Address,
                "next_of_kin_name" => patient.NextOfKinName,
                "next_of_kin_phone" => patient.NextOfKinPhone,
                "national_id" => patient.NationalId,
                "notes" => patient.Notes,

                // Unreachable while PatientRepository.Editable and this switch
                // agree, and named rather than silently dropped if they stop
                // agreeing — a blank "before" reads as "the field was empty".
                _ => "(not recorded)",
            };
        }

        return before;
    }

    public async Task<IReadOnlyList<PatientDto>> SearchAsync(
        string term,
        Caller caller,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync(caller, AccessLevel.View, cancellationToken).ConfigureAwait(false);

        return await _patients.SearchAsync(term ?? "", limit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PatientDto?> FindAsync(
        string id,
        Caller caller,
        CancellationToken cancellationToken = default)
    {
        await RequireAsync(caller, AccessLevel.View, cancellationToken).ConfigureAwait(false);

        return await _patients.FindAsync(id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Refuse unless this caller may act on patients at this level.
    /// </summary>
    /// <remarks>
    /// THE MODULE NAME IS THE MATRIX'S, not this class's. "patients" is a row of
    /// SRS 3.2 and the string is shared with the cloud, so it is written once
    /// here and nowhere else in the file.
    /// </remarks>
    private async Task RequireAsync(Caller caller, string level, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var permit = await _permits.ForAsync(caller, cancellationToken).ConfigureAwait(false);

        permit.Require("patients", level);
    }
}
