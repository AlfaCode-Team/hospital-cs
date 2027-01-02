using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Data;
using Hospital.Sync.Infrastructure;
using NodeCustomActions;

namespace Hospital.Node.Setup;

/// <summary>
/// The first-open screen: tell this machine which hospital branch it is.
/// </summary>
/// <remarks>
/// <para>
/// THE PROBLEM THIS SOLVES IS AN INSTALLER WITH NO TEXT EDITOR. Until now a
/// node that had never been configured printed its faults to a console window
/// and told the person to open a <c>.env</c> file — which assumes a console
/// window they can read, a text editor, and knowing that a file beginning with
/// a dot exists. On a Windows clinic PC where the node was installed from an
/// MSI and started as a service, none of the three is true, and the symptom is
/// a machine that appears to have installed correctly and does nothing.
/// </para>
/// <para>
/// SO AN UNCONFIGURED NODE SERVES A FORM INSTEAD OF REFUSING TO START. The
/// address is the one it would have served the console on, so the instruction
/// is unchanged — open http://127.0.0.1:8787 — and what appears there is a
/// setup screen rather than a sign-in.
/// </para>
/// <para>
/// NO DATABASE IS OPENED AND NO MODULE IS LOADED. Setup runs before the node
/// has an identity, so opening the branch database would create one stamped
/// with a branch id nobody has chosen yet — and every row written into it would
/// then be attributed to a branch that does not exist. That is the exact fault
/// the old refusal-to-start existed to prevent, and it is still prevented.
/// </para>
/// <para>
/// THE ONLY THING IT WRITES IS THE SETTINGS FILE.
/// </para>
/// </remarks>
public sealed class SetupService
{
    /// <summary>Keys the screen may set, and the order a written file lists them in.</summary>
    /// <remarks>
    /// AN ALLOW-LIST AND NOT A PASS-THROUGH. The form posts names that become
    /// environment variables of the process that starts next; accepting
    /// whatever arrived would let a page set <c>PATH</c>.
    /// </remarks>
    private static readonly string[] Writable =
    [
        "HMS_BRANCH_ID",
        "HMS_BRANCH_CODE",
        "HMS_SYNC_PEER_URL",
        "HMS_SYNC_KEY",
        "HMS_DB_PATH",
        "HMS_HTTP_PORT",
        "HMS_HTTP_BIND",
        "HMS_SYNC_INTERVAL_SECONDS",
        "HMS_IDLE_TIMEOUT_MINUTES",
        "HMS_TLS_PFX",
        "HMS_TLS_PFX_PASSWORD",
        "HMS_TLS_SELF_SIGNED",
        "HMS_TLS_HOSTNAMES",
        "HMS_HTTP_ALLOW_PLAINTEXT_LAN",
        "HMS_LOG_DIR",
    ];

    /// <summary>Keys whose value never travels back to the page.</summary>
    private static readonly string[] Secrets = ["HMS_SYNC_KEY", "HMS_TLS_PFX_PASSWORD"];

    private readonly string _settingsFile;
    private readonly IReadOnlyList<string> _overridden;
    private readonly Func<IReadOnlyList<string>>? _problems;
    private readonly Func<HttpMessageHandler>? _handler;

    /// <param name="settingsFile">The file this screen reads and writes.</param>
    /// <param name="overridden">Keys the real environment already holds, which the file cannot change.</param>
    /// <param name="problems">
    /// WHAT STOPS THE NODE, ASKED FOR RATHER THAN RECOMPUTED.
    /// <para>
    /// <see cref="NodeSettings.Problems"/> answers only half the question: a
    /// certificate that cannot be loaded, or a LAN bind with no encryption,
    /// comes from <c>NodeBinding.Resolve</c> and is a refusal to start just the
    /// same. A screen that listed only the first half would tell somebody
    /// nothing is wrong on a node that had just refused to start in front of
    /// them — measured, with a <c>HMS_TLS_PFX</c> pointing at a file that was
    /// not there.
    /// </para>
    /// <para>
    /// The start path already computes the whole list, so it passes it in as a
    /// delegate rather than having this class assemble a second opinion.
    /// Resolving a bind can GENERATE a self-signed certificate, which is not
    /// something a read of this screen should do on its own initiative.
    /// </para>
    /// </param>
    /// <param name="handler">For tests: a stand-in for the network.</param>
    public SetupService(
        string settingsFile,
        IReadOnlyList<string>? overridden = null,
        Func<IReadOnlyList<string>>? problems = null,
        Func<HttpMessageHandler>? handler = null)
    {
        _settingsFile = settingsFile;
        _overridden = overridden ?? [];
        _problems = problems;
        _handler = handler;
    }

