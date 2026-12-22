using System.Text.Json;

namespace Hospital.Sync.Infrastructure;

/// <summary>
/// Says whether a cloud address is a HOSPITAL's address or the platform's own.
/// </summary>
/// <remarks>
/// <para>
/// THE CLOUD SERVES EACH HOSPITAL ON ITS OWN HOSTNAME. <c>redsea.hkm-hsm.com</c>
/// is Red Sea's database; <c>hkm-hsm.com</c> itself is the platform that lists
/// the hospitals, and has no hospital's users, patients or branches behind it.
/// A node pointed at the platform reaches a healthy server that fails every
/// request it makes — measured, a sign-in there is a 500 "Failed to read a user
/// for sign-in" — which reads as the cloud being down when nothing is wrong but
/// the address. Until December 2026 this node's own defaults pointed there.
/// </para>
/// <para>
/// <c>GET /ping</c> IS THE CLOUD'S OWN ANSWER TO THE QUESTION. It is the one
/// route every host serves, it touches no database, and it reports the hospital
/// the host resolved to: <c>"tenant": "01a2…"</c> on a hospital's address,
/// <c>"tenant": null</c> on the platform's. So it is asked only after something
/// has already failed, to explain the failure — never as a gate in front of a
/// request that would have worked.
/// </para>
/// </remarks>
public static class CloudAddress
{
    /// <summary>
    /// The explanation to show when <paramref name="root"/> is the platform's
    /// address; null when it is a hospital's, or when that cannot be told.
    /// </summary>
    public static async Task<string?> ExplainAsync(
        HttpClient http,
        Uri root,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(root);

        // A SHORT LEASH OF ITS OWN. This runs after a failure that somebody is
        // already waiting on; it must not double their wait.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));

        try
        {
            using var response = await http
                .GetAsync(new Uri(root.AbsoluteUri.TrimEnd('/') + "/ping"), timeout.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var payload = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

            using var document = JsonDocument.Parse(payload.Length == 0 ? "{}" : payload);

            // ONLY AN EXPLICIT null COUNTS. A ping with no tenant field at all
            // is some other project on the same server - not this cloud's
            // platform host, and not something this message would describe.
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("tenant", out var tenant)
                && tenant.ValueKind == JsonValueKind.Null
                    ? PlatformMessage(root)
                    : null;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or JsonException
            || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>What to tell somebody whose cloud address is the platform's.</summary>
    public static string PlatformMessage(Uri root)
    {
        ArgumentNullException.ThrowIfNull(root);

        return $"{root.Host} is the hospital platform's own address, not a hospital's, so there are "
            + "no users or records behind it. Set the cloud address to your hospital's own address - "
            + $"the one its staff open in a browser, such as {Example(root)}.";
    }

    /// <summary>
    /// <c>https://&lt;hospital&gt;.hkm-hsm.com</c> for <c>hkm-hsm.com</c>, and the same
    /// for <c>admin.hkm-hsm.com</c> or <c>app.hkm-hsm.com</c>: a hospital sits
    /// beside those, not under them.
    /// </summary>
    private static string Example(Uri root)
    {
        if (root.HostNameType != UriHostNameType.Dns)
        {
            return $"{root.Scheme}://<hospital>.<platform domain>";
        }

        var labels = root.Host.Split('.');
        var domain = labels.Length > 2 ? string.Join('.', labels[1..]) : root.Host;
        var port = root.IsDefaultPort ? "" : $":{root.Port}";

        return $"{root.Scheme}://<hospital>.{domain}{port}";
    }
}
