using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AlfacodeTeam.ServicePlatform.Ports;
using Hkm.Plugin.Tls;
using Hkm.Plugin.Tls.Api.Contracts;
using Hkm.Plugin.Transport.Api.Contracts;

namespace Hospital.Node;

/// <summary>
/// Where this node listens, and under what protection.
/// </summary>
/// <remarks>
/// <para>
/// THE DEFAULT IS LOOPBACK AND STAYS LOOPBACK. One machine in the records office
/// with a browser on it is the installation this node was built for, and on that
/// machine plaintext on 127.0.0.1 never leaves the kernel. Everything here exists
/// for the OTHER installation — triage on a tablet, the doctor's room on a
/// desktop, one node on the wire between them — which the old system supported
/// and this one could not reach at all.
/// </para>
/// <para>
/// OFF LOOPBACK, TLS IS NOT OPTIONAL. A hospital's wifi is shared with whoever
/// is in the waiting room, and the traffic is a session token followed by named
/// patients with their diagnoses. There IS an escape hatch, because a locked
/// wired VLAN is a real deployment — but it is one variable, it is named for
/// what it does, and it is shouted at every startup. A node that quietly served
/// clear-text patient records on request would be the worse default by far.
/// </para>
/// <para>
/// THE GENERATED CERTIFICATE IS NOT A SUBSTITUTE FOR A REAL ONE. It is
/// self-signed, so every browser shows a warning the first time and staff are
/// taught to click through warnings — which is the habit that makes the next
/// real warning harmless-looking. It is here so that "we need HTTPS" is never
/// the reason a branch stays on one machine; a hospital with its own internal CA
/// should point <c>HMS_TLS_PFX</c> at a certificate from it.
/// </para>
/// </remarks>
public sealed record NodeBinding
{
    /// <summary>The address to listen on.</summary>
    public required IPEndPoint EndPoint { get; init; }

    /// <summary>Null when this node serves plaintext.</summary>
    public TlsOptions? Tls { get; init; }

    /// <summary>Everything the certificate is valid for — empty when there is none.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>Where the certificate came from, for the banner.</summary>
    public string Source { get; init; } = "";

    public bool IsLoopback => IPAddress.IsLoopback(EndPoint.Address);

    public bool IsSecure => Tls is not null;

    public string Scheme => IsSecure ? "https" : "http";

    /// <summary>
    /// The host part of the URL to open, which is NOT always the bind address.
    /// </summary>
    /// <remarks>
    /// <c>0.0.0.0</c> is not an address anything connects to. When the bind is
    /// "everything", the banner has to name an address that actually works, and
    /// the first LAN address is the one a tablet on the same wifi will reach.
    /// </remarks>
    public string DialHost =>
        EndPoint.Address.Equals(IPAddress.Any) || EndPoint.Address.Equals(IPAddress.IPv6Any)
            ? LanAddresses().FirstOrDefault()?.ToString() ?? "127.0.0.1"
            : EndPoint.Address.ToString();

    public string Url =>
        $"{Scheme}://{DialHost}:{EndPoint.Port.ToString(CultureInfo.InvariantCulture)}/";

    /// <summary>
    /// Declare this binding on a transport.
    /// </summary>
    /// <remarks>
    /// IT CLEARS THE LIST FIRST, AND THAT IS THE WHOLE REASON THIS METHOD EXISTS.
    /// <c>TransportOptions</c> ships with <c>127.0.0.1:8080</c> already in
    /// <c>EndPoints</c>, and <c>Listen()</c> is documented as adding "in addition
    /// to any already declared" — so the obvious <c>new TransportOptions().Listen(…)</c>
    /// binds the port asked for AND a second, unasked-for, unencrypted listener on
    /// 8080. Measured: two <c>listener.bound</c> lines, one of them 8080.
    /// </remarks>
    public TransportOptions Apply(TransportOptions transport)
    {
        ArgumentNullException.ThrowIfNull(transport);

        if (EndPoint.Address.Equals(IPAddress.Any) || EndPoint.Address.Equals(IPAddress.IPv6Any))
        {
            // ListenAnyIp binds IPv6Any in dual-stack mode, so ONE socket serves
            // both families. Binding IPv4Any as well fails on Linux with
            // "address already in use" — the dual-stack socket owns the port.
            return transport.ListenAnyIp(EndPoint.Port);
        }

        if (IPAddress.IsLoopback(EndPoint.Address))
        {
            return transport.ListenLocalhost(EndPoint.Port);
        }

        transport.EndPoints.Clear();

        return transport.Listen(EndPoint);
    }