    /// <summary>Everything that would stop this node starting, right now.</summary>
    private IReadOnlyList<string> Problems() =>
        _problems is null ? NodeSettings.FromEnvironment().Problems() : _problems();

    /// <summary>What the node makes of its settings right now.</summary>
    public SetupState State()
    {
        var settings = NodeSettings.FromEnvironment();
        var problems = Problems();

        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var key in Writable)
        {
            if (Array.IndexOf(Secrets, key) >= 0)
            {
                continue;
            }

            var value = Environment.GetEnvironmentVariable(key);

            if (!string.IsNullOrWhiteSpace(value))
            {
                values[key] = value.Trim();
            }
        }

        // A DEFAULT THE PERSON CAN SEE AND CHANGE, rather than one that
        // silently applies. The database path is the setting most likely to be
        // wrong on a machine with a second disk, and it is the one nobody
        // thinks to look for because the node works without it.
        values.TryAdd("HMS_DB_PATH", LocalStore.DefaultPath(settings.BranchCode));
        values.TryAdd("HMS_HTTP_PORT", settings.HttpPort.ToString(CultureInfo.InvariantCulture));
        values.TryAdd("HMS_HTTP_BIND", settings.HttpBind);

        return new SetupState
        {
            Configured = problems.Count == 0,
            Problems = problems,
            SettingsFile = _settingsFile,
            Writable = CanWrite(),
            Values = values,
            SecretsSet = [.. Secrets.Where(key =>
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(key)))],
            Overridden = _overridden,
        };
    }

    /// <summary>
    /// Can this cloud be reached, and does it know this key?
    /// </summary>
    /// <remarks>
    /// <para>
    /// IT ASKS FOR ONE ROW AND THROWS IT AWAY. <c>POST /api/hms/sync/pull</c> is
    /// the endpoint the key actually opens, so trying it is the only check that
    /// proves what the node needs to know — that THIS url, with THIS key, will
    /// synchronise. A health endpoint would prove the server is up and nothing
    /// about whether the branch can talk to it.
    /// </para>
    /// <para>
    /// REACHED AND ACCEPTED ARE REPORTED SEPARATELY, because they are fixed by
    /// different people: an address that times out is the hospital's network,
    /// and a key the cloud does not recognise is a line of text to be copied
    /// again from Administration → Branches.
    /// </para>
    /// </remarks>
    public async Task<CloudProbe> ProbeAsync(
        string url,
        string key,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return new CloudProbe { Message = "Type the cloud's address first." };
        }

        var candidates = CloudUrl.Candidates(url);

        if (candidates.Count == 0)
        {
            return new CloudProbe { Message = NotAnAddress };
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return new CloudProbe { Message = "Paste this branch's sync key first." };
        }

        var root = await AnsweringAsync(candidates, cancellationToken).ConfigureAwait(false);
        var probe = await ProbeAtAsync(root, key, cancellationToken).ConfigureAwait(false);

        return probe.Reached ? probe with { PeerUrl = Stored(root) } : probe;
    }

    private async Task<CloudProbe> ProbeAtAsync(Uri root, string key, CancellationToken cancellationToken)
    {
        using var http = Client();

        http.DefaultRequestHeaders.Add("X-Branch-Key", key.Trim());

        try
        {
            using var content = new StringContent(
                "{\"since\":0,\"limit\":1}",
                Encoding.UTF8,
                "application/json");

            using var response = await http
                .PostAsync(new Uri(root.AbsoluteUri.TrimEnd('/') + "/api/hms/sync/pull"), content, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return new CloudProbe
                {
                    Reached = true,
                    KeyAccepted = true,
                    Message = "The cloud answered and accepted this branch's key.",
                };
            }

            // THE PLATFORM'S OWN ADDRESS FIRST. It answers a key with whatever
            // status its missing tables produce, so a 401 there would send the
            // person to re-copy a key that was never the problem.
            var platform = await CloudAddress.ExplainAsync(http, root, cancellationToken).ConfigureAwait(false);

            if (platform is not null)
            {
                return new CloudProbe { Reached = true, Message = platform };
            }

            if ((int)response.StatusCode is 401 or 403)
            {
                return new CloudProbe
                {
                    Reached = true,
                    Message = "The cloud answered, but does not recognise this key. "
                        + "Copy it again from Administration → Branches, and check it is this branch's.",
                };
            }

            // A 404 IS ALMOST ALWAYS THE WRONG NAME, NOT THE WRONG SERVER. The
            // cloud serves each hospital on its own hostname and refuses an
            // unregistered one outright rather than falling back — so an address
            // that reaches the right machine by the wrong name answers exactly
            // like one that reaches nothing at all. Measured: the cloud replies
            // "Tenant not found" with a 404 to a host it does not know.
            return new CloudProbe
            {
                Reached = true,
                Message = (int)response.StatusCode == 404
                    ? "A server answered, but it does not serve a hospital at that name. "
                        + "Use the exact address the hospital's own staff open in a browser — "
                        + "an IP address or a different hostname for the same machine will not do."
                    : $"The cloud answered with {(int)response.StatusCode}. "
                        + "Check the address points at the hospital system and not at something "
                        + "in front of it, such as a login page or a proxy.",
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new CloudProbe
            {
                Message = "That address could not be reached: " + Plain(exception),
            };
        }
    }

    /// <summary>
    /// Sign in as an administrator and list the branches to choose from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE BRANCH ID IS A UUID AND NOBODY SHOULD TYPE ONE. It goes on every row
    /// this node will ever write, and a transposed character produces a node
    /// that works perfectly and files its work under a branch that does not
    /// exist — the fault that is hardest to find and most expensive to undo.
    /// So the screen offers the real list and the person picks from it.
    /// </para>
    /// <para>
    /// THE SIGN-IN IS NOT STORED ANYWHERE. It buys one token, which is used for
    /// one request and dropped. This node never holds a person's credentials —
    /// see the branch's own rule about what may not travel to a branch — and a
    /// setup screen is not the place to make the first exception.
    /// </para>
    /// <para>
    /// AN ADMINISTRATOR SEES THEIR OWN BRANCH AND AN OWNER SEES ALL OF THEM.
    /// That is the cloud's rule, applied by the cloud; a list of one is a
    /// correct answer here and not a failure.
    /// </para>
    /// </remarks>
    public async Task<BranchList> BranchesAsync(
        string url,
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return new BranchList { Message = "Type the cloud's address first." };
        }

        var candidates = CloudUrl.Candidates(url);

        if (candidates.Count == 0)
        {
            return new BranchList { Message = NotAnAddress };
        }

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            return new BranchList { Message = "Sign in with a hospital administrator account to see the list." };
        }

        var root = await AnsweringAsync(candidates, cancellationToken).ConfigureAwait(false);
        var list = await BranchesAtAsync(root, username, password, cancellationToken).ConfigureAwait(false);

        return list.Reached ? list with { PeerUrl = Stored(root) } : list;
    }

    private async Task<BranchList> BranchesAtAsync(
        Uri root,
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        using var http = Client();

        try
        {
            using var body = new StringContent(
                JsonSerializer.Serialize(new { username, password }),
                Encoding.UTF8,
                "application/json");

            using var signIn = await http
                .PostAsync(new Uri(root.AbsoluteUri.TrimEnd('/') + "/api/hms/auth/login"), body, cancellationToken)
                .ConfigureAwait(false);

            if (!signIn.IsSuccessStatusCode)
            {
                var platform = await CloudAddress.ExplainAsync(http, root, cancellationToken).ConfigureAwait(false);

                if (platform is not null)
                {
                    return new BranchList { Reached = true, Message = platform };
                }

                return new BranchList
                {
                    Reached = true,
                    Message = (int)signIn.StatusCode is 401 or 422
                        ? "That username and password were not accepted by the cloud."
                        : $"The cloud answered the sign-in with {(int)signIn.StatusCode}.",
                };
            }

            var token = Token(await signIn.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));

            if (token is null)
            {
                return new BranchList
                {
                    Reached = true,
                    Message = "The cloud accepted the sign-in but sent no session token.",
                };
            }

            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var list = await http
                .GetAsync(new Uri(root.AbsoluteUri.TrimEnd('/') + "/api/hms/admin/branches"), cancellationToken)
                .ConfigureAwait(false);

            if (!list.IsSuccessStatusCode)
            {
                return new BranchList
                {
                    Reached = true,
                    Message = (int)list.StatusCode is 401 or 403
                        ? "That account signed in, but may not read the list of branches. "
                            + "Use an administrator's account."
                        : $"The cloud answered the branch list with {(int)list.StatusCode}.",
                };
            }

            var branches = Branches(
                await list.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));

            return new BranchList
            {
                Reached = true,
                Branches = branches,
                Message = branches.Count == 0
                    ? "The cloud has no branches on it yet. Create one in Administration → Branches."
                    : "",
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return new BranchList { Message = "That address could not be reached: " + Plain(exception) };
        }
        catch (JsonException)
        {
            return new BranchList
            {
                Reached = true,
                Message = "The cloud's answer was not what this node expected. "
                    + "Check the address points at the hospital system itself.",
            };
        }
    }

    /// <summary>
    /// Check the form and write the settings file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// IT REFUSES BEFORE IT WRITES. A settings file that is half right is worse
    /// than one that was never written: the node starts, serves every screen
    /// correctly, and files its work under the wrong branch. So the branch id
    /// and the cloud address are checked for SHAPE here, and the whole form is
    /// rejected if either is wrong.
    /// </para>
    /// <para>
    /// AND IT APPLIES WHAT IT WROTE TO THIS PROCESS. The setup screen's last
    /// act is to say whether the node can now start, and that answer comes from
    /// <see cref="NodeSettings.FromEnvironment"/> reading the real environment
    /// — so the values have to be in it. The person then restarts the node and
    /// the same file is read again from scratch.
    /// </para>
    /// </remarks>
    public async Task<SetupSaved> SaveAsync(SetupForm form, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(form);

        var candidates = CloudUrl.Candidates(form.PeerUrl);

        // ONE CANDIDATE IS AN ADDRESS THAT SAID ITS SCHEME: tidied, not probed.
        // TWO ARE A BARE NAME, and the scheme that answers /ping is the one
        // stored - so the .env always holds an absolute URL, and Check never
        // sees the bare name. None is left alone for Check to refuse in words.
        if (candidates.Count == 1)
        {
            form = form with { PeerUrl = candidates[0] };
        }
        else if (candidates.Count > 1)
        {
            form = form with
            {
                PeerUrl = Stored(await AnsweringAsync(candidates, cancellationToken).ConfigureAwait(false)),
            };
        }

        return Save(form);
    }

    /// <summary>
    /// The form as posted, with no network: <see cref="SaveAsync"/> is what the
    /// screen calls, so a cloud address typed without https:// is completed first.
    /// </summary>
    public SetupSaved Save(SetupForm form)
    {
        ArgumentNullException.ThrowIfNull(form);

        var values = new Dictionary<string, string?>(StringComparer.Ordinal);

        // ── A LOADED .env IS THE STARTING POINT, AND TYPING BEATS IT ────────
        //
        // The person's own typing is the later decision: loading a file from
        // another branch and then correcting the branch code in the form has to
        // mean what it looks like it means.
        //
        // BUT AN EMPTY BOX DOES NOT BEAT A FILE THAT NAMES THE KEY. An empty
        // field means "remove this setting" — that is how a hospital clears its
        // cloud address and runs standalone — and for a key the loaded file
        // names, applying that rule would delete the very value the file was
        // loaded to supply. The screen fills the boxes from the file before the
        // save, so this only bites when somebody pastes a file and saves
        // without pressing the button; the file was still their instruction.
        var fromFile = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, value) in Parse(form.EnvFileText))
        {
            if (Array.IndexOf(Writable, key) >= 0)
            {
                fromFile[key] = value;
                values[key] = value;
            }
        }

        Set(values, fromFile, "HMS_BRANCH_ID", form.BranchId);
        Set(values, fromFile, "HMS_BRANCH_CODE", form.BranchCode);
        Set(values, fromFile, "HMS_SYNC_PEER_URL", form.PeerUrl.Trim().TrimEnd('/'));
        Set(values, fromFile, "HMS_DB_PATH", form.DatabasePath);
        Set(values, fromFile, "HMS_HTTP_PORT", form.HttpPort);
        Set(values, fromFile, "HMS_HTTP_BIND", form.HttpBind);
        Set(values, fromFile, "HMS_SYNC_INTERVAL_SECONDS", form.SyncIntervalSeconds);
        Set(values, fromFile, "HMS_IDLE_TIMEOUT_MINUTES", form.IdleTimeoutMinutes);
        Set(values, fromFile, "HMS_TLS_SELF_SIGNED", form.TlsSelfSigned);
        Set(values, fromFile, "HMS_TLS_PFX", form.TlsPfxPath);

        // THE CERTIFICATE'S PASSWORD FOLLOWS THE SYNC KEY'S RULE, NOT THE PATH'S,
        // and the asymmetry is the point: a path can be SHOWN in the form, so an
        // empty one means the person cleared it. A password cannot be shown, so
        // an empty one means they did not retype it.
        if (!string.IsNullOrWhiteSpace(form.TlsPfxPassword))
        {
            values["HMS_TLS_PFX_PASSWORD"] = form.TlsPfxPassword.Trim();
        }

        // AND IT GOES WITH THE CERTIFICATE IT BELONGS TO. Clearing the path and
        // leaving the password behind leaves a credential on disk for a file
        // that is no longer referenced.
        if (values.GetValueOrDefault("HMS_TLS_PFX") is null)
        {
            values["HMS_TLS_PFX_PASSWORD"] = null;
        }

        // AN EMPTY KEY FIELD LEAVES THE KEY ALONE. The screen never shows what
        // the key is, so it cannot send it back — and a blank box would
        // otherwise wipe the credential of a node somebody opened setup on to
        // change the port.
        if (!string.IsNullOrWhiteSpace(form.Key))
        {
            values["HMS_SYNC_KEY"] = form.Key.Trim();
        }

        var problems = Check(values);

        if (problems.Count > 0)
        {
            return new SetupSaved
            {
                Problems = problems,
                Path = _settingsFile,
                Message = "Nothing was saved.",
            };
        }

        var written = EnvFile.Save(values, _settingsFile);

        if (!written.Written)
        {
            return new SetupSaved
            {
                Path = written.Path,
                Problems = [written.Error ?? "The settings file could not be written."],
                Message = "This computer would not let the node write that file. "
                    + "Run it as the account that owns the folder, or choose another location.",
            };
        }

        foreach (var (key, value) in values)
        {
            Environment.SetEnvironmentVariable(key, value);
        }

        var state = Problems();

        return new SetupSaved
        {
            Written = true,
            Path = written.Path,
            Configured = state.Count == 0,
            Problems = state,
            Message = state.Count == 0
                ? "Saved. Restart the node and this console will be the hospital's."
                : "Saved, but the node still cannot start.",
        };
    }

    private static void Set(
        Dictionary<string, string?> values,
        IReadOnlyDictionary<string, string> fromFile,
        string key,
        string? value)
    {
        var text = (value ?? "").Trim();

        if (text.Length > 0)
        {
            values[key] = text;

            return;
        }

        // NULL REMOVES THE KEY RATHER THAN EMPTYING IT — see EnvFile.Save. An
        // active empty HMS_TLS_PFX is a certificate at the empty path, which is
        // a node that refuses to start, and an empty HMS_SYNC_PEER_URL is a
        // cloud at no address rather than no cloud.
        values[key] = fromFile.TryGetValue(key, out var loaded) && loaded.Length > 0
            ? loaded
            : null;
    }

    private static List<string> Check(IReadOnlyDictionary<string, string?> values)
    {
        var problems = new List<string>();

        var branch = values.GetValueOrDefault("HMS_BRANCH_ID");

        if (string.IsNullOrWhiteSpace(branch))
        {
            problems.Add("Choose the branch this machine belongs to. "
                + "It is on every record this node writes, so it cannot be left out.");
        }
        else if (!Guid.TryParse(branch, out _))
        {
            // SHAPE, NOT EXISTENCE. Whether the cloud has this branch is a
            // question only the cloud can answer and the Test button asks it;
            // what can be caught here is the commonest typing fault, which is
            // pasting a branch CODE into the id.
            problems.Add($"\"{branch}\" is not a branch id. "
                + "It is a long identifier with dashes, copied from Administration → Branches.");
        }

        var url = values.GetValueOrDefault("HMS_SYNC_PEER_URL");

        if (!string.IsNullOrWhiteSpace(url)
            && (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                || (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)))
        {
            problems.Add($"\"{url}\" is not a web address. " + NotAnAddress);
        }

        foreach (var (key, label, low, high) in new[]
        {
            ("HMS_HTTP_PORT", "The port", 1, 65535),
            ("HMS_SYNC_INTERVAL_SECONDS", "The sync interval, in seconds", 0, 86400),
            ("HMS_IDLE_TIMEOUT_MINUTES", "The idle timeout, in minutes", 1, 1440),
        })
        {
            var value = values.GetValueOrDefault(key);

            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                || number < low || number > high)
            {
                problems.Add($"{label} must be a whole number between {low} and {high}. "
                    + $"\"{value}\" is not.");
            }
        }

        return problems;
    }

    /// <summary>
    /// A loaded .env, as key and value.
    /// </summary>
    /// <remarks>
    /// THE SAME GRAMMAR <c>EnvFile.Load</c> READS, kept deliberately small:
    /// <c>KEY=value</c>, blank lines and <c>#</c> comments, with optional
    /// quotes round a value. A file this cannot parse is a file the node could
    /// not have read either, so agreeing with it matters more than being
    /// generous.
    /// </remarks>
    private static IEnumerable<KeyValuePair<string, string>> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimEnd('\r');

            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);

            if (equals <= 0)
            {
                continue;
            }

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();

            if (value.Length >= 2
                && ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            if (key.Length > 0)
            {
                yield return new KeyValuePair<string, string>(key, value);
            }
        }
    }

    private static string? Token(string payload)
    {
        using var document = JsonDocument.Parse(payload);

        return document.RootElement.TryGetProperty("token", out var token)
            && token.ValueKind == JsonValueKind.String
                ? token.GetString()
                : null;
    }

    /// <summary>
    /// The branch rows out of the cloud's answer, whatever it wrapped them in.
    /// </summary>
    /// <remarks>
    /// THE CLOUD PAGINATES SOME LISTS AND NOT OTHERS, so the rows arrive either
    /// as the array itself or under <c>data</c>. Reading both costs four lines
    /// and saves a setup screen that shows an empty list against a cloud that
    /// answered perfectly.
    /// </remarks>
    private static List<BranchChoice> Branches(string payload)
    {
        using var document = JsonDocument.Parse(payload);

        var root = document.RootElement;

        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Array)
        {
            root = data;
        }

        var branches = new List<BranchChoice>();

        if (root.ValueKind != JsonValueKind.Array)
        {
            return branches;
        }

        foreach (var row in root.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            branches.Add(new BranchChoice
            {
                Id = Text(row, "id"),
                Code = Text(row, "code"),
                Name = Text(row, "name"),
                IsActive = !row.TryGetProperty("isActive", out var active)
                    || active.ValueKind != JsonValueKind.False,
            });
        }

        return branches;
    }

    private static string Text(JsonElement row, string name) =>
        row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private const string NotAnAddress =
        "Type the address the hospital's staff open in a browser, such as redsea.hkm-hsm.com "
        + "- https:// and the port are optional.";

    /// <summary>
    /// Of the addresses a typed cloud address could mean, the first that answers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// THE PORT IS OPTIONAL, AND SO IS THE SCHEME. On a hospital's own network
    /// the cloud is typed as a bare name - redsea.hms.local, or
    /// redsea.hms.local:8411 - and <see cref="CloudUrl"/> turns that into https
    /// and then http. The rules are the installer's own, from the same source
    /// file, so both places store an address the same way.
    /// </para>
    /// <para>
    /// "ANSWERS" IS ANY HTTP STATUS FROM /ping. A 404 from https is still the
    /// right server, and trying http after it would only send a password or a
    /// key in the clear for nothing. When neither answers, the first (https) is
    /// returned, and the caller's own request reports why it could not reach it.
    /// </para>
    /// </remarks>
    private async Task<Uri> AnsweringAsync(IList<string> candidates, CancellationToken cancellationToken)
    {
        var roots = candidates.Select(candidate => new Uri(candidate)).ToList();

        if (roots.Count == 1)
        {
            return roots[0];
        }

        using var http = Client();
        http.Timeout = TimeSpan.FromSeconds(8);

        foreach (var root in roots)
        {
            try
            {
                using var response = await http
                    .GetAsync(new Uri(Stored(root) + "/ping"), cancellationToken)
                    .ConfigureAwait(false);

                return root;
            }
            catch (Exception exception) when (
                exception is HttpRequestException
                || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                // the next scheme
            }
        }

        return roots[0];
    }

    /// <summary>An address as it is stored: no trailing slash.</summary>
    private static string Stored(Uri root) => root.AbsoluteUri.TrimEnd('/');

    private HttpClient Client()
    {
        var http = _handler is null
            ? new HttpClient()
            : new HttpClient(_handler(), disposeHandler: true);

        // SHORT, BECAUSE SOMEBODY IS WATCHING A BUTTON. A setup screen that
        // thinks for a hundred seconds before saying the address was wrong gets
        // closed before it answers.
        http.Timeout = TimeSpan.FromSeconds(15);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        http.DefaultRequestHeaders.UserAgent.ParseAdd("hkm-hospital-node/setup");

        return http;
    }

    private bool CanWrite()
    {
        try
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(_settingsFile));

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                return false;
            }

            // THE ONLY HONEST TEST IS TO WRITE. Permissions on Windows are not
            // readable from a path, and an ACL that denies this account is
            // exactly the case the screen has to warn about BEFORE the person
            // has filled in a long form.
            var probe = Path.Combine(folder, ".hms-write-probe");

            File.WriteAllText(probe, "");
            File.Delete(probe);

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A network failure as a sentence, without the stack of inner exceptions.</summary>
    private static string Plain(Exception exception) =>
        exception is TaskCanceledException
            ? "it did not answer in time."
            : (exception.InnerException?.Message ?? exception.Message);
}
