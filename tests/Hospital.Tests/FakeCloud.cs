using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Hospital.Tests;

/// <summary>
/// A cloud, as an <see cref="HttpMessageHandler"/>.
/// </summary>
/// <remarks>
/// <para>
/// A HANDLER RATHER THAN A LISTENING SERVER, so there is no port to collide with
/// and no socket to time out. It is also the only way to assert on what the node
/// SENT, which is half of what an exchange is.
/// </para>
/// <para>
/// It answers only the three paths the node dials, and 404s anything else — so a
/// node that started calling a fourth endpoint fails the test rather than
/// silently getting an empty answer.
/// </para>
/// </remarks>
public sealed class FakeCloud : HttpMessageHandler
{
    private readonly List<Dictionary<string, List<Dictionary<string, JsonElement>>>> _pushed = [];
    private readonly Queue<string> _pullAnswers = new();

    /// <summary>Every push body the node sent, in order.</summary>
    public IReadOnlyList<Dictionary<string, List<Dictionary<string, JsonElement>>>> Pushed => _pushed;

    /// <summary>The branch key on the last request. Null if the node sent none.</summary>
    public string? SeenKey { get; private set; }

    /// <summary>The cursors the node asked to pull from, in order.</summary>
    public List<long> PullCursors { get; } = [];

    public int PushCalls { get; private set; }

    /// <summary>How many times the node asked the cloud to verify a credential.</summary>
    public int LoginCalls { get; private set; }

    /// <summary>The username on the last sign-in attempt.</summary>
    public string? SeenUsername { get; private set; }

    /// <summary>
    /// The password on the last sign-in attempt.
    /// </summary>
    /// <remarks>
    /// Recorded so a test can assert the node ACTUALLY ASKED THE CLOUD rather
    /// than having checked something locally and returned the right answer by
    /// luck. That is the one claim here worth proving directly.
    /// </remarks>
    public string? SeenPassword { get; private set; }

    /// <summary>
    /// What a sign-in is answered with. Null means the cloud accepts anybody.
    /// </summary>
    /// <remarks>
    /// Set it to a refusal to test the paths that matter most: a wrong password
    /// must be distinguishable from a cloud that is not there.
    /// </remarks>
    public (HttpStatusCode Status, string Body)? LoginAnswer { get; set; }

    /// <summary>The session token this fake mints — 64 lower-case hex, like the real one.</summary>
    public string Token { get; set; } = new string('a', 64);

    /// <summary>Throw a transport failure instead of answering, for the offline paths.</summary>
    public bool Unreachable { get; set; }

    /// <summary>What the next pull is answered with. Queued, so a drain can be tested.</summary>
    public FakeCloud AnswerPullWith(string json)
    {
        _pullAnswers.Enqueue(json);

        return this;
    }

    /// <summary>
    /// Every SYNC request fails with this status, for the error paths.
    /// </summary>
    /// <remarks>
    /// THE SYNC LEGS ONLY, NOT THE SIGN-IN — which is the whole reason this is
    /// separate from <see cref="LoginAnswer"/>. "The cloud verifies the credential
    /// and then replication fails" is a real state and the one a first sign-in
    /// has to refuse; a flag that failed both legs could not express it.
    /// </remarks>
    public HttpStatusCode? FailWith { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        SeenKey = request.Headers.TryGetValues("X-Branch-Key", out var keys)
            ? string.Join(",", keys)
            : null;

        if (Unreachable)
        {
            // WHAT A DOWN LINK ACTUALLY LOOKS LIKE from HttpClient: not a status
            // code, an exception. Faking it with a 503 would exercise a different
            // branch from the one a disconnected hospital takes.
            throw new HttpRequestException("No such host is known.");
        }

        var body = request.Content is null
            ? "{}"
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var path = request.RequestUri?.AbsolutePath ?? "";

        if (path == "/api/hms/auth/login")
        {
            LoginCalls++;

            using var credential = JsonDocument.Parse(body);

            SeenUsername = credential.RootElement.TryGetProperty("username", out var u) ? u.GetString() : null;
            SeenPassword = credential.RootElement.TryGetProperty("password", out var p) ? p.GetString() : null;

            if (LoginAnswer is { } answer)
            {
                return Json(answer.Status, answer.Body);
            }

            return Json(
                HttpStatusCode.OK,
                "{"
                + "\"token\":\"" + Token + "\","
                + "\"expiresAt\":\"2026-01-02 03:19:05\","
                + "\"user\":{"
                + "\"userId\":\"user-1\","
                + "\"username\":\"" + SeenUsername + "\","
                + "\"fullName\":\"Grace Nankya\","
                + "\"branchId\":\"branch-1\","
                + "\"branchCode\":\"RS\","
                + "\"roles\":[\"nurse\",\"receptionist\"],"
                + "\"mustChangePassword\":false"
                + "},"
                + "\"settings\":{\"idleTimeoutMinutes\":15,\"currency\":\"UGX\"},"
                + "\"branch\":{\"id\":\"branch-1\",\"code\":\"RS\",\"name\":\"Riverside\"}"
                + "}");
        }

        if (FailWith is { } status)
        {
            return Json(status, """{"error":{"code":"nope","message":"refused"}}""");
        }

        if (path == "/api/hms/sync/push")
        {
            PushCalls++;

            using var document = JsonDocument.Parse(body);
            var page = new Dictionary<string, List<Dictionary<string, JsonElement>>>(StringComparer.Ordinal);
            var applied = 0;

            if (document.RootElement.TryGetProperty("rows", out var tables))
            {
                foreach (var table in tables.EnumerateObject())
                {
                    var rows = new List<Dictionary<string, JsonElement>>();

                    foreach (var row in table.Value.EnumerateArray())
                    {
                        var copy = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

                        foreach (var field in row.EnumerateObject())
                        {
                            copy[field.Name] = field.Value.Clone();
                        }

                        rows.Add(copy);
                        applied++;
                    }

                    page[table.Name] = rows;
                }
            }

            _pushed.Add(page);

            return Json(
                HttpStatusCode.OK,
                $$"""{"applied":{{applied}},"inserted":{{applied}},"updated":0,"ignored":0,"rejected":[]}""");
        }

        if (path == "/api/hms/sync/pull")
        {
            using var document = JsonDocument.Parse(body);

            PullCursors.Add(
                document.RootElement.TryGetProperty("since", out var since) && since.TryGetInt64(out var value)
                    ? value
                    : -1);

            return Json(
                HttpStatusCode.OK,
                _pullAnswers.Count > 0
                    ? _pullAnswers.Dequeue()
                    : """{"rows":{},"through":0,"count":0,"hasMore":false}""");
        }

        return Json(
            HttpStatusCode.NotFound,
            $$$"""{"error":{"code":"no_route","message":"{{{path}}}"}}""");
    }

    /// <summary>
    /// A handler that forwards to this fake WITHOUT owning it.
    /// </summary>
    /// <remarks>
    /// Both gateways here build a fresh <c>HttpClient</c> per call and dispose the
    /// handler with it — correct for a node that moves between networks, fatal for
    /// a fake the test still needs to assert on afterwards. So a factory hands out
    /// one of these per call and the fake survives all of them, which is also what
    /// the real socket pool does.
    /// </remarks>
    public DelegatingHandler Keeping() => new Passthrough(this);

    private sealed class Passthrough(FakeCloud inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing)
        {
            // Deliberately does NOT dispose the inner handler.
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
}
