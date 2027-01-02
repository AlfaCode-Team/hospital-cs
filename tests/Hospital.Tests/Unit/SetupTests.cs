using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hospital.Node;
using Hospital.Node.Setup;

namespace Hospital.Tests.Unit;

/// <summary>
/// The first-open setup screen: what it writes, what it refuses, what it keeps.
/// </summary>
/// <remarks>
/// <para>
/// THIS IS THE ONE SCREEN WHOSE MISTAKES ARE NOT VISIBLE FROM THE SCREEN. Every
/// other surface on this node shows its own result: a refused payment says so,
/// a failed print leaves the till roll blank. Setup writes a FILE that is read
/// by the NEXT process, so a save that quietly dropped a sync key or wiped a
/// certificate path looks exactly like a save that worked — and the fault
/// surfaces as a branch that cannot reach the cloud, hours later, in a hospital
/// with nobody who knows what changed.
/// </para>
/// <para>
/// SO THE TESTS ARE ABOUT WHAT SURVIVES A SAVE, not about validation. Three of
/// the five below exist because of a specific way a field could destroy a
/// setting it never displayed.
/// </para>
/// </remarks>
public static class SetupTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("setup", "a saved form is a settings file only this account can read", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            var saved = new SetupService(file, problems: () => []).Save(new SetupForm
            {
                BranchId = "7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a",
                BranchCode = "RS1",

                // THE TRAILING SLASH IS STRIPPED, and that is not cosmetic: the
                // sync client appends "/api/hms/sync/pull" to this value, so a
                // slash here produces a double slash in every request — which
                // some servers route and some 404, and the hospital's is the
                // second kind.
                PeerUrl = "https://hkm-hsm.com/",
                Key = "a-branch-key",
                DatabasePath = "/var/hms/rs1.sqlite",
                HttpPort = "8787",
                HttpBind = "loopback",
            });

            Assert.True(saved.Written, string.Join(" | ", saved.Problems));
            Assert.True(saved.Configured, "The node should be startable after a complete form.");

            var written = Values(file);

            Assert.Equal("7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a", written["HMS_BRANCH_ID"]);
            Assert.Equal("RS1", written["HMS_BRANCH_CODE"]);
            Assert.Equal("https://hkm-hsm.com", written["HMS_SYNC_PEER_URL"]);
            Assert.Equal("a-branch-key", written["HMS_SYNC_KEY"]);
            Assert.Equal("/var/hms/rs1.sqlite", written["HMS_DB_PATH"]);

            if (!OperatingSystem.IsWindows())
            {
                // 0600 BECAUSE THE FILE HOLDS THE BRANCH KEY. On a clinic PC the
                // node often runs as a shared account and the folder is on a
                // drive several people can read; a key readable by "others" is a
                // key anyone with a login can push this branch's data with.
                var mode = File.GetUnixFileMode(file);

                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    mode,
                    $"The settings file is {mode}, so somebody other than the node can read the sync key.");
            }
        });

        /*
         * THE TWO EMPTY BOXES THAT MEAN OPPOSITE THINGS.
         *
         * Somebody reopens setup to change the port. The key box is empty,
         * because the screen cannot show a secret. The certificate box is empty
         * because they cleared it. If both were read the same way, one of those
         * two people loses a setting they did not touch — and whichever rule is
         * chosen, it is wrong for the other.
         *
         * The rule is: a field the screen can SHOW means what it shows, and a
         * field it cannot show means "leave it".
         */
        tests.Add("setup", "an empty key keeps the key, and a cleared certificate takes its password", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            Write(file,
                """
                HMS_BRANCH_ID=7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a
                HMS_SYNC_KEY=the-key-already-on-file
                HMS_TLS_PFX=/etc/hms/branch.pfx
                HMS_TLS_PFX_PASSWORD=the-certificate-password
                HMS_LOG_DIR=/var/log/hms
                HMS_HTTP_PORT=8787
                """);

            var saved = new SetupService(file, problems: () => []).Save(new SetupForm
            {
                BranchId = "7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a",
                HttpPort = "9001",
                Key = "",
                TlsPfxPath = "",
                TlsPfxPassword = "",
            });

            Assert.True(saved.Written, string.Join(" | ", saved.Problems));

            var written = Values(file);

            Assert.Equal("the-key-already-on-file", written["HMS_SYNC_KEY"]);
            Assert.Equal("9001", written["HMS_HTTP_PORT"]);

            Assert.False(
                written.ContainsKey("HMS_TLS_PFX"),
                "A cleared certificate path was kept, so the node still refuses to start.");

            Assert.False(
                written.ContainsKey("HMS_TLS_PFX_PASSWORD"),
                "The certificate was removed and its password was left on disk.");

            // A SETTING THE SCREEN NEVER DREW IS NOT A SETTING THE SCREEN MAY
            // DELETE. HMS_LOG_DIR has no box, so it arrives empty on every save,
            // and an earlier version of the form removed it.
            Assert.Equal("/var/log/hms", written["HMS_LOG_DIR"]);

            Assert.Equal(
                1,
                File.ReadAllLines(file).Count(line => line.StartsWith("HMS_HTTP_PORT=", StringComparison.Ordinal)),
                "The port was appended instead of replaced, so the file now has two of them.");
        });

        tests.Add("setup", "a branch code typed where the identifier goes writes nothing at all", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            var saved = new SetupService(file, problems: () => []).Save(new SetupForm
            {
                BranchId = "REDSEA",
                BranchCode = "REDSEA",
                HttpPort = "8787",
            });

            Assert.False(saved.Written, "A branch code was accepted as a branch identifier.");
            Assert.False(File.Exists(file), "The form was refused and a file was written anyway.");

            Assert.True(
                saved.Problems.Any(problem => problem.Contains("REDSEA", StringComparison.Ordinal)),
                "The refusal does not quote the value that was typed: " + string.Join(" | ", saved.Problems));

            // HALF A FILE IS WORSE THAN NO FILE. A node started from one serves
            // every screen correctly and files its work under a branch that does
            // not exist — see Program's refuse-to-start note.
            Assert.Equal(0, Directory.GetFiles(scope.Directory).Length);
        });

        /*
         * THE LOADED FILE IS THE STARTING POINT, NOT THE DECISION.
         *
         * "the env file i can load it there" — a hospital's IT sends a prepared
         * file, and the person at the machine corrects the one thing that is
         * specific to this branch. The typing has to win, or correcting a code
         * in the form and pressing save would silently keep the file's.
         */
        tests.Add("setup", "a loaded settings file fills the gaps and the typed fields beat it", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            var saved = new SetupService(file, problems: () => []).Save(new SetupForm
            {
                BranchId = "7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a",
                BranchCode = "RS1",
                HttpPort = "8787",
                EnvFileText =
                    """
                    # Prepared by the hospital's IT
                    HMS_BRANCH_CODE=FROM-THE-FILE
                    HMS_SYNC_PEER_URL="https://hkm-hsm.com"
                    HMS_LOG_DIR=/var/log/hms
                    PATH=/tmp/evil
                    """,
            });

            Assert.True(saved.Written, string.Join(" | ", saved.Problems));

            var written = Values(file);

            Assert.Equal("RS1", written["HMS_BRANCH_CODE"]);
            Assert.Equal("https://hkm-hsm.com", written["HMS_SYNC_PEER_URL"]);
            Assert.Equal("/var/log/hms", written["HMS_LOG_DIR"]);

            // AN ALLOW-LIST, NOT A PASS-THROUGH. These values become environment
            // variables of the process that starts next, so a file that named
            // PATH would otherwise be choosing what this node executes.
            Assert.False(
                written.ContainsKey("PATH"),
                "A loaded file set PATH, so the settings file can choose what the node runs.");
        });

        tests.Add("setup", "the screen is told a secret is set and never what it is", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_SYNC_KEY", "HMS_TLS_PFX_PASSWORD", "HMS_BRANCH_CODE");

            Environment.SetEnvironmentVariable("HMS_SYNC_KEY", "the-branch-key-itself");
            Environment.SetEnvironmentVariable("HMS_TLS_PFX_PASSWORD", "the-certificate-password");
            Environment.SetEnvironmentVariable("HMS_BRANCH_CODE", "RS1");

            var state = new SetupService(
                Path.Combine(scope.Directory, ".env"),
                overridden: ["HMS_HTTP_PORT"],
                problems: () => ["HMS_BRANCH_ID is not set."]).State();

            Assert.False(state.Configured);
            Assert.Equal(1, state.Problems.Count);
            Assert.True(state.Writable, "The temporary directory should be writable.");

            // THE WHOLE REASON THIS IS A TEST: a setup screen ends up in a
            // support ticket as a screenshot, and a sync key that has been in
            // one cannot be un-shared.
            foreach (var (key, value) in state.Values)
            {
                Assert.False(
                    value.Contains("the-branch-key-itself", StringComparison.Ordinal)
                    || value.Contains("the-certificate-password", StringComparison.Ordinal),
                    $"The state sent a secret back to the browser under [{key}].");
            }

            Assert.False(state.Values.ContainsKey("HMS_SYNC_KEY"), "The sync key was sent to the browser.");
            Assert.True(state.SecretsSet.Contains("HMS_SYNC_KEY"), "The screen was not told the key is set.");
            Assert.True(state.SecretsSet.Contains("HMS_TLS_PFX_PASSWORD"));

            // NAMED, BECAUSE THIS IS THE FAULT THE SCREEN CAN OTHERWISE CAUSE: a
            // real environment variable beats the file, so a person who types a
            // value, saves it and watches nothing change has no way to find out
            // why.
            Assert.True(state.Overridden.Contains("HMS_HTTP_PORT"));
        });

        /*
         * ── THE CLOUD, ANSWERED BY A STAND-IN ─────────────────────────────
         *
         * REACHED AND ACCEPTED ARE SEPARATE ANSWERS because they are fixed by
         * different people: an address that times out is the hospital's
         * network, and a key the cloud does not know is a line of text to copy
         * again. A screen that said only "could not connect" to both sends the
         * wrong person to look.
         */
        tests.Add("setup", "the cloud's answer says who has to fix it", async () =>
        {
            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            var accepted = await Probe(file, HttpStatusCode.OK, """{"rows":[],"through":0}""")
                .ProbeAsync("https://hkm-hsm.com", "a-branch-key").ConfigureAwait(false);

            Assert.True(accepted.Reached);
            Assert.True(accepted.KeyAccepted, accepted.Message);

            var refused = await Probe(file, HttpStatusCode.Unauthorized, """{"error":"unauthorised"}""")
                .ProbeAsync("https://hkm-hsm.com", "a-branch-key").ConfigureAwait(false);

            Assert.True(refused.Reached, "A cloud that answered 401 was reported as unreachable.");
            Assert.False(refused.KeyAccepted);

            Assert.True(
                refused.Message.Contains("Branches", StringComparison.Ordinal),
                "A refused key should say where to copy it from again: " + refused.Message);

            // A 404 IS THE WRONG NAME, NOT THE WRONG SERVER — measured against
            // the real cloud, which answers an unregistered host with
            // {"error":{"code":"not_found","message":"Tenant not found."}} and
            // never falls back to a default hospital.
            var unknown = await Probe(file, HttpStatusCode.NotFound, """{"error":{"code":"not_found"}}""")
                .ProbeAsync("https://hkm-hsm.com", "a-branch-key").ConfigureAwait(false);

            Assert.True(unknown.Reached);
            Assert.False(unknown.KeyAccepted);

            Assert.True(
                unknown.Message.Contains("name", StringComparison.Ordinal),
                "A 404 should point at the hostname, not at the key: " + unknown.Message);

            // A BARE NAME IS AN ADDRESS NOW - https:// and the port are optional -
            // and the screen is told the full form that answered, to save.
            var bare = await Probe(file, HttpStatusCode.OK, """{"rows":[],"through":0}""")
                .ProbeAsync("redsea.hkm-hsm.com", "a-branch-key").ConfigureAwait(false);

            Assert.True(bare.KeyAccepted, bare.Message);
            Assert.Equal("https://redsea.hkm-hsm.com", bare.PeerUrl);

            // AND A URL THAT IS NOT ONE NEVER LEAVES THE PROCESS.
            var nonsense = await new SetupService(file, problems: () => [], handler: () => new Fake(request =>
                    throw new InvalidOperationException("Something that is not an address was sent: " + request.RequestUri)))
                .ProbeAsync("not an address", "a-branch-key").ConfigureAwait(false);

            Assert.False(nonsense.Reached);
            Assert.True(nonsense.Message.Contains("optional", StringComparison.Ordinal), nonsense.Message);
        });

        /*
         * THE BRANCH IDENTIFIER IS A UUID AND NOBODY SHOULD TYPE ONE.
         *
         * It goes on every row this node will ever write, and a transposed
         * character produces a node that works perfectly and files its work
         * under a branch that does not exist. So the screen fetches the real
         * list and the person picks from it.
         */
        tests.Add("setup", "the branch list is fetched, and the sign-in buys one request", async () =>
        {
            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            var asked = new List<string>();

            var setup = new SetupService(file, problems: () => [], handler: () => new Fake(request =>
            {
                asked.Add(request.RequestUri!.AbsolutePath);

                if (request.RequestUri.AbsolutePath.EndsWith("/auth/login", StringComparison.Ordinal))
                {
                    return (HttpStatusCode.OK, """{"token":"a-session-token","user":{"role":"A"}}""");
                }

                Assert.Equal(
                    "Bearer a-session-token",
                    request.Headers.Authorization?.ToString(),
                    "The branch list was asked for without the token the sign-in returned.");

                // THE WRAPPED SHAPE, which is the one the cloud actually sends
                // for a paginated list. Reading only the bare array would show an
                // empty screen against a cloud that answered perfectly.
                return (HttpStatusCode.OK, """
                    {"data":[
                      {"id":"7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a","code":"RS1","name":"Red Sea","isActive":true},
                      {"id":"8c1b5f4d-2e3a-4b66-8d99-1a2b3c4d5e6f","code":"RS2","name":"Red Sea Annex","isActive":false}
                    ]}
                    """);
            }));

            var list = await setup
                .BranchesAsync("https://hkm-hsm.com", "owner", "a-password")
                .ConfigureAwait(false);

            Assert.True(list.Reached, list.Message);
            Assert.Equal(2, list.Branches.Count, list.Message);
            Assert.Equal("Red Sea", list.Branches[0].Name);
            Assert.Equal("RS1", list.Branches[0].Code);
            Assert.True(list.Branches[0].IsActive);

            // A CLOSED BRANCH IS STILL LISTED AND SAID TO BE CLOSED. Installing
            // a node for a branch that is not open yet is a real order of work,
            // and hiding it would look like the cloud had lost it.
            Assert.False(list.Branches[1].IsActive);

            Assert.Equal(2, asked.Count, "Expected exactly a sign-in and a list: " + string.Join(", ", asked));
            Assert.Equal("/api/hms/auth/login", asked[0]);
            Assert.Equal("/api/hms/admin/branches", asked[1]);

            // AND NOTHING WAS WRITTEN DOWN. The password bought one list; this
            // node never stores anybody's credential — see the branch's own rule
            // about what may not travel to a branch.
            Assert.False(File.Exists(file), "Fetching the branch list wrote a settings file.");
        });

        tests.Add("setup", "an account that may not read the branch list is told which fault it is", async () =>
        {
            using var scope = new Restore();

            var setup = new SetupService(
                Path.Combine(scope.Directory, ".env"),
                problems: () => [],
                handler: () => new Fake(request =>
                    request.RequestUri!.AbsolutePath.EndsWith("/auth/login", StringComparison.Ordinal)
                        ? (HttpStatusCode.OK, """{"token":"a-session-token"}""")
                        : (HttpStatusCode.Forbidden, """{"error":"forbidden"}""")));

            var list = await setup
                .BranchesAsync("https://hkm-hsm.com", "nurse", "a-password")
                .ConfigureAwait(false);

            Assert.True(list.Reached);
            Assert.Equal(0, list.Branches.Count);

            // SIGNED IN BUT NOT PERMITTED IS NOT "WRONG PASSWORD". Sending a
            // receptionist to re-type a password that was accepted is the kind
            // of message that ends in a phone call.
            Assert.True(
                list.Message.Contains("administrator", StringComparison.OrdinalIgnoreCase),
                "A permission refusal reads as a sign-in failure: " + list.Message);
        });

        /*
         * THE CLOUD ADDRESS NEEDS NO https:// AND NO PORT. On a hospital's own
         * network it is typed as a bare name; https is tried and then http, and
         * the one that answered is what the screen shows and saves.
         */
        tests.Add("setup", "a bare cloud address is tried over https, then http, and the one that answered is kept", async () =>
        {
            using var scope = new Restore();
            var asked = new List<string>();

            var setup = new SetupService(
                Path.Combine(scope.Directory, ".env"),
                problems: () => [],
                handler: () => new Fake(request =>
                {
                    asked.Add(request.RequestUri!.Scheme + " " + request.RequestUri.AbsolutePath);

                    // Nothing listens for https on a development box's :8411.
                    if (request.RequestUri.Scheme == "https")
                    {
                        throw new HttpRequestException("The SSL connection could not be established.");
                    }

                    return request.RequestUri.AbsolutePath switch
                    {
                        "/ping" => (HttpStatusCode.OK, """{"tenant":"t-1"}"""),
                        "/api/hms/auth/login" => (HttpStatusCode.OK, """{"token":"a-session-token"}"""),
                        _ => (HttpStatusCode.OK, """[{"id":"7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a","code":"RS1","name":"Red Sea"}]"""),
                    };
                }));

            var list = await setup
                .BranchesAsync("redsea.hms.local:8411", "owner", "a-password")
                .ConfigureAwait(false);

            Assert.True(list.Reached, list.Message);
            Assert.Equal(1, list.Branches.Count, list.Message);
            Assert.Equal("http://redsea.hms.local:8411", list.PeerUrl);

            // THE PASSWORD WENT OVER http ONLY BECAUSE https NEVER ANSWERED:
            // the scheme is settled on /ping, before any credential is sent.
            Assert.Equal(
                "https /ping|http /ping|http /api/hms/auth/login|http /api/hms/admin/branches",
                string.Join("|", asked));
        });

        tests.Add("setup", "saving a bare cloud address stores the scheme that answered", async () =>
        {
            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            var saved = await new SetupService(file, problems: () => [], handler: () => new Fake(request =>
                    request.RequestUri!.AbsolutePath == "/ping"
                        ? (HttpStatusCode.OK, """{"tenant":"t-1"}""")
                        : throw new InvalidOperationException("Save asked the cloud for more than /ping.")))
                .SaveAsync(new SetupForm
                {
                    BranchId = "7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a",
                    BranchCode = "RS1",
                    PeerUrl = " redsea.hkm-hsm.com/ ",
                })
                .ConfigureAwait(false);

            Assert.True(saved.Written, string.Join(" | ", saved.Problems));
            Assert.Equal("https://redsea.hkm-hsm.com", Values(file)["HMS_SYNC_PEER_URL"]);
        });

        tests.Add("setup", "saving an address that names its scheme tidies it and asks nobody", async () =>
        {
            using var scope = new Restore();
            var file = Path.Combine(scope.Directory, ".env");

            var saved = await new SetupService(file, problems: () => [], handler: () => new Fake(request =>
                    throw new InvalidOperationException("An address with a scheme was probed: " + request.RequestUri)))
                .SaveAsync(new SetupForm
                {
                    BranchId = "7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a",
                    BranchCode = "RS1",

                    // Copied from the browser: the scheme's own port and the
                    // console's page both go, because the node appends /api/hms/….
                    PeerUrl = "https://redsea.hkm-hsm.com:443/app",
                })
                .ConfigureAwait(false);

            Assert.True(saved.Written, string.Join(" | ", saved.Problems));
            Assert.Equal("https://redsea.hkm-hsm.com", Values(file)["HMS_SYNC_PEER_URL"]);
        });

        tests.Add("setup", "an address that is not one says the scheme and the port are optional", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore();

            var saved = new SetupService(Path.Combine(scope.Directory, ".env"), problems: () => []).Save(new SetupForm
            {
                BranchId = "7b0a4e3c-1d2f-4a55-9c88-0f1e2d3c4b5a",
                PeerUrl = "ftp://redsea.hkm-hsm.com",
            });

            Assert.False(saved.Written);
            Assert.True(
                saved.Problems.Any(problem => problem.Contains("optional", StringComparison.Ordinal)),
                string.Join(" | ", saved.Problems));
        });
    }

    /// <summary>A setup service whose cloud always answers the same thing.</summary>
    private static SetupService Probe(string file, HttpStatusCode status, string body) =>
        new(file, problems: () => [], handler: () => new Fake(_ => (status, body)));

    private static void Write(string file, string contents)
    {
        File.WriteAllText(file, contents, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>The settings file as keys and values, comments dropped.</summary>
    private static Dictionary<string, string> Values(string file)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var raw in File.ReadAllLines(file))
        {
            var line = raw.Trim();

            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var at = line.IndexOf('=', StringComparison.Ordinal);

            if (at <= 0)
            {
                continue;
            }

            var value = line[(at + 1)..].Trim();

            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1];
            }

            values[line[..at].Trim()] = value;
        }

        return values;
    }

    /// <summary>A cloud that is a delegate.</summary>
    /// <remarks>
    /// A HANDLER RATHER THAN AN INTERFACE OF OUR OWN, because what is being
    /// tested includes the HEADERS — <c>X-Branch-Key</c> on the probe and the
    /// bearer token on the list — and those only exist once a real
    /// <c>HttpRequestMessage</c> has been built. A hand-rolled seam would be
    /// tested against itself.
    /// </remarks>
    private sealed class Fake(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var (status, body) = answer(request);

            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    /// <summary>A scratch directory, and the environment put back after.</summary>
    private sealed class Restore : IDisposable
    {
        private readonly (string Key, string? Value)[] _before;

        public Restore(params string[] keys)
        {
            _before = [.. keys.Select(key => (key, Environment.GetEnvironmentVariable(key)))];
            Directory = Path.Combine(Path.GetTempPath(), "hms-setup-" + Guid.NewGuid().ToString("n"));

            System.IO.Directory.CreateDirectory(Directory);
        }

        public string Directory { get; }

        public void Dispose()
        {
            foreach (var (key, value) in _before)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            try
            {
                if (System.IO.Directory.Exists(Directory))
                {
                    System.IO.Directory.Delete(Directory, recursive: true);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A LEFTOVER TEMP DIRECTORY IS NOT A TEST FAILURE.
            }
        }
    }
}
