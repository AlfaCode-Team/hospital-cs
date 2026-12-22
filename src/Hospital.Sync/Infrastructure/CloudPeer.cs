using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;

namespace Hospital.Sync.Infrastructure;

/// <summary>What the cloud answered a pull with.</summary>
public sealed record PullResponse
{
    public IReadOnlyDictionary<string, List<Dictionary<string, object?>>> Rows { get; init; }
        = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);

    public long Through { get; init; }

    public int Count { get; init; }

    public bool HasMore { get; init; }
}

/// <summary>What the cloud answered a push with.</summary>
public sealed record PushResponse
{
    public int Applied { get; init; }

    public int Inserted { get; init; }

    public int Updated { get; init; }

    public int Ignored { get; init; }

    /// <summary>
    /// Rows the cloud refused, each with the reason.
    /// </summary>
    /// <remarks>
    /// STRUCTURED, NOT SENTENCES. The cloud answers
    /// <c>{table, id, reason}</c> per refusal and this used to flatten each one
    /// to a string on the way in — which threw away the only two fields that
    /// let the refused row be found again and kept. See
    /// <see cref="Hospital.Sync.Domain.SyncRejection"/>.
    /// </remarks>
    public IReadOnlyList<Hospital.Sync.Domain.SyncRejection> Rejected { get; init; } = [];
}

