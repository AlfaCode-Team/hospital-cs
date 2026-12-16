using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Hospital.Node;

namespace Hospital.Tests.Unit;

/// <summary>
/// The settings file: what it sets, what it refuses, and what beats it.
/// </summary>
/// <remarks>
/// <para>
/// THESE ARE TESTED BECAUSE THE FAILURES ARE SILENT. Every other fault in this
/// node announces itself — a bad port refuses to bind, a missing branch id
/// refuses to start. A settings file that was not read, or a line that parsed
/// into something slightly different from what it says, produces a node that
/// starts perfectly and is configured wrongly: the branch id is the one from
/// the last machine, or the sync key has a stray <c>#</c> comment on the end of
/// it and the cloud returns 401 forever.
/// </para>
/// <para>
/// THEY MUTATE THE PROCESS ENVIRONMENT, which is the point — <c>EnvFile</c>
/// sets real variables so that both this project's settings record and the
/// kernel's own config source see them. Each test therefore uses key names of
/// its own and puts the environment back; see <see cref="Restore"/>.
/// </para>
/// </remarks>
public static class EnvFileTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("env", "values, quotes, comments and export all parse", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_PLAIN", "HMS_TEST_SPACED", "HMS_TEST_SINGLE",
                "HMS_TEST_DOUBLE", "HMS_TEST_EXPORTED", "HMS_TEST_EMPTY");

            var directory = Write(
                ".env",
                """
                # A comment, and the blank line under it.

                HMS_TEST_PLAIN=8787
                HMS_TEST_SPACED = 9001
                HMS_TEST_SINGLE='literal # and \ kept'
                HMS_TEST_DOUBLE="a\tb"
                export HMS_TEST_EXPORTED=yes
                HMS_TEST_EMPTY=
                """);

            var load = EnvFile.Load(startDirectory: directory);

            Assert.Equal(0, load.Problems.Count, string.Join(" | ", load.Problems));
            Assert.Equal("8787", Environment.GetEnvironmentVariable("HMS_TEST_PLAIN"));

            // THE SPACES AROUND = ARE NOT PART OF EITHER SIDE. A key of
            // "HMS_TEST_SPACED " is a key nothing reads, and it looks right.
            Assert.Equal("9001", Environment.GetEnvironmentVariable("HMS_TEST_SPACED"));

            Assert.Equal("literal # and \\ kept", Environment.GetEnvironmentVariable("HMS_TEST_SINGLE"));
            Assert.Equal("a\tb", Environment.GetEnvironmentVariable("HMS_TEST_DOUBLE"));
            Assert.Equal("yes", Environment.GetEnvironmentVariable("HMS_TEST_EXPORTED"));

            // SET AND EMPTY IS NOT THE SAME AS ABSENT to this file's reader, but
            // NodeSettings.Env() treats both as absent, so an empty line in the
            // template falls through to the default rather than to "".
            Assert.True(
                load.Applied.Contains("HMS_TEST_EMPTY"),
                "An empty assignment was not recorded, so the banner's count would be wrong.");
        });

        tests.Add("env", "an unquoted trailing comment is dropped, a # inside a value is not", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_INTERVAL", "HMS_TEST_SECRET");

            var directory = Write(
                ".env",
                """
                HMS_TEST_INTERVAL=0   # no cloud paired yet
                HMS_TEST_SECRET=p4ss#word
                """);

            EnvFile.Load(startDirectory: directory);

            Assert.Equal("0", Environment.GetEnvironmentVariable("HMS_TEST_INTERVAL"));

            // THE HASH MUST FOLLOW WHITESPACE TO BE A COMMENT. Treating a bare #
            // as one anywhere would silently truncate a password to "p4ss" — and
            // a truncated credential is indistinguishable from a wrong one, from
            // either end of the wire.
            Assert.Equal("p4ss#word", Environment.GetEnvironmentVariable("HMS_TEST_SECRET"));
        });

        tests.Add("env", "the real environment beats the file, and the file says so", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_WINS", "HMS_TEST_LOSES");

            Environment.SetEnvironmentVariable("HMS_TEST_WINS", "from-the-shell");

            var directory = Write(
                ".env",
                """
                HMS_TEST_WINS=from-the-file
                HMS_TEST_LOSES=from-the-file
                """);

            var load = EnvFile.Load(startDirectory: directory);

            Assert.Equal("from-the-shell", Environment.GetEnvironmentVariable("HMS_TEST_WINS"));
            Assert.Equal("from-the-file", Environment.GetEnvironmentVariable("HMS_TEST_LOSES"));

            // REPORTED BY NAME, because "I set that variable and nothing
            // happened" is the only confusing outcome this precedence produces,
            // and the banner answering it unprompted is the whole mitigation.
            Assert.True(
                load.Overridden.Contains("HMS_TEST_WINS"),
                "The shadowed key was not reported: " + string.Join(", ", load.Overridden));

            Assert.False(
                load.Overridden.Contains("HMS_TEST_LOSES"),
                "A key the environment never set was reported as overridden.");
        });

        tests.Add("env", ".env.local wins over .env without looking like the shell did", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_LAYERED", "HMS_TEST_SHARED");

            var directory = Write(
                ".env",
                """
                HMS_TEST_LAYERED=shared
                HMS_TEST_SHARED=shared
                """);

            Put(directory, ".env.local", "HMS_TEST_LAYERED=mine\n");

            var load = EnvFile.Load(startDirectory: directory);

            Assert.Equal("mine", Environment.GetEnvironmentVariable("HMS_TEST_LAYERED"));
            Assert.Equal("shared", Environment.GetEnvironmentVariable("HMS_TEST_SHARED"));
            Assert.Equal(2, load.Files.Count, "Both files should have been read.");

            // THE SNAPSHOT IS WHAT MAKES THIS WORK. Without it .env's own writes
            // look like pre-existing environment to .env.local, so the local file
            // could never win AND would be reported as "the shell overrode it"
            // for a shell that set nothing at all.
            Assert.Equal(0, load.Overridden.Count, string.Join(", ", load.Overridden));
        });

        tests.Add("env", "a file in a parent directory is found", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_PARENT");

            var directory = Write(".env", "HMS_TEST_PARENT=found\n");
            var deep = Path.Combine(directory, "src", "Hospital.Node", "bin", "Debug");

            Directory.CreateDirectory(deep);

            var load = EnvFile.Load(startDirectory: deep);

            // A BUILT BINARY SITS FOUR LEVELS DOWN from the checkout root, so
            // searching only the starting directory would mean the file worked
            // under "dotnet run" and not from the compiled executable — which is
            // the one somebody installs.
            Assert.Equal("found", Environment.GetEnvironmentVariable("HMS_TEST_PARENT"));
            Assert.Equal(1, load.Files.Count);
        });

        tests.Add("env", "a named file that is not there is fatal and sets nothing", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_NEVER");

            var missing = Path.Combine(Path.GetTempPath(), "hms-" + Guid.NewGuid().ToString("n"), ".env");
            var load = EnvFile.Load(explicitPath: missing);

            // NOT A SHRUG. Somebody said where the configuration was; starting on
            // defaults instead is a node adopting an identity nobody chose, and
            // every row it writes carries that identity to the cloud.
            Assert.Equal(1, load.Fatal.Count, "A named-but-absent file must stop the node.");
            Assert.Contains(load.Fatal[0], EnvFile.PathVariable);
            Assert.Equal(0, load.Files.Count);
            Assert.Null(Environment.GetEnvironmentVariable("HMS_TEST_NEVER"));
        });

        tests.Add("env", "a named file replaces the search rather than adding to it", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_SEARCHED", "HMS_TEST_NAMED");

            var searched = Write(".env", "HMS_TEST_SEARCHED=yes\n");
            var named = Path.Combine(searched, "elsewhere.env");

            Put(searched, "elsewhere.env", "HMS_TEST_NAMED=yes\n");

            EnvFile.Load(explicitPath: named, startDirectory: searched);

            Assert.Equal("yes", Environment.GetEnvironmentVariable("HMS_TEST_NAMED"));

            // OTHERWISE HMS_ENV_FILE WOULD MEAN "and also this one", and a
            // deployment pointing at a clean file would still be picking up
            // whatever .env happened to be lying beside the binary.
            Assert.Null(
                Environment.GetEnvironmentVariable("HMS_TEST_SEARCHED"),
                "The searched-for file was read even though a file was named outright.");
        });

        tests.Add("env", "a bad line is named with its number and the rest still loads", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_AFTER", "9BAD");

            var directory = Write(
                ".env",
                """
                HMS_TEST_AFTER=before
                this line has no equals sign
                9BAD=starts with a digit
                HMS_TEST_AFTER=after
                """);

            var load = EnvFile.Load(startDirectory: directory);

            Assert.Equal(2, load.Problems.Count, string.Join(" | ", load.Problems));

            // THE LINE NUMBER IS THE POINT. A .env is edited by somebody over a
            // remote desktop at a hospital, and "line 3" is the difference
            // between a fix and a rewrite.
            Assert.Contains(load.Problems[0], ".env:2");
            Assert.Contains(load.Problems[1], ".env:3");

            // AND THE GOOD LINES STILL APPLIED. Refusing the whole file over one
            // typo would turn a typo into an unconfigured node.
            Assert.Equal("after", Environment.GetEnvironmentVariable("HMS_TEST_AFTER"));
        });

        tests.Add("env", "a byte-order mark does not become part of the first key", async () =>
        {
            await Task.CompletedTask;

            using var scope = new Restore("HMS_TEST_BOM");

            // WHAT A WINDOWS EDITOR WRITES. Left in place the BOM is part of the
            // first key's name, so the variable reads as absent while being
            // plainly there in the file — and this node is configured on Windows.
            var directory = Write(".env", "HMS_TEST_BOM=set\n", bom: true);

            var load = EnvFile.Load(startDirectory: directory);

            Assert.Equal(0, load.Problems.Count, string.Join(" | ", load.Problems));
            Assert.Equal("set", Environment.GetEnvironmentVariable("HMS_TEST_BOM"));
        });

        // ── The template a downloaded executable writes for itself ──────────
        //
        // WHY THESE ARE HERE: the fault they close is a node that printed what
        // it needed into a window that closed, to a person who had no file to
        // put the answers in. The template is what turns that message into
        // something actionable, so "it is in the build" and "it carries no
        // secret" are both load-bearing rather than cosmetic.

        tests.Add("env", "the settings template is compiled into the node", async () =>
        {
            await Task.CompletedTask;

            var template = EnvFile.Template;

            // A MISSING RESOURCE THROWS, so reaching here is most of the test.
            // The rest is that it is the real template and not an empty stream:
            // the three settings every node needs are named in it.
            Assert.Contains(template, "HMS_BRANCH_ID");
            Assert.Contains(template, "HMS_SYNC_PEER_URL");
            Assert.Contains(template, "HMS_HTTP_PORT");
        });

        tests.Add("env", "the template carries no branch identity and no key", async () =>
        {
            await Task.CompletedTask;

            // THE ONE PROPERTY THAT MATTERS MORE THAN THE FEATURE. This file is
            // embedded in a published binary and that binary is a public
            // download: a template generated from a working branch would hand
            // every person who downloads it that branch's sync key, which is
            // the credential the cloud authenticates the branch by.
            foreach (var line in EnvFile.Template.Split('\n'))
            {
                var trimmed = line.Trim();

                if (trimmed.StartsWith('#'))
                {
                    continue;
                }

                foreach (var key in new[] { "HMS_BRANCH_ID", "HMS_SYNC_KEY", "HMS_TLS_PFX_PASSWORD" })
                {
                    if (trimmed.StartsWith(key + "=", StringComparison.Ordinal))
                    {
                        Assert.Equal(key + "=", trimmed, $"{key} has a value in the shipped template.");
                    }
                }
            }
        });

        tests.Add("env", "a node with no settings file is given one to edit", async () =>
        {
            await Task.CompletedTask;

            var directory = Empty();

            var written = EnvFile.WriteTemplate(directory);

            Assert.True(written.Written, "The template was not written.");
            Assert.False(written.Existed);
            Assert.Null(written.Error);
            Assert.Equal(Path.Combine(directory, ".env"), written.Path);

            // AND THE FILE IT WROTE IS ONE THE LOADER FINDS AND READS. A
            // template that parses into problems would replace "you have no
            // settings" with "your settings are wrong", which is worse.
            var load = EnvFile.Load(startDirectory: directory);

            Assert.Equal(1, load.Files.Count);
            Assert.Equal(0, load.Problems.Count, string.Join(" | ", load.Problems));

            // AND IT STILL REFUSES TO START, because the template cannot know
            // the branch id. The file exists so the person has somewhere to put
            // it, not so the node pretends it was told.
            Assert.Equal("", Environment.GetEnvironmentVariable("HMS_BRANCH_ID") ?? "");
        });

        tests.Add("env", "an existing settings file is never overwritten", async () =>
        {
            await Task.CompletedTask;

            var directory = Empty();
            var path = Path.Combine(directory, ".env");

            // What a configured branch's file looks like: an identity and a key.
            File.WriteAllText(path, "HMS_BRANCH_ID=0c5f5f1a-0000-4000-8000-000000000001\n");

            var written = EnvFile.WriteTemplate(directory);

            Assert.True(written.Existed, "An existing file was not reported as existing.");
            Assert.False(written.Written);

            // THE PROPERTY, NOT THE FLAG. Overwriting here would blank a live
            // branch's identity and its sync key, and the node would come back
            // up as a node the cloud does not know.
            Assert.Contains(File.ReadAllText(path), "0c5f5f1a-0000-4000-8000-000000000001");
        });
    }

    /// <summary>A directory with nothing in it, outside the repository.</summary>
    /// <remarks>
    /// NOT <see cref="Write"/>: these tests are about the case where there is no
    /// settings file at all, and Write's whole job is to put one there.
    /// </remarks>
    private static string Empty()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hms-env-" + Guid.NewGuid().ToString("n"));

        Directory.CreateDirectory(directory);
        Scratch.Add(directory);

        return directory;
    }

    /// <summary>Temporary directories to delete when the suite ends.</summary>
    private static readonly List<string> Scratch = [];

    /// <summary>A directory holding one file, outside the repository.</summary>
    private static string Write(string name, string contents, bool bom = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "hms-env-" + Guid.NewGuid().ToString("n"));

        Directory.CreateDirectory(directory);
        Scratch.Add(directory);
        Put(directory, name, contents, bom);

        return directory;
    }

    /// <summary>
    /// Writes a fixture file the loader will not complain about.
    /// </summary>
    /// <remarks>
    /// THE chmod IS NOT TIDINESS. EnvFile warns about a settings file other
    /// accounts can read, because it holds HMS_SYNC_KEY — so a fixture written
    /// at the default 0644 adds a problem to every result, and three tests that
    /// assert on Problems.Count fail for a reason that has nothing to do with
    /// what they are testing. Found by exactly that.
    /// </remarks>
    private static void Put(string directory, string name, string contents, bool bom = false)
    {
        var file = Path.Combine(directory, name);

        File.WriteAllText(file, contents, new UTF8Encoding(encoderShouldEmitUTF8Identifier: bom));

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>
    /// Puts the process environment back the way it was.
    /// </summary>
    /// <remarks>
    /// THE SUITE IS ONE PROCESS and <c>EnvFile</c> writes real variables, so a
    /// test that left HMS_TEST_WINS set would change the result of the next one
    /// — and of any test that reads the environment at all. Named keys only: a
    /// wholesale snapshot-and-restore of the environment would also undo what
    /// the harness itself is relying on.
    /// </remarks>
    private sealed class Restore : IDisposable
    {
        private readonly (string Key, string? Value)[] _before;

        public Restore(params string[] keys) =>
            _before = [.. keys.Select(key => (key, Environment.GetEnvironmentVariable(key)))];

        public void Dispose()
        {
            foreach (var (key, value) in _before)
            {
                Environment.SetEnvironmentVariable(key, value);
            }

            foreach (var directory in Scratch)
            {
                try
                {
                    if (Directory.Exists(directory))
                    {
                        Directory.Delete(directory, recursive: true);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A LEFTOVER TEMP DIRECTORY IS NOT A TEST FAILURE. Throwing
                    // here would report the cleanup as the fault and hide the
                    // assertion that actually ran.
                }
            }

            Scratch.Clear();
        }
    }
}
