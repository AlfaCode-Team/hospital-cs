using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data.Policy;

namespace Hospital.Access.Api.Contracts;

/// <summary>What a workstation sends to sign in.</summary>
public sealed record LoginRequest
{
    public string Username { get; init; } = "";

    public string Password { get; init; } = "";

    /// <summary>Which machine this is, for the session list. Optional.</summary>
    public string ClientName { get; init; } = "";

    /// <summary>
    /// What is wrong with this, field by field.
    /// </summary>
    /// <remarks>
    /// SHAPE ONLY, NEVER STRENGTH. Whether the password is long enough is the
    /// cloud's business — it owns the password policy, and a branch node second
    ///-guessing it would refuse credentials that work, with a message the cloud
    /// never wrote. All this checks is that there is something to send.
    /// </remarks>
    public IReadOnlyDictionary<string, string> Validate()
    {
        var errors = new Dictionary<string, string>(2);

        if (Username.Trim().Length == 0)
        {
            errors["username"] = "Enter your username.";
        }

        if (Password.Length == 0)
        {
            errors["password"] = "Enter your password.";
        }

        return errors;
    }
}

/// <summary>A bearer token, as an action payload.</summary>
public sealed record SessionToken
{
    public string Token { get; init; } = "";

    /// <summary>
    /// Set by a client for a request it made on its own, rather than because
    /// somebody did something.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE IDLE WINDOW IS MEASURED FROM THE LAST SIGN OF A PERSON. A console
    /// polling its queue tiles every twenty seconds is a sign that a machine is
    /// switched on, and counting it slid the window forward for ever — a
    /// reception terminal left open all night was signed in all night, which is
    /// the one thing the fifteen-minute timeout exists to prevent.
    /// </para>
    /// <para>
    /// FALSE MEANS INTERACTIVE, DELIBERATELY. A client that has never heard of
    /// this behaves exactly as it did before, so the failure mode of a forgotten
    /// declaration is a session that lives too long rather than one that ends
    /// under somebody's hands.
    /// </para>
    /// </remarks>
    public bool Background { get; init; }
}

/// <summary>
/// Who is signed in — everything the node knows about them, and no more.
/// </summary>
/// <remarks>
/// NO PASSWORD FIELD, NO HASH FIELD, AND NOT BY OMISSION. This node never holds
/// either: the hash is stripped from every <c>hms_users</c> row on its way in
/// (see <c>SyncRedaction</c>), so there is nothing here that could be added.
/// </remarks>
public sealed record SignedInUser
{
    public string UserId { get; init; } = "";

    public string Username { get; init; } = "";

    public string FullName { get; init; } = "";

    public string? BranchId { get; init; }

    public string BranchCode { get; init; } = "";

    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>
    /// The cloud says this password was set by an administrator.
    /// </summary>
    /// <remarks>
    /// REPORTED, NOT ENFORCED HERE, and the difference is the point. Changing a
    /// password is the cloud's job — this node has no password-change action,
    /// because it holds no hash to change. The flag is passed through so the
    /// workstation can send the user to the cloud's own screen.
    /// </remarks>
    public bool MustChangePassword { get; init; }

    /// <summary>
    /// What this person may reach, module by module — <c>{"patients": "all"}</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// SENT FROM THE SERVER, NOT COMPUTED IN THE BROWSER, and this is the single
    /// most important thing about it. The matrix exists once, in
    /// <c>PermissionMatrix</c>, cross-checked against the cloud's copy by a
    /// test. A JavaScript copy of the same table would be a THIRD transcription
    /// of SRS 3.2 that no test compares, and it would drift — showing a nurse a
    /// button whose action answers 403, or hiding one that works.
    /// </para>
    /// <para>
    /// IT IS FOR DRAWING, NEVER FOR DECIDING. The console hides what this map
    /// does not grant, so nobody is offered a screen that refuses them; the
    /// refusal itself is still made by the service, against the same matrix, on
    /// every call. UI-2 is "a left menu showing only the modules allowed" — a
    /// menu, not a lock.
    /// </para>
    /// </remarks>
    public IReadOnlyDictionary<string, string> Permissions { get; init; } =
        new Dictionary<string, string>(0);
}

/// <summary>What came down at sign-in, and how it went.</summary>
public sealed record HydrationReport
{
    /// <summary>Had this node never pulled anything before?</summary>
    public bool WasFirstSync { get; init; }

    public int Pulled { get; init; }

    public int Pushed { get; init; }

    /// <summary>Anything that went wrong while fetching. Empty on a clean run.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>The cloud had more to send than one sign-in waited for.</summary>
    public bool HasMore { get; init; }
}

/// <summary>A successful sign-in.</summary>
public sealed record LoginResult
{
    public string Token { get; init; } = "";

    public string ExpiresAt { get; init; } = "";

    public SignedInUser User { get; init; } = new();

    /// <summary>
    /// The hospital's settings, as the cloud returned them.
    /// </summary>
    /// <remarks>
    /// PASSED THROUGH VERBATIM rather than modelled. The console reads these to
    /// draw itself, the cloud grows them over time, and a typed record here would
    /// have to grow with it — silently dropping any key added on the other side
    /// until somebody noticed a missing field on a screen.
    /// </remarks>
    public IReadOnlyDictionary<string, object?> Settings { get; init; }
        = new Dictionary<string, object?>();

