using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Data.Policy;
using Hospital.Sync.Api.Contracts;

namespace Hospital.Sync.Infrastructure.Controllers;

/// <summary>
/// The two things an operator asks of synchronisation: how is it, and go now.
/// </summary>
/// <remarks>
/// There is no <c>pull</c> or <c>push</c> action here, and that is the shape of
/// this node: it DIALS OUT and never answers. A node behind a hospital's router
/// has no reachable address, which is why the exchange is initiated from this
/// side — so there is no endpoint for a peer to call.
/// </remarks>
public sealed class SyncController
{
    private readonly ISyncService _sync;
    private readonly IPermits _permits;

    public SyncController(ISyncService sync, IPermits permits)
    {
        _sync = sync;
        _permits = permits;
    }

    /// <summary>
    /// How this node's synchronisation is doing.
    /// </summary>
    /// <remarks>
    /// UNGATED, AND THAT IS A DECISION. In SRS 3.2 'sync' belongs to the owner
    /// and the administrator — but this is not the cloud's sync screen, it is
    /// THIS MACHINE'S health, and it sits in the console's header for everybody
    /// because "this node has not reached the cloud since Tuesday" has to reach
    /// whoever is actually standing there at eight in the morning. It discloses
    /// no patient data: a revision number, two cursors and a count.
    /// </remarks>
    public async Task<ActionResult> Status(CancellationToken cancellationToken)
    {
        return ActionResult.Ok(await _sync.StatusAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Exchange with the cloud, now.
    /// </summary>
    /// <remarks>
    /// A FAILED EXCHANGE IS Ok, NOT Failed, and the distinction is deliberate.
    /// The result carries what happened, including the errors, because the
    /// caller asked "what happened when you tried" and got an answer. Returning
    /// a failure would make the admin screen show a red box instead of the three
    /// facts SYNC-9 requires it to show — and the node being unable to reach its
    /// cloud is a normal condition here, not a fault in the request.
    /// </remarks>
    public async Task<ActionResult> Now(Identity? identity, CancellationToken cancellationToken)
    {
        await Require(identity, AccessLevel.All, cancellationToken).ConfigureAwait(false);

        return ActionResult.Ok(await _sync.DrainAsync(cancellationToken: cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The timer's exchange — the same work, with no person behind it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A SECOND ACTION RATHER THAN A SYNTHETIC IDENTITY. <c>sync.now</c> is now
    /// gated on 'sync', and the timer dispatches with <c>identity: null</c> — so
    /// either the timer stops working, or it is handed a made-up signed-in user,
    /// which is the "no identity means permitted" hole written down as a
    /// feature. Splitting the verb keeps the gate real.
    /// </para>
    /// <para>
    /// IT HAS NO ROUTE. <c>HospitalApi</c> is the whole HTTP surface of this
    /// node — three literal route declarations per resource and no catch-all —
    /// so an action nothing routes is not reachable from the network. That is
    /// what makes it safe to leave ungated, and it is pinned by a test.
    /// </para>
    /// </remarks>
    public async Task<ActionResult> Tick(CancellationToken cancellationToken)
    {
        return ActionResult.Ok(await _sync.DrainAsync(cancellationToken: cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The rows one side refused and nobody has dealt with.</summary>
    public async Task<ActionResult> Rejects(
        RejectQuery body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        await Require(identity, AccessLevel.View, cancellationToken).ConfigureAwait(false);

        return ActionResult.Ok(await _sync.RejectsAsync(body.Limit, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Mark one as dealt with.</summary>
    public async Task<ActionResult> ClearReject(
        RejectReference body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        await Require(identity, AccessLevel.All, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return ActionResult.Invalid(new System.Collections.Generic.Dictionary<string, string>(1)
            {
                ["id"] = "Which refused row?",
            });
        }

        var cleared = await _sync
            .ClearRejectAsync(
                body.Id,
                identity is { IsAuthenticated: true } ? identity.UserId : null,
                cancellationToken)
            .ConfigureAwait(false);

        // ALREADY CLEARED IS NOT AN ERROR — two people looking at the same
        // screen is the normal cause, and refusing the second would suggest
        // something went wrong.
        return ActionResult.Ok(new { cleared });
    }

    private async Task Require(Identity? identity, string level, CancellationToken cancellationToken)
    {
        var permit = await _permits
            .ForAsync(Caller.Of(identity), cancellationToken)
            .ConfigureAwait(false);

        permit.Require("sync", level);
    }
}

public sealed record RejectQuery
{
    public int Limit { get; init; } = 50;
}

public sealed record RejectReference
{
    public string Id { get; init; } = "";
}
