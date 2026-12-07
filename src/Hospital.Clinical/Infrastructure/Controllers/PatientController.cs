using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Infrastructure.Controllers;

/// <summary>Three lines each: request in, service, result out.</summary>
public sealed class PatientController
{
    private readonly IPatientService _patients;

    public PatientController(IPatientService patients) => _patients = patients;

    /// <param name="identity">
    /// Who is doing this, resolved from the caller's session before the dispatch
    /// and written into <c>created_by</c>. Nullable because the kernel fills this
    /// from the request and a direct dispatch — the <c>check</c> command, a test —
    /// supplies none; a null author is recorded as null rather than invented.
    /// </param>
    public async Task<ActionResult> Register(
        RegisterPatientRequest body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        var errors = body.Validate();

        if (errors.Count > 0)
        {
            return ActionResult.Invalid(errors);
        }

        return ActionResult.Created(
            await _patients.RegisterAsync(body, Caller.Of(identity), cancellationToken).ConfigureAwait(false));
    }

    public async Task<ActionResult> Update(
        UpdatePatientRequest body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        var errors = body.Validate();

        if (errors.Count > 0)
        {
            return ActionResult.Invalid(errors);
        }

        return ActionResult.Ok(
            await _patients.UpdateAsync(body, Caller.Of(identity), cancellationToken).ConfigureAwait(false));
    }

    public async Task<ActionResult> Search(
        PatientSearch body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        return ActionResult.Ok(
            await _patients
                .SearchAsync(body.Term, Caller.Of(identity), body.Limit, cancellationToken)
                .ConfigureAwait(false));
    }

    public async Task<ActionResult> Get(
        PatientReference body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        var patient = await _patients
            .FindAsync(body.Id, Caller.Of(identity), cancellationToken)
            .ConfigureAwait(false);

        return patient is null
            ? ActionResult.NotFound($"No patient [{body.Id}] on this node.", "patient.not_found")
            : ActionResult.Ok(patient);
    }
}

public sealed record PatientSearch
{
    public string Term { get; init; } = "";

    public int Limit { get; init; } = 25;
}

public sealed record PatientReference
{
    public string Id { get; init; } = "";
}