    /// <summary>This branch's own row, for a receipt header.</summary>
    public IReadOnlyDictionary<string, object?>? Branch { get; init; }

    public HydrationReport Sync { get; init; } = new();

    /// <summary>
    /// A sentence about this computer's clock, or null when it is close enough.
    /// </summary>
    /// <remarks>
    /// RETURNED WITH A SUCCESSFUL SIGN-IN, NOT INSTEAD OF ONE. See
    /// <see cref="Hospital.Data.ClockCheck"/> for why a wrong clock warns rather
    /// than refusing: the shift has to start, and the person who can fix a clock
    /// is not usually the person signing in.
    /// </remarks>
    public string? ClockWarning { get; init; }

    /// <summary>How far out, in seconds. Positive means this computer is ahead.</summary>
    public double? ClockSkewSeconds { get; init; }
}

/// <summary>
/// Signing in to a branch node — which is to say, signing in to the cloud.
/// </summary>
/// <remarks>
/// <para>
/// SIGN-IN ALWAYS NEEDS THE INTERNET, AND THAT IS A REQUIREMENT, NOT A LIMIT.
/// There is deliberately no local credential check and no cached-password
/// fallback: the password is verified by the cloud, every time, against the one
/// copy of it that exists. What that buys is everything a local check costs —
/// a member of staff removed in the cloud cannot sign in at the branch an hour
/// later, a changed password takes effect at once everywhere, and the branch
/// machine holds no secret worth stealing.
/// </para>
/// <para>
/// WHAT SURVIVES WITHOUT THE INTERNET IS THE SESSION, NOT THE SIGN-IN. Once
/// signed in, every request is resolved against this node's own
/// <c>hms_sessions</c> table, which is one of the three tables that deliberately
/// never sync. So a branch that loses its line keeps working for as long as the
/// shift lasts — SYNC-1 — and pays the price only at the next sign-in, which is
/// the one moment where being online is cheap.
/// </para>
/// <para>
/// AND SIGN-IN IS WHEN THE TENANT ARRIVES. A node that has never pulled anything
/// has an empty replica, so the first successful sign-in fetches the branch's
/// whole dataset before it returns; a later one tops it up. That is why the
/// requirement to be online is not merely an inconvenience accepted — it is the
/// moment the node is made useful.
/// </para>
/// </remarks>
public interface IAccessService
{
    /// <summary>
    /// Verify a username and password AT THE CLOUD, open a local session, and
    /// bring this branch's data down.
    /// </summary>
    /// <exception cref="AlfacodeTeam.ServicePlatform.Exceptions.SecurityException">
    /// The cloud refused the credentials. The message is the cloud's own, which
    /// deliberately does not say which half was wrong.
    /// </exception>
    /// <exception cref="AlfacodeTeam.ServicePlatform.Exceptions.ServiceException">
    /// The cloud could not be reached, or this node has not been paired with one.
    /// </exception>
    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Who holds this token, or null when nobody does.
    /// </summary>
    /// <param name="slide">
    /// Whether this request counts as a person being here. False for a poll —
    /// see <see cref="SessionToken.Background"/>. The session still EXPIRES on
    /// time either way, because the lookup filters on <c>expires_at</c>: a tab
    /// polling an abandoned desk gets a 401 fifteen minutes after the last real
    /// request rather than never.
    /// </param>
    /// <remarks>
    /// ENTIRELY LOCAL AND ENTIRELY OFFLINE. This is the half that must keep
    /// working when the line is down, so it reads only this node's own tables and
    /// never dials out.
    /// </remarks>
    Task<SignedInUser?> ResolveAsync(
        string token,
        bool slide = true,
        CancellationToken cancellationToken = default);

    /// <summary>End this session. Idempotent: signing out twice is not an error.</summary>
    Task LogoutAsync(string token, CancellationToken cancellationToken = default);

    /// <summary>
    /// Who is signed in on this node now.
    /// </summary>
    /// <remarks>
    /// WHY A BRANCH NEEDS THIS. One machine at reception is used by three
    /// people across a day, and the commonest thing that goes wrong is the
    /// previous shift never signing out — so the next person's work is recorded
    /// under somebody else's name. This is the screen that shows it and the
    /// means to fix it, and it is why the idle timeout exists as well.
    /// </remarks>
    Task<IReadOnlyList<OpenSessionDto>> SessionsAsync(Caller caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sign somebody else out.
    /// </summary>
    /// <returns>False when that session had already ended, which is not an error.</returns>
    Task<bool> EndSessionAsync(string id, Caller caller, CancellationToken cancellationToken = default);
}

/// <summary>A session open on this node, as a screen shows it.</summary>
/// <remarks>
/// NO TOKEN AND NO DIGEST. The node stores a digest INSTEAD of the token
/// precisely so that nothing it serves can be replayed; putting either on this
/// DTO would undo that for the sake of a column nobody reads.
/// </remarks>
public sealed record OpenSessionDto
{
    public string Id { get; init; } = "";

    public string UserId { get; init; } = "";

    public string Username { get; init; } = "";

    public string FullName { get; init; } = "";

    public string? ClientName { get; init; }

    public string? Ip { get; init; }

    public string LastSeenAt { get; init; } = "";

    public string ExpiresAt { get; init; } = "";

    /// <summary>True for the caller's own session — the one they must not be offered an "end" button for.</summary>
    public bool IsMine { get; init; }
}
