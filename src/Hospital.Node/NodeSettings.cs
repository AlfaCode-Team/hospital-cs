using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Hospital.Data;

namespace Hospital.Node;

/// <summary>
/// Everything this node reads from its environment, in one place.
/// </summary>
/// <remarks>
/// <para>
/// READ ONCE, AT START, AND REPORTED. A node is installed by somebody who will
/// not be there when it misbehaves, so the values it actually used are printed
/// at startup — the commonest fault in a deployment like this is a setting that
/// was never picked up, and it is indistinguishable from a code fault until you
/// can see what the process thinks it was told.
/// </para>
/// <para>
/// THE BRANCH ID IS NOT INVENTED HERE IF IT IS MISSING. It is the identity the
/// cloud knows this node by and it appears on every row this node writes; a
/// generated one would produce a node that works perfectly and whose data the
/// cloud attributes to a branch that does not exist. An empty one is refused
/// with the command that fixes it.
/// </para>
/// </remarks>
public sealed record NodeSettings
{
    public required string BranchId { get; init; }

    public required string BranchCode { get; init; }

    public required string DatabasePath { get; init; }

    public string PeerUrl { get; init; } = "";

    public string Key { get; init; } = "";

    public int HttpPort { get; init; } = 8787;

    /// <summary><c>loopback</c> (default), <c>lan</c>, or one IP address of this machine.</summary>
    public string HttpBind { get; init; } = "loopback";

    /// <summary>A PKCS#12 certificate to serve, with its key.</summary>
    public string? TlsPfxPath { get; init; }

    public string? TlsPfxPassword { get; init; }

    /// <summary>A PEM pair, the form an internal CA or certbot hands out.</summary>
    public string? TlsCertFile { get; init; }

    public string? TlsKeyFile { get; init; }

    /// <summary>Generate a self-signed certificate rather than refusing to serve the LAN.</summary>
    public bool TlsSelfSigned { get; init; }

    /// <summary>Extra names to put in a generated certificate — a DNS alias staff use.</summary>
    public IReadOnlyList<string> TlsHostnames { get; init; } = [];

    /// <summary>
    /// Serve the network WITHOUT encryption. One variable, named for what it does.
    /// </summary>
    /// <remarks>
    /// IT EXISTS BECAUSE A LOCKED WIRED VLAN IS A REAL DEPLOYMENT, and refusing
    /// it outright would mean somebody puts a plaintext reverse proxy in front
    /// instead and nobody can see that they did. It is reported in the banner
    /// and logged at Warning on every start.
    /// </remarks>
    public bool AllowPlaintextLan { get; init; }

    /// <summary>Was a real certificate configured, as opposed to generated?</summary>
    public bool TlsRequested =>
        (TlsPfxPath is { Length: > 0 })
        || (TlsCertFile is { Length: > 0 } && TlsKeyFile is { Length: > 0 });

    public int SyncIntervalSeconds { get; init; } = 300;

    public int BatchSize { get; init; } = 500;

    public bool AllowInsecurePeer { get; init; }

    public int IdleTimeoutMinutes { get; init; } = 15;

    public string? LogDirectory { get; init; }

    public bool PeerConfigured => PeerUrl.Length > 0 && Key.Length > 0;

    public static NodeSettings FromEnvironment()
    {
        var code = Env("HMS_BRANCH_CODE") ?? "LOCAL";

        return new NodeSettings
        {
            BranchId = Env("HMS_BRANCH_ID") ?? "",
            BranchCode = code,
            DatabasePath = Env("HMS_DB_PATH") ?? LocalStore.DefaultPath(code),
            PeerUrl = (Env("HMS_SYNC_PEER_URL") ?? "").TrimEnd('/'),
            Key = Env("HMS_SYNC_KEY") ?? "",
            HttpPort = Number("HMS_HTTP_PORT", 8787),
            HttpBind = Env("HMS_HTTP_BIND") ?? "loopback",
            TlsPfxPath = Env("HMS_TLS_PFX"),
            TlsPfxPassword = Env("HMS_TLS_PFX_PASSWORD"),
            TlsCertFile = Env("HMS_TLS_CERT_FILE"),
            TlsKeyFile = Env("HMS_TLS_KEY_FILE"),
            TlsSelfSigned = Env("HMS_TLS_SELF_SIGNED") is "1" or "true",
            TlsHostnames = List("HMS_TLS_HOSTNAMES"),
            AllowPlaintextLan = Env("HMS_HTTP_ALLOW_PLAINTEXT_LAN") is "1" or "true",
            SyncIntervalSeconds = Number("HMS_SYNC_INTERVAL_SECONDS", 300),
            BatchSize = Math.Clamp(Number("HMS_SYNC_BATCH", 500), 1, 5000),
            AllowInsecurePeer = Env("HMS_SYNC_ALLOW_INSECURE") is "1" or "true",
            IdleTimeoutMinutes = Math.Clamp(Number("HMS_IDLE_TIMEOUT_MINUTES", 15), 1, 1440),
            LogDirectory = Env("HMS_LOG_DIR"),
        };
    }

