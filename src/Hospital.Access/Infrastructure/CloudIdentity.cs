using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using AlfacodeTeam.ServicePlatform.Pipelines.Actions;
using Hospital.Sync.Infrastructure;

namespace Hospital.Access.Infrastructure;

/// <summary>What the cloud answered a sign-in with.</summary>
public sealed record CloudSession
{
    public string Token { get; init; } = "";

    public string ExpiresAt { get; init; } = "";

    public string UserId { get; init; } = "";

    public string Username { get; init; } = "";

    public string FullName { get; init; } = "";

    public string? BranchId { get; init; }

    public string BranchCode { get; init; } = "";

    public IReadOnlyList<string> Roles { get; init; } = [];

    public bool MustChangePassword { get; init; }

    public IReadOnlyDictionary<string, object?> Settings { get; init; }
        = new Dictionary<string, object?>();

    public IReadOnlyDictionary<string, object?>? Branch { get; init; }

    /// <summary>
    /// What the cloud's own clock said when it answered — its <c>Date</c> header.
    /// </summary>
    /// <remarks>
    /// CARRIED ON THE SESSION BECAUSE SIGN-IN IS THE ONE CALL THAT ALWAYS
    /// HAPPENS. Every row this node writes is stamped from the local clock, and
    /// a machine set hours out produces a day of wrong clinical times that
    /// nothing reports — synchronisation uses a counter, not a time, so it works
    /// perfectly. This is the free measurement that catches it. Null when the
    /// cloud sent no Date header, which no HTTP server in practice omits but is
    /// not worth asserting.
    /// </remarks>
    public DateTimeOffset? CloudTime { get; init; }
}

