using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data.Policy;

namespace Hospital.Clinical.Infrastructure.Controllers;

/// <summary>
/// The documents reception hands over, and the ones still waiting for paper.
/// </summary>
/// <remarks>
/// PRINTING IS A POST AND NEVER A GET, because each one WRITES — it records that
/// a print happened and decides whether this is a duplicate. A GET would mean a
/// browser's prefetch, a refresh or a back button quietly issuing copies.
/// Reading the queue is the one GET here, because it changes nothing.
/// </remarks>
public sealed class PrintController
{
    private readonly IPrintService _print;

    public PrintController(IPrintService print) => _print = print;

    public async Task<ActionResult> Card(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _print.CardAsync(body.Id, Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    public async Task<ActionResult> Slip(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _print.SlipAsync(body.Id, Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    public async Task<ActionResult> Receipt(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _print.ReceiptAsync(body.Id, Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    public async Task<ActionResult> Invoice(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _print.InvoiceAsync(body.Id, Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    public async Task<ActionResult> Prescription(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _print.PrescriptionAsync(body.Id, Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false));

    public async Task<ActionResult> ShiftSummary(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _print.ShiftSummaryAsync(body.Id, Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false));

    /// <summary>What has been rendered and has not reached a printer.</summary>
    public async Task<ActionResult> Waiting(Identity? identity, CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _print.WaitingAsync(Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    public async Task<ActionResult> Retry(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return Which("Which waiting document?");
        }

        return ActionResult.Ok(
            await _print.RetryAsync(body.Id, Caller.Of(identity), cancellationToken).ConfigureAwait(false));
    }

    /// <remarks>
    /// A POST AND NOT A DELETE, like every other state change in this API — the
    /// node's own convention, kept rather than reasoned about per endpoint.
    /// </remarks>
    public async Task<ActionResult> Abandon(
        PrintReference body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return Which("Which waiting document?");
        }

        var abandoned = await _print
            .AbandonAsync(body.Id, Caller.Of(identity), cancellationToken)
            .ConfigureAwait(false);

        return ActionResult.Ok(new { abandoned });
    }

    private static ActionResult Which(string message) =>
        ActionResult.Invalid(new System.Collections.Generic.Dictionary<string, string>(1)
        {
            ["id"] = message,
        });
}

public sealed record PrintReference
{
    public string Id { get; init; } = "";
}
