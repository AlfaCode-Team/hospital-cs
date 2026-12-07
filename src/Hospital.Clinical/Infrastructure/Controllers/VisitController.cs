using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Infrastructure.Controllers;

public sealed class VisitController
{
    private readonly IVisitService _visits;

    public VisitController(IVisitService visits) => _visits = visits;

    /// <param name="identity">
    /// Who is doing this — written into <c>created_by</c>. See
    /// <see cref="PatientController"/> for why it is nullable.
    /// </param>
    public async Task<ActionResult> Open(
        OpenVisitRequest body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        var errors = body.Validate();

        if (errors.Count > 0)
        {
            return ActionResult.Invalid(errors);
        }

        return ActionResult.Created(
            await _visits.OpenAsync(body, Caller.Of(identity), cancellationToken).ConfigureAwait(false));
    }

    /// <param name="identity">
    /// Carries the ROLES as well as the author. SRS 4.2 gives a receptionist and
    /// an administrator a manual send, so the move rule needs them; a guest has
    /// none and therefore gets the ordinary path only.
    /// </param>
    public async Task<ActionResult> Move(
        MoveVisitRequest body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        return ActionResult.Ok(
            await _visits
                .MoveAsync(body, Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false));
    }

    /// <summary>
    /// One queue, or the counts for all of them.
    /// </summary>
    /// <remarks>
    /// An empty status asks for the counts. That keeps a dashboard to one action
    /// instead of two, and the dashboard is the screen that is open all day.
    /// </remarks>
    public async Task<ActionResult> Queue(
        QueueRequest body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        var caller = Caller.Of(identity);

        if (string.IsNullOrWhiteSpace(body.Status))
        {
            return ActionResult.Ok(
                await _visits.QueueCountsAsync(caller, cancellationToken).ConfigureAwait(false));
        }

        // A DEPARTMENT'S SHORT NAME IS ACCEPTED TOO — "triage" for
        // "waiting_triage" — because that is what the cloud's own API takes and
        // what a person typing a URL will try.
        var status = Domain.VisitStatus.Exists(body.Status)
            ? body.Status
            : Domain.VisitStatus.ForQueue(body.Status);

        // AN UNKNOWN QUEUE IS AN ERROR, NOT AN EMPTY LIST. Returning [] would
        // render "Nobody is waiting" for a queue that does not exist — which is
        // what a quiet shift looks like, so nobody would ever investigate it.
        if (status is null)
        {
            return ActionResult.Invalid(new Dictionary<string, string>(1)
            {
                ["status"] = "There is no such queue. The queues are: "
                    + string.Join(", ", Domain.VisitStatus.All) + ".",
            });
        }

        return ActionResult.Ok(
            await _visits.QueueAsync(status, caller, body.Limit, body.Offset, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Everywhere a visit has been.</summary>
    /// <remarks>
    /// THE TRAIL IS WHY THE WAITING TIME CAN BE RIGHT. It is also the answer to
    /// "who sent this patient back to the cashier", which hms_visit_status_log
    /// has recorded since the first version and nothing could read.
    /// </remarks>
    public async Task<ActionResult> Trail(
        VisitReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _visits
                .TrailAsync(body.Id, Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false));
}

public sealed record VisitReference
{
    public string Id { get; init; } = "";
}

public sealed record QueueRequest
{
    public string Status { get; init; } = "";

    public int Limit { get; init; } = 100;

    /// <summary>
    /// How many to skip — the "show more" of a long queue.
    /// </summary>
    /// <remarks>
    /// AN OFFSET IS SAFE HERE IN A WAY IT IS NOT ON A CURSORED LIST, because the
    /// sort is urgency then entry time: a page boundary moves only when somebody
    /// is triaged or sent on, which is the change the reader wants to see anyway.
    /// </remarks>
    public int Offset { get; init; }
}
