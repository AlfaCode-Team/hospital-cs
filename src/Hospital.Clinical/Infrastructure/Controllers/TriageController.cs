using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Infrastructure.Controllers;

public sealed class TriageController
{
    private readonly ITriageService _triage;

    public TriageController(ITriageService triage) => _triage = triage;

    public async Task<ActionResult> Record(
        RecordVitalsRequest body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        var errors = body.Validate();

        if (errors.Count > 0)
        {
            return ActionResult.Invalid(errors);
        }

        return ActionResult.Created(
            await _triage
                .RecordAsync(body, Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false));
    }

    public async Task<ActionResult> History(
        VitalsHistoryRequest body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _triage
                .HistoryAsync(body.VisitId, Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false));

    public async Task<ActionResult> Void(
        VoidVitalsRequest body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        var errors = body.Validate();

        if (errors.Count > 0)
        {
            return ActionResult.Invalid(errors);
        }

        return ActionResult.Ok(
            await _triage.VoidAsync(body, Caller.Of(identity), cancellationToken).ConfigureAwait(false));
    }
}

public sealed record VitalsHistoryRequest
{
    public string VisitId { get; init; } = "";
}
