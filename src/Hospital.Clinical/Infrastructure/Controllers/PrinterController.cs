using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Clinical.Api.Contracts;
using Hospital.Data.Policy;
using Hospital.Data.Printing;

namespace Hospital.Clinical.Infrastructure.Controllers;

/// <summary>
/// The printers on this computer — an administrator's screen.
/// </summary>
/// <remarks>
/// THE CHOICES ARE SERVED FROM THE SERVER, not written into the console. The
/// transports, roles and papers a node supports are decided by what
/// <see cref="Printers"/> can actually reach, so a console carrying its own copy
/// of the list would offer an option that fails at the moment a patient is
/// waiting. <see cref="Options"/> is that one list.
/// </remarks>
public sealed class PrinterController
{
    private readonly IPrinterService _printers;

    public PrinterController(IPrinterService printers) => _printers = printers;

    public async Task<ActionResult> List(Identity? identity, CancellationToken cancellationToken) =>
        ActionResult.Ok(new
        {
            printers = await _printers.ListAsync(Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false),
        });

    /// <summary>What this node can be asked for — the console's dropdowns.</summary>
    /// <remarks>
    /// NO PERMISSION CHECK, AND NOTHING SENSITIVE. It is a list of the four
    /// words this build understands; the screen that uses it is already behind
    /// an admin gate, and gating the vocabulary as well would mean a console
    /// that cannot render the form it is about to be refused.
    /// </remarks>
    public Task<ActionResult> Options(Identity? identity, CancellationToken cancellationToken) =>
        Task.FromResult(ActionResult.Ok(new
        {
            roles = PrinterRole.All,
            transports = PrinterTransport.All,
            papers = PaperKind.All,
            rawPort = Printers.RawPort,

            // THE MAKES, WITH WHAT EACH ONE IMPLIES. The console fills the
            // paper, the cut and the drawer from whichever is chosen, so the
            // person setting up a till answers the one question they can — which
            // printer is this? — instead of three they cannot.
            models = Models(),
        }));

    private static IReadOnlyList<object> Models()
    {
        var models = new List<object>(PrinterModel.Catalogue.Count);

        foreach (var model in PrinterModel.Catalogue)
        {
            models.Add(new
            {
                id = model.Id,
                label = model.Label,
                paper = model.Paper,
                transport = model.Transport,
                hasCutter = model.Cut != CutCommand.None,
                hasDrawer = model.HasDrawer,
                thermal = model.IsThermal,
                hint = model.Hint,
            });
        }

        return models;
    }

    public async Task<ActionResult> Save(
        SavePrinterRequest body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _printers.SaveAsync(body, Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    public async Task<ActionResult> Remove(
        PrinterReference body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return Which();
        }

        var removed = await _printers
            .RemoveAsync(body.Id, Caller.Of(identity), cancellationToken)
            .ConfigureAwait(false);

        return ActionResult.Ok(new { removed });
    }

    /// <summary>The print queues this machine can see, so nobody types one.</summary>
    public async Task<ActionResult> Discover(
        TransportReference body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(new
        {
            queues = await _printers
                .DiscoverAsync(body.Transport, Caller.Of(identity), cancellationToken)
                .ConfigureAwait(false),
        });

    public async Task<ActionResult> Test(
        PrinterReference body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return Which();
        }

        return ActionResult.Ok(
            await _printers.TestAsync(body.Id, Caller.Of(identity), cancellationToken).ConfigureAwait(false));
    }

    private static ActionResult Which() =>
        ActionResult.Invalid(new Dictionary<string, string>(1) { ["id"] = "Which printer?" });
}

public sealed record PrinterReference
{
    public string Id { get; init; } = "";
}

public sealed record TransportReference
{
    public string Transport { get; init; } = "";
}