    /// <summary>
    /// The configured port, or one the operating system picks when it is taken.
    /// </summary>
    /// <remarks>
    /// <para>
    /// WHY NOT SIMPLY FAIL. A clinic PC is a shared machine. Something else on it
    /// listening on 8787 used to stop this node starting at all, with
    /// "Address already in use" and a stack trace — and because the Windows
    /// installer waits for the service to come up, that one busy port tore down the
    /// whole installation. A node that moves to another port and says so is useful;
    /// a node that refuses to exist is not.
    /// </para>
    /// <para>
    /// PORT 0 ASKS THE OPERATING SYSTEM, which is the only way to get a port that
    /// is genuinely free. Scanning upward from the configured number looks tidier
    /// and is worse: every candidate has to be probed, the probe is the same race
    /// as this one, and on a machine where 8787 is taken because another copy of
    /// this node is already running, 8788 is usually taken by the same thing.
    /// </para>
    /// <para>
    /// THERE IS A RACE AND IT IS THE SMALL ONE. The probe socket is closed before
    /// the real server binds, so another process could take the port in between.
    /// That window is microseconds and the failure is the same "address in use"
    /// this replaces; the alternative — handing the live socket to the transport —
    /// would mean the transport taking an already-bound socket, which it has no
    /// API for.
    /// </para>
    /// <para>
    /// THE CHOSEN PORT IS NOT WRITTEN ANYWHERE. It is in the startup banner, the
    /// log line below, and <c>Hospital.Node.exe status</c> — but a Start Menu
    /// shortcut created by the installer still points at the configured port, so a
    /// node that has moved is reached by reading the banner. Pinning the moved port
    /// into a file would make the next start inherit a port nobody chose.
    /// </para>
    /// </remarks>
    /// <summary>
    /// This binding, or the same one on a free port when its own is taken.
    /// </summary>
    /// <remarks>
    /// SEPARATE FROM <see cref="Resolve"/> ON PURPOSE. Resolve answers "is this
    /// configuration coherent", which is a question about the settings and must
    /// give the same answer on every machine — a test asserting the default port is
    /// 8787 is a test of the configuration, and it broke the moment probing moved
    /// in there, because the answer then depended on what else happened to be
    /// listening. This answers "can it be served right now", which is a question
    /// about this machine at this moment. It is applied on the <c>run</c> path only:
    /// <c>install</c>, <c>status</c> and <c>check</c> must not move anything.
    /// </remarks>
    public NodeBinding OnAFreePort(ILoggerPort? logger = null)
    {
        var port = UsablePort(EndPoint.Address, EndPoint.Port, logger);

        return port == EndPoint.Port
            ? this
            : this with { EndPoint = new IPEndPoint(EndPoint.Address, port) };
    }

    private static int UsablePort(IPAddress address, int wanted, ILoggerPort? logger)
    {
        if (CanBind(address, wanted))
        {
            return wanted;
        }

        if (!CanBind(address, 0, out var chosen) || chosen <= 0)
        {
            // EVERY PORT REFUSED, which is not a port problem — no permission to
            // bind at all, or no usable stack. Returning the configured port hands
            // the real error to the transport, whose message names the address.
            logger?.Log(
                LogLevel.Warning,
                "hospital.port_probe_failed",
                new Dictionary<string, object?>(1) { ["port"] = wanted });

            return wanted;
        }

        logger?.Log(
            LogLevel.Warning,
            "hospital.port_moved",
            new Dictionary<string, object?>(3)
            {
                ["configured"] = wanted,
                ["using"] = chosen,
                ["reason"] = "HMS_HTTP_PORT is already in use on this machine.",
            });

        return chosen;
    }

    /// <summary>Can this address and port be bound right now?</summary>
    private static bool CanBind(IPAddress address, int port) => CanBind(address, port, out _);

