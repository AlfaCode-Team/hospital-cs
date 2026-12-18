using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using AlfacodeTeam.ServicePlatform.Security;
using Hospital.Access.Api.Contracts;
using Hospital.Data.Policy;

namespace Hospital.Access.Infrastructure.Controllers;

/// <summary>
/// Signing in, signing out, and who am I.
/// </summary>
/// <remarks>
/// <para>
/// THREE ACTIONS, AND THE ABSENT FOURTH IS THE POINT. There is no
/// <c>changePassword</c> here, and there never will be: this node holds no
/// password hash to change (see <c>SyncRedaction</c>), so the only honest place
/// to change one is the cloud. A branch-side password screen would either need a
/// hash locally — undoing the reason there is none — or write one to the cloud
/// while pretending to be local.
/// </para>
/// <para>
/// There is likewise no action to add a user, assign a role, unlock an account or
/// edit a setting. A branch node is a TENANT node: it does the hospital's work
/// and administers nothing.
/// </para>
/// <para>
/// AND THERE IS NO SEPARATE "me": <c>GET /auth/me</c> is routed to
/// <see cref="Resolve"/>, because resolving the caller's token and answering "who
/// is this" are the same question. A second action reading the identity the guard
/// had already resolved would be cheaper by one query and would answer with less
/// — the kernel's <c>Identity</c> carries no branch code and no
/// must-change-password flag, so the console would get a different shape from
/// <c>/auth/me</c> than it got from <c>/auth/login</c>.
/// </para>
/// </remarks>
public sealed class AccessController
{
    private readonly IAccessService _access;

    public AccessController(IAccessService access) => _access = access;

    public async Task<ActionResult> Login(LoginRequest body, CancellationToken cancellationToken)
    {
        var errors = body.Validate();

        if (errors.Count > 0)
        {
            return ActionResult.Invalid(errors);
        }

        return ActionResult.Ok(await _access.LoginAsync(body, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Who holds this token.
    /// </summary>
    /// <remarks>
    /// A FAILURE, NOT AN EMPTY SUCCESS, when nobody does — the HTTP layer turns
    /// <see cref="ActionStatus.Unauthenticated"/> into a 401, and a 200 carrying
    /// null would make every guarded route have to decide for itself what null
    /// meant.
    /// </remarks>
    public async Task<ActionResult> Resolve(SessionToken body, CancellationToken cancellationToken)
    {
        // THE CLIENT SAYS WHETHER A PERSON ASKED. Everything else about the
        // answer is the same; all this decides is whether the idle window moves.
        var user = await _access
            .ResolveAsync(body.Token, slide: !body.Background, cancellationToken)
            .ConfigureAwait(false);

        return user is null
            ? ActionResult.Unauthenticated(
                "Sign in again — this session is not valid or has timed out.",
                "access.session.invalid")
            : ActionResult.Ok(user);
    }

    public async Task<ActionResult> Logout(SessionToken body, CancellationToken cancellationToken)
    {
        await _access.LogoutAsync(body.Token, cancellationToken).ConfigureAwait(false);

        return ActionResult.NoContent();
    }

    /// <summary>Who is signed in on this node now.</summary>
    public async Task<ActionResult> Sessions(Identity? identity, CancellationToken cancellationToken) =>
        ActionResult.Ok(
            await _access.SessionsAsync(Caller.Of(identity), cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Sign somebody else out.
    /// </summary>
    /// <remarks>
    /// A POST AND NOT A DELETE, like every other state change in this API. The
    /// node's own convention, kept rather than reasoned about per endpoint.
    /// </remarks>
    public async Task<ActionResult> EndSession(
        SessionReference body,
        Identity? identity,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(body.Id))
        {
            return ActionResult.Invalid(new System.Collections.Generic.Dictionary<string, string>(1)
            {
                ["id"] = "Which session?",
            });
        }

        var ended = await _access
            .EndSessionAsync(body.Id, Caller.Of(identity), cancellationToken)
            .ConfigureAwait(false);

        return ActionResult.Ok(new { ended });
    }
}

public sealed record SessionReference
{
    public string Id { get; init; } = "";
}
