using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Data.Policy;
using Hospital.Screens.Api.Contracts;
using Hospital.Screens.Domain;

namespace Hospital.Screens.Infrastructure.Controllers;

/// <summary>
/// The console's screens over HTTP.
/// </summary>
/// <remarks>
/// FIVE ACTIONS FOR THE WHOLE CONSOLE, because the screens differ in their
/// declaration and not in their shape. The alternative — one route per screen —
/// would be some hundreds of routes, each a place to forget the permission
/// check that is here exactly once, in the service behind this.
/// </remarks>
public sealed class ScreenController
{
    private readonly IScreenService _screens;

    public ScreenController(IScreenService screens) => _screens = screens;

    public async Task<ActionResult> Nav(
        Identity? identity,
        CancellationToken cancellationToken) =>
        ActionResult.Ok(await _screens.NavAsync(Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    public async Task<ActionResult> List(
        ListQuery body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        await Guarded(
                () => _screens.ListAsync(body, Caller.Of(identity), cancellationToken))
            .ConfigureAwait(false);

    public async Task<ActionResult> Detail(
        DetailQuery body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        await Guarded(
                () => _screens.DetailAsync(body, Caller.Of(identity), cancellationToken))
            .ConfigureAwait(false);

    public async Task<ActionResult> Form(
        FormRequest body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        await Guarded(
                () => _screens.FormAsync(body.Action, body.Id, Caller.Of(identity), cancellationToken))
            .ConfigureAwait(false);

    public async Task<ActionResult> Write(
        WriteRequest body,
        Identity? identity,
        CancellationToken cancellationToken) =>
        await Guarded(
                () => _screens.WriteAsync(body, Caller.Of(identity), cancellationToken))
            .ConfigureAwait(false);

    /// <summary>
    /// Turns the three refusals this engine can make into answers a console can
    /// draw, and lets everything else go to the error pipeline.
    /// </summary>
    /// <remarks>
    /// A SCREEN THAT DOES NOT EXIST IS A 404, not a 500: the console asks for
    /// screens by name and a stale browser tab asking for one that was renamed
    /// is an ordinary event, not a fault in the node.
    /// </remarks>
    private static async Task<ActionResult> Guarded<T>(Func<Task<T>> body)
    {
        try
        {
            return ActionResult.Ok(await body().ConfigureAwait(false));
        }
        catch (ScreenValidationException invalid)
        {
            return ActionResult.Invalid(invalid.Errors);
        }
        catch (KeyNotFoundException missing)
        {
            return ActionResult.NotFound(missing.Message);
        }
        catch (NotSupportedException unsupported)
        {
            // NOT AN ERROR, A LIMIT. The console asked for something this
            // release genuinely cannot do here, and said so in the offer; a
            // person who pressed it anyway is owed the same sentence.
            return ActionResult.Invalid(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["action"] = unsupported.Message,
            });
        }
    }
}

/// <summary>A request for one action's form.</summary>
public sealed class FormRequest
{
    public string Action { get; set; } = "";

    /// <summary>
    /// The record the form is being opened on, where the console is standing on
    /// one. Optional: the same form is opened from a list, with no record behind
    /// it, and then there is nothing to fill in.
    /// </summary>
    public string? Id { get; set; }
}