    /// <summary>
    /// Can this address and port be bound, and what port was actually taken?
    /// </summary>
    /// <remarks>
    /// <c>ExclusiveAddressUse</c> IS SET SO THE ANSWER IS NOT A LIE. Without it
    /// Windows lets two sockets share a port in cases where the second one then
    /// receives nothing, so the probe would report a free port and the node would
    /// start deaf. It is the default on Unix and explicit here for both.
    /// </remarks>
    private static bool CanBind(IPAddress address, int port, out int bound)
    {
        bound = 0;

        try
        {
            using var probe = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                ExclusiveAddressUse = true,
            };

            probe.Bind(new IPEndPoint(address, port));

            bound = probe.LocalEndPoint is IPEndPoint local ? local.Port : port;

            return true;
        }
        catch (SocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Work out the binding, or say what is wrong with it.
    /// </summary>
    /// <remarks>
    /// IT RETURNS THE PROBLEM RATHER THAN THROWING. A misconfigured bind belongs
    /// in the same refuse-to-start report as a missing branch id — printed with
    /// the others, with the variable that fixes it — not as a stack trace from
    /// somewhere inside composition.
    /// </remarks>
    public static (NodeBinding? Binding, string? Problem) Resolve(NodeSettings settings, ILoggerPort? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var (address, problem) = Address(settings.HttpBind);

        if (problem is not null)
        {
            return (null, problem);
        }

        var endPoint = new IPEndPoint(address!, settings.HttpPort);
        var loopback = IPAddress.IsLoopback(address!);

        // LOOPBACK WITH NO CERTIFICATE ASKED FOR IS THE UNCHANGED PATH. Not
        // "TLS unless you opt out" — a self-signed certificate on the one
        // machine that could never be eavesdropped buys a browser warning and
        // nothing else.
        if (loopback && !settings.TlsRequested)
        {
            return (new NodeBinding { EndPoint = endPoint }, null);
        }

        if (!loopback && !settings.TlsRequested && !settings.TlsSelfSigned)
        {
            if (!settings.AllowPlaintextLan)
            {
                return (null,
                    $"HMS_HTTP_BIND is \"{settings.HttpBind}\", so this node would be reachable from the "
                    + "network with no encryption — a session token and named patients in clear text on "
                    + "the hospital's wifi. Either set HMS_TLS_SELF_SIGNED=1 (a certificate is generated "
                    + "and every browser shows a warning the first time), or point HMS_TLS_PFX at a real "
                    + "certificate. If the network genuinely is private and you accept the risk, set "
                    + "HMS_HTTP_ALLOW_PLAINTEXT_LAN=1.");
            }

            return (new NodeBinding { EndPoint = endPoint, Source = "none — plaintext on the network" }, null);
        }

        X509Certificate2 certificate;
        string source;
        IReadOnlyList<string> names;

        try
        {
            if (settings.TlsPfxPath is { Length: > 0 } pfx)
            {
                certificate = Certificates.FromPfxFile(pfx, settings.TlsPfxPassword);
                source = pfx;
                names = SubjectNames(certificate);
            }
            else if (settings.TlsCertFile is { Length: > 0 } cert && settings.TlsKeyFile is { Length: > 0 } key)
            {
                certificate = Certificates.FromPemFiles(cert, key);
                source = cert;
                names = SubjectNames(certificate);
            }
            else
            {
                names = GeneratedNames(settings, address!);
                var path = GeneratedPath(settings, names);

                // WHY THE NAMES ARE IN THE FILE NAME. EnsureDevelopmentCertificate
                // reuses an existing file while it is still in date and does NOT
                // check what it is valid for — so on DHCP, where this machine's
                // address changes, it would keep serving a certificate for an
                // address nothing can reach any more, and the browser error
                // ("wrong host") looks nothing like the cause. A new name set is
                // a new file.
                certificate = Certificates.EnsureDevelopmentCertificate(path, [.. names]);
                source = path + " (generated, self-signed)";
            }
        }
        catch (Exception exception) when (exception is CryptographicException or IOException
            or UnauthorizedAccessException or ArgumentException)
        {
            return (null,
                "The TLS certificate could not be loaded: " + exception.Message
                + " — check HMS_TLS_PFX / HMS_TLS_CERT_FILE and their permissions.");
        }

        if (!certificate.HasPrivateKey)
        {
            certificate.Dispose();

            return (null,
                "That certificate has no private key in it, so it cannot terminate TLS. A .pfx exported "
                + "without its key, or a public certificate on its own, both look like this.");
        }

        var options = new TlsOptions
        {
            Certificate = certificate,

            // PLAINTEXT ON THE TLS PORT IS REFUSED. The alternative — sniff the
            // first byte and serve either — means a client that forgot the "s"
            // gets served, so nobody ever finds out they are in clear text.
            AllowPlaintext = false,
        };

        options.Validate();

        logger?.Log(
            LogLevel.Notice,
            "hospital.tls_ready",
            new Dictionary<string, object?>(3)
            {
                ["source"] = source,
                ["names"] = string.Join(", ", names),
                ["expires"] = certificate.NotAfter.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            });

        return (new NodeBinding
        {
            EndPoint = endPoint,
            Tls = options,
            Names = names,
            Source = source,
        }, null);
    }

    /// <summary>What <c>HMS_HTTP_BIND</c> means.</summary>
    private static (IPAddress? Address, string? Problem) Address(string bind)
    {
        var text = (bind ?? "").Trim().ToLowerInvariant();

        return text switch
        {
            "" or "loopback" or "localhost" or "127.0.0.1" => (IPAddress.Loopback, null),

            // EVERY INTERFACE, which is what a tablet on the wifi needs and is
            // also how this node ends up on a guest network. Named plainly so
            // that whoever typed it knows which of those they chose.
            "lan" or "any" or "all" or "0.0.0.0" => (IPAddress.Any, null),

            _ => IPAddress.TryParse(text, out var parsed)
                ? (parsed, null)
                : (null,
                    $"HMS_HTTP_BIND is \"{bind}\", which is neither \"loopback\", \"lan\", nor an IP "
                    + "address of this machine."),
        };
    }

    /// <summary>
    /// The names a generated certificate must cover.
    /// </summary>
    /// <remarks>
    /// THE IP ADDRESSES MATTER MORE THAN THE HOSTNAME HERE. A tablet on hospital
    /// wifi has no DNS entry for this machine; whoever sets it up types the
    /// address. A certificate valid only for the hostname fails on the one URL
    /// anybody will actually use.
    /// </remarks>
    private static IReadOnlyList<string> GeneratedNames(NodeSettings settings, IPAddress address)
    {
        var names = new List<string> { "localhost" };

        var host = SafeHostName();

        if (host is not null)
        {
            names.Add(host);

            // The .local form a Mac or an Avahi machine answers to, which is
            // what a browser on the same network will be given.
            if (!host.Contains('.', StringComparison.Ordinal))
            {
                names.Add(host + ".local");
            }
        }

        foreach (var extra in settings.TlsHostnames)
        {
            names.Add(extra);
        }

        names.Add("127.0.0.1");

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            foreach (var local in LanAddresses())
            {
                names.Add(local.ToString());
            }
        }
        else if (!IPAddress.IsLoopback(address))
        {
            names.Add(address.ToString());
        }

        // ORDER IS NOT PRESERVED BY THE DEDUPLICATION BY ACCIDENT: the first name
        // becomes the certificate's CN, and "localhost" is the one name every
        // client agrees on.
        return [.. names
            .Select(name => name.Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Where a generated certificate is kept — beside the database, never served.</summary>
    private static string GeneratedPath(NodeSettings settings, IReadOnlyList<string> names)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(settings.DatabasePath));

        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }

        var digest = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", names))))[..8];

        return Path.Combine(directory, $"node-tls-{digest}.pfx");
    }