/// <summary>
/// The cloud's sign-in endpoint — the gateway layer, and the only type in this
/// module that knows a network exists.
/// </summary>
/// <remarks>
/// <para>
/// GATEWAY RULES APPLY: one external system, every failure translated, nothing
/// from <c>System.Net.Http</c> escaping. The two failures it distinguishes are
/// the two a person can act on, and they must never be confused:
/// </para>
/// <para>
/// A REFUSAL (401/423) is a <see cref="SecurityException"/> carrying the cloud's
/// own sentence. The cloud deliberately answers "that username and password do
/// not match" whichever half was wrong, so that the login box cannot be used as a
/// staff directory; rewording it here would either leak that distinction or
/// replace a careful message with a worse one.
/// </para>
/// <para>
/// UNREACHABLE is a <see cref="ServiceException"/> at
/// <see cref="ActionStatus.Unavailable"/>, NOT a
/// <see cref="GatewayException"/> — and that is a deliberate choice rather than a
/// layering slip. <c>GatewayException.PublicMessage</c> is the fixed sentence "A
/// service this needs is not responding", which is exactly the message that must
/// NOT be shown here: the person at the keyboard needs to be told that signing in
/// needs the internet and that this is normal, not that an unnamed service is
/// unwell. The one message that reaches a user is worth owning.
/// </para>
/// <para>
/// HTTPS IS REFUSED, NOT WARNED ABOUT, on the same terms as the sync peer: a
/// password over plain HTTP cannot be un-sent. The single exception is an explicit
/// opt-in for a LOOPBACK address, so that development does not happen against
/// production.
/// </para>
/// </remarks>
public sealed class CloudIdentity : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly Uri _baseUri;

    public CloudIdentity(string baseUrl, bool allowInsecure = false, HttpMessageHandler? handler = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        if (!Uri.TryCreate(baseUrl.TrimEnd('/'), UriKind.Absolute, out var uri))
        {
            throw new GatewayException(
                "The cloud address is not a URL.",
                layer: "gateway.hospital.identity");
        }

        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        if (!isHttps && !(allowInsecure && uri.IsLoopback))
        {
            throw new GatewayException(
                "The cloud address must be an https:// URL. A password cannot be sent over plain HTTP.",
                layer: "gateway.hospital.identity",
                context: new Dictionary<string, object?>(2)
                {
                    ["scheme"] = uri.Scheme,
                    ["loopback"] = uri.IsLoopback,
                });
        }

        _baseUri = uri;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);

        // SHORTER THAN THE SYNC PEER'S TWO MINUTES, because somebody is standing
        // at a keyboard waiting for this. Twenty seconds is long enough for a
        // bcrypt verify over a slow link and short enough that "it is not
        // responding" arrives while the person is still looking at the screen.
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("hkm-hospital-node/1.0");
    }

    /// <summary>Verify a credential at the cloud.</summary>
    public async Task<CloudSession> SignInAsync(
        string username,
        string password,
        string clientName,
        CancellationToken cancellationToken = default)
    {
        var url = new Uri(_baseUri.AbsoluteUri.TrimEnd('/') + "/api/hms/auth/login");

        HttpResponseMessage response;

        try
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(
                    new { username, password, client_name = clientName },
                    Json),
                Encoding.UTF8,
                "application/json");

            response = await _http.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw Offline("The cloud did not answer in time.", e);
        }
        catch (HttpRequestException e)
        {
            throw Offline(e.Message, e);
        }

        using (response)
        {
            var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;

            // READ BEFORE THE STATUS CHECKS, because a 401 carries a Date header
            // too — a wrong password is still a chance to notice the clock.
            var cloudTime = response.Headers.Date;

            if (!response.IsSuccessStatusCode)
            {
                // 401 bad credential, 423 locked, 422 malformed — all of them the
                // cloud's verdict on the credential, reported in the cloud's words.
                if (status is 401 or 403 or 422 or 423)
                {
                    throw new SecurityException(
                        MessageIn(payload)
                            ?? "That username and password do not match.",
                        layer: "security.hospital.login",
                        authenticated: false);
                }

                // UNLESS THE ADDRESS IS THE PLATFORM'S. That fails every sign-in
                // with a 500 from a perfectly healthy cloud, and "check this
                // machine's connection" sends somebody to the network cable for a
                // fault that is one line in the settings file.
                var explanation = await CloudAddress
                    .ExplainAsync(_http, _baseUri, cancellationToken)
                    .ConfigureAwait(false);

                if (explanation is not null)
                {
                    throw new ServiceException(
                        "access.login.not_a_hospital",
                        "Signing in cannot work with this node's cloud address. " + explanation,
                        layer: "gateway.hospital.identity",
                        status: ActionStatus.Unavailable);
                }

                // Anything else is the cloud being unwell, which is the offline
                // case as far as the person signing in is concerned: nothing they
                // typed is wrong and there is nothing for them to correct.
                throw Offline($"The cloud answered {status}.", null);
            }

            JsonDocument document;

            try
            {
                document = JsonDocument.Parse(payload.Length == 0 ? "{}" : payload);
            }
            catch (JsonException e)
            {
                // A captive portal answers 200 with a login page. Said as a
                // configuration problem, because that is what it is.
                throw Offline(
                    "The cloud answered with something that is not JSON. Check that the address "
                    + "points at the hospital API and not at a login or proxy page.",
                    e);
            }

            using (document)
            {
                return Read(document.RootElement, cloudTime);
            }
        }
    }

    /// <summary>
    /// The cloud's own error sentence, if it sent one.
    /// </summary>
    /// <remarks>
    /// The cloud's envelope is <c>{ "error": { code, message, … } }</c>. A body
    /// that is not that shape yields null and the caller's own sentence is used —
    /// never a fragment of raw HTML, which is what a proxy would have sent.
    /// </remarks>
    private static string? MessageIn(string payload)
    {
        if (payload.Length == 0)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("error", out var error)
                || error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("message", out var message))
            {
                return null;
            }

            var text = message.GetString();

            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ServiceException Offline(string detail, Exception? inner) =>
        new(
            "access.login.offline",
            "Signing in needs an internet connection, and the cloud could not be reached. "
            + "Check this machine's connection and try again — anyone already signed in can keep working. ("
            + detail + ")",
            layer: "gateway.hospital.identity",
            status: ActionStatus.Unavailable,
            innerException: inner);

    private static CloudSession Read(JsonElement root, DateTimeOffset? cloudTime)
    {
        var user = root.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object
            ? u
            : default;

        var branch = root.TryGetProperty("branch", out var b) && b.ValueKind == JsonValueKind.Object
            ? Flatten(b)
            : null;

        var settings = root.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object
            ? Flatten(s)
            : new Dictionary<string, object?>();

        var token = Text(root, "token") ?? "";

        if (token.Length == 0)
        {
            throw new GatewayException(
                "The cloud accepted the sign-in but sent no session token.",
                layer: "gateway.hospital.identity");
        }

        return new CloudSession
        {
            Token = token,
            ExpiresAt = Text(root, "expiresAt") ?? "",

            // THE CLOUD'S OWN FIELD NAMES, which HospitalContext::toArray()
            // produces: userId, username, fullName, branchId, branchCode, roles,
            // mustChangePassword. Read defensively — a key the cloud stops
            // sending must not throw here, because sign-in is the one action
            // nobody can work around.
            UserId = Text(user, "userId") ?? "",
            Username = Text(user, "username") ?? "",
            FullName = Text(user, "fullName") ?? "",
            BranchId = Text(user, "branchId"),
            BranchCode = Text(user, "branchCode") ?? "",
            Roles = Strings(user, "roles"),
            MustChangePassword = Flag(user, "mustChangePassword"),
            Settings = settings,
            Branch = branch,
            CloudTime = cloudTime,
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

    private static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.True;

    private static IReadOnlyList<string> Strings(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty(name, out var array)
            || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var values = new List<string>();

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } text)
            {
                values.Add(text);
            }
        }

        return values;
    }

    /// <summary>A JSON object as a flat bag of scalars, nested values as raw JSON.</summary>
    private static Dictionary<string, object?> Flatten(JsonElement element)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var property in element.EnumerateObject())
        {
            values[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.TryGetInt64(out var whole)
                    ? whole
                    : property.Value.GetDouble(),
                _ => property.Value.GetRawText(),
            };
        }

        return values;
    }

    public void Dispose() => _http.Dispose();
}