    /// <summary>What is wrong with this configuration, in words that name the fix.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();

        if (BranchId.Length == 0)
        {
            problems.Add(
                "HMS_BRANCH_ID is not set. It is the branch UUID the cloud knows this node by; "
                + "read it from Administration → Branches on the cloud.");
        }

        if (HttpPort is < 1 or > 65535)
        {
            problems.Add($"HMS_HTTP_PORT is {HttpPort}, which is not a port.");
        }

        // NOT a problem: an unconfigured peer. A node with no cloud is a node
        // that has not been paired yet, and it must still run — that is the
        // entire point of being offline-first.
        return problems;
    }

    /// <summary>
    /// The settings as a startup banner shows them.
    /// </summary>
    /// <param name="binding">
    /// The resolved bind, when there is one. Null for the report that runs
    /// BEFORE binding — <c>check</c>, and the refuse-to-start path — where the
    /// addresses are stated as configured rather than as achieved.
    /// </param>
    public IReadOnlyList<(string Label, string Value)> Describe(NodeBinding? binding = null)
    {
        var scheme = binding?.Scheme ?? "http";
        var host = binding?.DialHost ?? "127.0.0.1";

        // THE PORT THE NODE ACTUALLY GOT, NOT THE ONE THAT WAS ASKED FOR. They
        // differ when HMS_HTTP_PORT was already in use and NodeBinding moved to a
        // free one. This line read HttpPort either way, so the banner cheerfully
        // sent whoever installed the node to a port nothing was listening on —
        // which is a worse failure than the refusal it replaced, because it looks
        // like a working install. Null binding is the pre-bind report, where the
        // configured number is the only one there is.
        var port = (binding?.EndPoint.Port ?? HttpPort).ToString(CultureInfo.InvariantCulture);
        var at = $"{scheme}://{host}:{port}";

        return
    [
        ("branch", $"{BranchCode} ({(BranchId.Length == 0 ? "NO BRANCH ID" : BranchId)})"),
        ("database", DatabasePath),
        // THE ADDRESS TO OPEN, SPELLED OUT. Whoever installs this node is the
        // person who has to tell the staff where their console is, and they are
        // reading this banner. One line saying "open this in a browser" removes
        // the commonest support question a local tool like this generates.
        ("console", $"{at}/ — open this in a browser"),
        ("api", $"{at}/api/hms"),

        // WHO CAN REACH IT, IN WORDS, because "lan" in a variable and "anybody
        // on the hospital wifi" are the same fact and only one of them reads
        // like a decision somebody made.
        ("reachable", binding is null
            ? DescribeBind()
            : binding.IsLoopback
                ? "this machine only"
                : $"anything that can reach {host} on this network"),
        ("encryption", binding is null
            ? (TlsRequested ? "a certificate is configured" : DescribePlannedTls())
            : binding.IsSecure
                ? $"TLS — {binding.Source}"
                : binding.IsLoopback
                    ? "none, and none needed — loopback never leaves this machine"
                    : "NONE. Everything on this network can read every patient record served."),
        ("cloud", PeerConfigured ? PeerUrl : "not configured — this node will not sync"),

        // THE KEY IS NEVER PRINTED, only whether there is one. A startup banner
        // ends up in a log, a screenshot and a support ticket.
        ("sync key", Key.Length == 0 ? "absent" : $"present ({Key.Length} characters)"),
        ("sync every", SyncIntervalSeconds <= 0
            ? "never (timer off)"
            : $"{SyncIntervalSeconds.ToString(CultureInfo.InvariantCulture)}s"),

        // STATED EXPLICITLY, because "nobody can sign in" is the single most
        // confusing state this node can be left in, and it is reached by simply
        // not setting the cloud address. Sign-in is verified by the cloud every
        // time and there is no local fallback, so an unpaired node is one that
        // runs, serves, logs cleanly — and refuses every login.
        ("sign-in", PeerConfigured
            ? $"verified at {PeerUrl} — ALWAYS needs the internet"
            : "IMPOSSIBLE — no cloud configured, so no credential can be verified"),
        ("session idles after", $"{IdleTimeoutMinutes.ToString(CultureInfo.InvariantCulture)} minutes"),
    ];
    }

    private string DescribeBind() => HttpBind.Trim().ToLowerInvariant() switch
    {
        "" or "loopback" or "localhost" or "127.0.0.1" => "this machine only",
        "lan" or "any" or "all" or "0.0.0.0" => "every network this machine is on",
        var explicitly => explicitly,
    };

    private string DescribePlannedTls() => TlsSelfSigned
        ? "a self-signed certificate will be generated"
        : AllowPlaintextLan
            ? "NONE — plaintext was explicitly allowed"
            : "none configured";

    private static string? Env(string key)
    {
        var value = Environment.GetEnvironmentVariable(key);

        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static IReadOnlyList<string> List(string key) =>
    [
        .. (Env(key) ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    ];

    private static int Number(string key, int fallback) =>
        int.TryParse(Env(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
}
