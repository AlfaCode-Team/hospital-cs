using System.Collections.Generic;

namespace Hospital.Node.Setup;

/// <summary>
/// What the setup screen is told, and what it sends back.
/// </summary>
/// <remarks>
/// NO SECRET EVER TRAVELS OUTWARDS. <see cref="SetupState"/> carries whether a
/// sync key and a certificate password are SET and never what they are: the
/// page is served over loopback to the person installing the machine, but a
/// screenshot of a setup screen ends up in a support ticket, and a key that has
/// been in one cannot be un-shared. The form sends a key IN, and the node
/// writes it to a file only it can read.
/// </remarks>
public sealed record SetupState
{
    /// <summary>Is this node already able to start?</summary>
    public bool Configured { get; init; }

    /// <summary>What is still missing or wrong, in the words the banner uses.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>The file the node read, or the one it would write.</summary>
    public string SettingsFile { get; init; } = "";

    /// <summary>Can this process write that file?</summary>
    public bool Writable { get; init; }

    /// <summary>Everything but the secrets, ready to fill a form.</summary>
    public IReadOnlyDictionary<string, string> Values { get; init; }
        = new Dictionary<string, string>();

    /// <summary>Keys that hold a secret and currently have one.</summary>
    public IReadOnlyList<string> SecretsSet { get; init; } = [];

    /// <summary>
    /// Variables set in the real environment, which the file cannot override.
    /// </summary>
    /// <remarks>
    /// NAMED, BECAUSE THIS IS THE FAULT THE WHOLE SCREEN CAN OTHERWISE CAUSE.
    /// A real environment variable wins over the file — see <c>EnvFile</c> — so
    /// a person who types a cloud address here, saves it, and watches the node
    /// keep dialling the old one has done nothing wrong and has no way to find
    /// out why. The screen says which keys are in that state.
    /// </remarks>
    public IReadOnlyList<string> Overridden { get; init; } = [];
}

/// <summary>A cloud the setup screen was asked to try.</summary>
public sealed record CloudProbe
{
    public bool Reached { get; init; }

    /// <summary>Did the cloud accept the sync key?</summary>
    public bool KeyAccepted { get; init; }

    /// <summary>Said plainly, for somebody standing at the machine.</summary>
    public string Message { get; init; } = "";

    /// <summary>
    /// The address that answered, in the form to store - https:// or http://
    /// added to a bare name. Empty when nothing answered. The screen puts it
    /// back in the box, so what is saved is what was tested.
    /// </summary>
    public string PeerUrl { get; init; } = "";
}

/// <summary>The branches an administrator may install this node as.</summary>
public sealed record BranchChoice
{
    public string Id { get; init; } = "";

    public string Code { get; init; } = "";

    public string Name { get; init; } = "";

    public bool IsActive { get; init; } = true;
}

/// <summary>What a sign-in on the setup screen found.</summary>
public sealed record BranchList
{
    public bool Reached { get; init; }

    public string Message { get; init; } = "";

    /// <summary>
    /// The address that answered, in the form to store - https:// or http://
    /// added to a bare name. Empty when nothing answered. The screen puts it
    /// back in the box, so what is saved is what was tested.
    /// </summary>
    public string PeerUrl { get; init; } = "";

    public IReadOnlyList<BranchChoice> Branches { get; init; } = [];
}

/// <summary>The form, as the page sends it.</summary>
/// <remarks>
/// <para>
/// EVERY FIELD IS A STRING, including the numbers. The page sends what was
/// typed and the node decides what it means, so "eight thousand" fails here
/// with a sentence rather than being silently read as 0 by a parser on the way
/// in — which is how a node ends up bound to a port nobody chose.
/// </para>
/// <para>
/// IT CARRIES ONLY WHAT THE SCREEN SHOWS, and that is a safety rule rather
/// than a tidiness one. An empty field MEANS "remove this setting" — that is
/// how a hospital clears its cloud address and runs a branch standalone — so a
/// field the screen never drew would arrive empty on every save and silently
/// delete a certificate path or a log directory somebody configured by hand.
/// The settings this screen does not show are kept by
/// <c>EnvFile.Save</c>, which only touches the keys it is given; a prepared
/// file loaded into section 4 can still set them.
/// </para>
/// </remarks>
public sealed record SetupForm
{
    public string BranchId { get; init; } = "";

    public string BranchCode { get; init; } = "";

    public string PeerUrl { get; init; } = "";

    /// <summary>Empty leaves whatever key is already on file.</summary>
    public string Key { get; init; } = "";

    public string DatabasePath { get; init; } = "";

    public string HttpPort { get; init; } = "";

    public string HttpBind { get; init; } = "";

    public string SyncIntervalSeconds { get; init; } = "";

    public string IdleTimeoutMinutes { get; init; } = "";

    /// <summary>"1" to generate a certificate, so the LAN bind is allowed.</summary>
    public string TlsSelfSigned { get; init; } = "";

    /// <summary>The hospital's own certificate. Empty removes it.</summary>
    public string TlsPfxPath { get; init; } = "";

    /// <summary>Empty leaves whatever password is already on file.</summary>
    public string TlsPfxPassword { get; init; } = "";

    /// <summary>A whole .env the person loaded, applied before the fields above.</summary>
    public string EnvFileText { get; init; } = "";

    /// <summary>Sign-in for listing branches. Never stored.</summary>
    public string Username { get; init; } = "";

    public string Password { get; init; } = "";
}

/// <summary>What saving did.</summary>
public sealed record SetupSaved
{
    public bool Written { get; init; }

    public string Path { get; init; } = "";

    /// <summary>Refusals the form has to show against its own fields.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    public string Message { get; init; } = "";

    /// <summary>Is the node able to start now?</summary>
    public bool Configured { get; init; }
}