/// <summary>
/// The cloud, over HTTPS — the gateway layer, and the only type here that knows
/// a network exists.
/// </summary>
/// <remarks>
/// <para>
/// GATEWAY RULES APPLY: this talks to one external system and translates every
/// one of its failures. Nothing from <c>System.Net.Http</c> escapes, because the
/// layer above turns a failure into a line on an admin screen and
/// <c>HttpRequestException</c>'s message is not that.
/// </para>
/// <para>
/// THE KEY GOES IN A HEADER, NEVER IN THE URL. A URL is logged by every proxy
/// between here and the cloud, and by the cloud's own access log.
/// </para>
/// <para>
/// HTTPS IS CHECKED HERE AND REFUSED, NOT WARNED ABOUT. Patient data over plain
/// HTTP is the one failure that cannot be undone once it has happened. The single
/// exception is an explicit opt-in for a LOOPBACK address, which exists because
/// the alternative is developers testing against production.
/// </para>
/// </remarks>
public sealed class CloudPeer : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly Uri _baseUri;
    private readonly string _key;

    public CloudPeer(string baseUrl, string key, bool allowInsecure = false, HttpMessageHandler? handler = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        if (!Uri.TryCreate(baseUrl.TrimEnd('/'), UriKind.Absolute, out var uri))
        {
            throw new GatewayException(
                "The cloud address is not a URL.",
                layer: "gateway.hospital.cloud");
        }

        var isLoopback = uri.IsLoopback;
        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

        if (!isHttps && !(allowInsecure && isLoopback))
        {
            throw new GatewayException(
                allowInsecure
                    ? "The cloud address must be https:// unless it is a loopback address."
                    : "The cloud address must be an https:// URL (SYNC-10).",
                layer: "gateway.hospital.cloud",
                context: new Dictionary<string, object?>(2)
                {
                    ["scheme"] = uri.Scheme,
                    ["loopback"] = isLoopback,
                });
        }

        _baseUri = uri;
        _key = key;

        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: true);

        // LONGER THAN A WEB REQUEST, SHORTER THAN FOREVER. A batch of five
        // hundred rows over a rural link is slow and legitimate; a socket that
        // will never answer must not hold the timer's only thread until the
        // process is restarted.
        _http.Timeout = TimeSpan.FromMinutes(2);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _http.DefaultRequestHeaders.Add("X-Branch-Key", key);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("hkm-hospital-node/1.0");
    }

    /// <summary>Hand a page of this branch's rows to the cloud.</summary>
    public async Task<PushResponse> PushAsync(
        IReadOnlyDictionary<string, List<Dictionary<string, object?>>> rows,
        CancellationToken cancellationToken = default)
    {
        using var document = await CallAsync("/api/hms/sync/push", new { rows }, cancellationToken)
            .ConfigureAwait(false);

        var root = document.RootElement;

        var rejected = new List<Hospital.Sync.Domain.SyncRejection>();

        if (root.TryGetProperty("rejected", out var refusals) && refusals.ValueKind == JsonValueKind.Array)
        {
            foreach (var refusal in refusals.EnumerateArray())
            {
                var table = refusal.TryGetProperty("table", out var t) ? t.GetString() : null;
                var id = refusal.TryGetProperty("id", out var i) ? i.GetString() : null;
                var reason = refusal.TryGetProperty("reason", out var r) ? r.GetString() : null;

                rejected.Add(new Hospital.Sync.Domain.SyncRejection
                {
                    Direction = Hospital.Sync.Domain.SyncRejection.Push,
                    Table = table,
                    RowId = id,

                    // THE ROW ITSELF IS ATTACHED BY THE CALLER, not here. This
                    // type knows what the cloud said; only SyncService still
                    // holds the batch that was sent.
                    Reason = reason ?? "",
                });
            }
        }

        return new PushResponse
        {
            Applied = Int(root, "applied"),
            Inserted = Int(root, "inserted"),
            Updated = Int(root, "updated"),
            Ignored = Int(root, "ignored"),
            Rejected = rejected,
        };
    }

    /// <summary>Ask the cloud for everything above a cursor.</summary>
    public async Task<PullResponse> PullAsync(
        long since,
        int limit,
        CancellationToken cancellationToken = default)
    {
        using var document = await CallAsync("/api/hms/sync/pull", new { since, limit }, cancellationToken)
            .ConfigureAwait(false);

        var root = document.RootElement;

        var rows = new Dictionary<string, List<Dictionary<string, object?>>>(StringComparer.Ordinal);

        if (root.TryGetProperty("rows", out var tables) && tables.ValueKind == JsonValueKind.Object)
        {
            foreach (var table in tables.EnumerateObject())
            {
                if (table.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var list = new List<Dictionary<string, object?>>();

                foreach (var row in table.Value.EnumerateArray())
                {
                    if (row.ValueKind == JsonValueKind.Object)
                    {
                        list.Add(Flatten(row));
                    }
                }

                if (list.Count > 0)
                {
                    rows[table.Name] = list;
                }
            }
        }

        return new PullResponse
        {
            Rows = rows,
            Through = root.TryGetProperty("through", out var through) && through.TryGetInt64(out var value)
                ? value
                : since,
            Count = Int(root, "count"),
            HasMore = root.TryGetProperty("hasMore", out var more)
                && more.ValueKind is JsonValueKind.True,
        };
    }

    /// <summary>
    /// One call to the cloud.
    /// </summary>
    /// <remarks>
    /// BOTH HALVES ARE POST, including the pull. That is the cloud's shape, not a
    /// preference: its route table declares <c>POST /api/hms/sync/pull</c>, and a
    /// GET would be a 404 — or worse, a 405 that reads like an auth problem.
    /// </remarks>
    private async Task<JsonDocument> CallAsync(string path, object body, CancellationToken cancellationToken)
    {
        var url = new Uri(_baseUri.AbsoluteUri.TrimEnd('/') + path);

        HttpResponseMessage response;

        try
        {
            using var content = new StringContent(
                JsonSerializer.Serialize(body, Json),
                Encoding.UTF8,
                "application/json");

            response = await _http.PostAsync(url, content, cancellationToken).ConfigureAwait(false);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            // A timeout surfaces as a cancellation that nobody requested. Said
            // plainly, because "the operation was canceled" on an admin screen
            // reads as though somebody pressed a button.
            throw new GatewayException(
                "The cloud did not answer in time.",
                layer: "gateway.hospital.cloud",
                context: new Dictionary<string, object?>(1) { ["path"] = path },
                innerException: e);
        }
        catch (HttpRequestException e)
        {
            throw new GatewayException(
                $"The cloud could not be reached: {e.Message}",
                layer: "gateway.hospital.cloud",
                context: new Dictionary<string, object?>(1) { ["path"] = path },
                innerException: e);
        }

        using (response)
        {
            var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // 401 IS NAMED SPECIFICALLY. It is the failure an operator can
                // actually fix, and the cloud's own message for it — "that key is
                // not recognised" — deliberately does not say which check failed,
                // so without this the admin screen would show a bare 401.
                //
                // THE PLATFORM'S ADDRESS IS ASKED ABOUT FIRST, because it fails
                // every status there is - a key it cannot look up, a table it does
                // not have - and none of those numbers says "wrong address".
                var detail = await CloudAddress.ExplainAsync(_http, _baseUri, cancellationToken).ConfigureAwait(false)
                    ?? ((int)response.StatusCode == 401
                        ? "The cloud rejected this branch's sync key. Issue a new one from "
                            + "Administration → Branches and set HMS_SYNC_KEY."
                        : $"The cloud answered {(int)response.StatusCode}.");

                throw new GatewayException(
                    detail,
                    layer: "gateway.hospital.cloud",
                    context: new Dictionary<string, object?>(3)
                    {
                        ["path"] = path,
                        ["status"] = (int)response.StatusCode,
                        ["body"] = payload.Length > 500 ? payload[..500] : payload,
                    });
            }

            try
            {
                return JsonDocument.Parse(payload.Length == 0 ? "{}" : payload);
            }
            catch (JsonException e)
            {
                // A captive portal or a misrouted vhost answers 200 with HTML.
                // That is a configuration problem and must read like one.
                throw new GatewayException(
                    "The cloud answered with something that is not JSON. Check that the address "
                    + "points at the hospital API and not at a login or proxy page.",
                    layer: "gateway.hospital.cloud",
                    context: new Dictionary<string, object?>(1) { ["path"] = path },
                    innerException: e);
            }
        }
    }

    /// <summary>
    /// A JSON row as the values SQLite stores.
    /// </summary>
    /// <remarks>
    /// EVERY COLUMN IN THIS SCHEMA IS TEXT, INTEGER OR REAL, so the mapping is
    /// total and there is nothing to guess. A nested object or array would be a
    /// column this node cannot store at all; it is carried as its raw JSON text
    /// rather than dropped, so a schema that grows a JSON column keeps working
    /// without a change here.
    /// </remarks>
    private static Dictionary<string, object?> Flatten(JsonElement row)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var property in row.EnumerateObject())
        {
            values[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => 1L,
                JsonValueKind.False => 0L,
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.TryGetInt64(out var whole)
                    ? whole
                    : property.Value.GetDouble(),
                _ => property.Value.GetRawText(),
            };
        }

        return values;
    }

    private static int Int(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;

    public void Dispose() => _http.Dispose();
}