    /// <summary>This machine's own non-loopback IPv4 addresses, best first.</summary>
    /// <remarks>
    /// IPv4 ONLY, AND ON PURPOSE. The address goes on a sticky note or into a
    /// tablet's address bar; a link-local IPv6 address with a scope id is not
    /// something anybody types correctly, and every network this node runs on
    /// has v4.
    /// </remarks>
    public static IReadOnlyList<IPAddress> LanAddresses()
    {
        var found = new List<IPAddress>();

        try
        {
            foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up
                    || card.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (var entry in card.GetIPProperties().UnicastAddresses)
                {
                    if (entry.Address.AddressFamily != AddressFamily.InterNetwork
                        || IPAddress.IsLoopback(entry.Address))
                    {
                        continue;
                    }

                    // 169.254.x.x is what an interface holds when DHCP failed. It
                    // reaches nothing, and offering it as "the address to open"
                    // sends somebody to a URL that cannot work.
                    if (entry.Address.GetAddressBytes() is [169, 254, _, _])
                    {
                        continue;
                    }

                    found.Add(entry.Address);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // A container with no readable interface table. The caller falls back
            // to loopback rather than failing the start.
        }

        return found;
    }

    private static string? SafeHostName()
    {
        try
        {
            var name = Dns.GetHostName();

            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>The names a loaded certificate is actually valid for, for the banner.</summary>
    private static IReadOnlyList<string> SubjectNames(X509Certificate2 certificate)
    {
        var names = new List<string>();

        foreach (var extension in certificate.Extensions)
        {
            if (extension is X509SubjectAlternativeNameExtension alternative)
            {
                names.AddRange(alternative.EnumerateDnsNames());
                names.AddRange(alternative.EnumerateIPAddresses().Select(address => address.ToString()));
            }
        }

        if (names.Count == 0)
        {
            // An old certificate with the name only in the subject. Reported as
            // it is written rather than parsed into pieces.
            names.Add(certificate.Subject);
        }

        return names;
    }
}
