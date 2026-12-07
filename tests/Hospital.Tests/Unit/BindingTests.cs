using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Hkm.Plugin.Transport.Api.Contracts;
using Hospital.Node;

namespace Hospital.Tests.Unit;

/// <summary>
/// Where the node listens, and whether it is encrypted when it is reachable.
/// </summary>
/// <remarks>
/// EVERY ONE OF THESE IS A SECURITY DECISION, which is why they are tested at
/// all: the code paths are short, but each one answers "can somebody on the
/// hospital's wifi read a patient record" and the wrong answer is invisible from
/// the console, which looks identical either way.
/// </remarks>
public static class BindingTests
{
    public static void Register(TestRegistry tests)
    {
        tests.Add("binding", "the default is loopback, plaintext, and unchanged", async () =>
        {
            await Task.CompletedTask;

            var (binding, problem) = NodeBinding.Resolve(Settings());

            Assert.Null(problem);
            Assert.True(binding is not null);
            Assert.True(binding!.IsLoopback);
            Assert.False(binding.IsSecure, "A loopback node must not generate a certificate nobody needs.");
            Assert.Equal("http", binding.Scheme);
            Assert.Equal(IPAddress.Loopback, binding.EndPoint.Address);
            Assert.Equal(8787, binding.EndPoint.Port);
        });

        tests.Add("binding", "the LAN is refused without encryption", async () =>
        {
            await Task.CompletedTask;

            var (binding, problem) = NodeBinding.Resolve(Settings() with { HttpBind = "lan" });

            Assert.Null(binding, "A node that would serve clear-text patient records must not start.");
            Assert.True(problem is not null);

            // THE MESSAGE MUST CARRY THE WAY OUT. A refusal that does not name
            // the variable is a refusal somebody works around by guessing, and
            // the guess they reach for is a plaintext proxy in front.
            Assert.True(
                problem!.Contains("HMS_TLS_SELF_SIGNED", StringComparison.Ordinal)
                && problem.Contains("HMS_HTTP_ALLOW_PLAINTEXT_LAN", StringComparison.Ordinal),
                "The refusal does not name the variables that resolve it: " + problem);
        });

        tests.Add("binding", "plaintext on the LAN needs the explicit opt-in", async () =>
        {
            await Task.CompletedTask;

            var (binding, problem) = NodeBinding.Resolve(
                Settings() with { HttpBind = "lan", AllowPlaintextLan = true });

            Assert.Null(problem);
            Assert.True(binding is not null);
            Assert.False(binding!.IsLoopback);
            Assert.False(binding.IsSecure);

            // AND THE BANNER SAYS SO IN FULL. An operator who set this six
            // months ago is reading one line at the next restart.
            var encryption = Settings()
                .Describe(binding)
                .First(line => line.Label == "encryption")
                .Value;

            Assert.True(
                encryption.Contains("NONE", StringComparison.Ordinal),
                "The banner does not say that nothing is encrypted: " + encryption);
        });

        tests.Add("binding", "a self-signed certificate covers the addresses people type", async () =>
        {
            await Task.CompletedTask;

            var directory = TempDirectory();

            try
            {
                var (binding, problem) = NodeBinding.Resolve(Settings() with
                {
                    HttpBind = "lan",
                    TlsSelfSigned = true,
                    DatabasePath = Path.Combine(directory, "hms.db"),
                    TlsHostnames = ["records.hospital.internal"],
                });

                Assert.Null(problem);
                Assert.True(binding is not null);
                Assert.True(binding!.IsSecure);
                Assert.Equal("https", binding.Scheme);

                // localhost FIRST, because the first name becomes the CN and it
                // is the one name every client agrees on.
                Assert.Equal("localhost", binding.Names[0]);

                Assert.True(
                    binding.Names.Contains("127.0.0.1", StringComparer.OrdinalIgnoreCase),
                    "A certificate without the loopback IP fails for anybody who types the address.");

                Assert.True(
                    binding.Names.Contains("records.hospital.internal", StringComparer.OrdinalIgnoreCase),
                    "HMS_TLS_HOSTNAMES was not honoured.");

                Assert.True(binding.Tls is not null);
                Assert.False(
                    binding.Tls!.AllowPlaintext,
                    "Serving plaintext on the TLS port means a client that forgot the \"s\" never finds out.");

                Assert.True(
                    binding.Tls.Certificate?.HasPrivateKey == true,
                    "A certificate with no private key cannot terminate TLS.");

                // PERSISTED, so a browser exception survives a restart. The file
                // name carries the names' digest — see NodeBinding.
                var written = Directory.GetFiles(directory, "node-tls-*.pfx");

                Assert.Equal(1, written.Length, "The generated certificate was not written beside the database.");
            }
            finally
            {
                Remove(directory);
            }
        });

        tests.Add("binding", "the bind replaces the transport's default, never adds to it", async () =>
        {
            await Task.CompletedTask;

            // THE REGRESSION THIS PINS WAS MEASURED, NOT IMAGINED. TransportOptions
            // ships with 127.0.0.1:8080 already in EndPoints and Listen() adds to
            // the list, so the first version of this bound 0.0.0.0:8899 AND an
            // unasked-for plaintext 8080. Two listener.bound lines in the log.
            var (loopback, _) = NodeBinding.Resolve(Settings() with { HttpPort = 9001 });
            var one = loopback!.Apply(new TransportOptions());

            Assert.Equal(1, one.EndPoints.Count, "More than one address was bound.");
            Assert.Equal(9001, ((IPEndPoint)one.EndPoints[0]).Port);

            var (lan, _) = NodeBinding.Resolve(Settings() with
            {
                HttpBind = "lan",
                HttpPort = 9002,
                AllowPlaintextLan = true,
            });

            var any = lan!.Apply(new TransportOptions());

            Assert.Equal(1, any.EndPoints.Count, "More than one address was bound for \"lan\".");
            Assert.Equal(9002, ((IPEndPoint)any.EndPoints[0]).Port);

            // IPv6Any in dual-stack mode: one socket for both families. Binding
            // IPv4Any as well fails on Linux with "address already in use".
            Assert.Equal(IPAddress.IPv6Any, ((IPEndPoint)any.EndPoints[0]).Address);
        });

        tests.Add("binding", "an explicit address is taken, and nonsense is refused", async () =>
        {
            await Task.CompletedTask;

            var (explicitly, problem) = NodeBinding.Resolve(Settings() with
            {
                HttpBind = "10.1.2.3",
                AllowPlaintextLan = true,
            });

            Assert.Null(problem);
            Assert.Equal(IPAddress.Parse("10.1.2.3"), explicitly!.EndPoint.Address);
            Assert.Equal("10.1.2.3", explicitly.DialHost);

            var (nothing, refusal) = NodeBinding.Resolve(Settings() with { HttpBind = "the-office-pc" });

            Assert.Null(nothing);
            Assert.True(refusal is not null);
            Assert.True(
                refusal!.Contains("HMS_HTTP_BIND", StringComparison.Ordinal),
                "The refusal does not name the variable at fault: " + refusal);
        });

        tests.Add("binding", "a certificate file that is not one is refused by name", async () =>
        {
            await Task.CompletedTask;

            var directory = TempDirectory();

            try
            {
                var path = Path.Combine(directory, "not-a-certificate.pfx");

                await File.WriteAllTextAsync(path, "this is not a PKCS#12 file").ConfigureAwait(false);

                var (binding, problem) = NodeBinding.Resolve(Settings() with
                {
                    HttpBind = "lan",
                    TlsPfxPath = path,
                });

                Assert.Null(binding);
                Assert.True(problem is not null);

                // NOT A STACK TRACE. The person who typed the path is the person
                // reading this, and "CryptographicException" tells them nothing
                // about which of their two paths is wrong.
                Assert.True(
                    problem!.Contains("HMS_TLS_PFX", StringComparison.Ordinal),
                    "The refusal does not say which setting to look at: " + problem);
            }
            finally
            {
                Remove(directory);
            }
        });
    }

    /// <summary>A configured node, with nothing to do with the network set.</summary>
    private static NodeSettings Settings() => new()
    {
        BranchId = "11111111-1111-1111-1111-111111111111",
        BranchCode = "TST",
        DatabasePath = Path.Combine(Path.GetTempPath(), "hospital-cs-tests", "binding", "hms.db"),
    };

    private static string TempDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "hospital-cs-tests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        return directory;
    }

    /// <summary>
    /// Delete the directory this test made, and only it.
    /// </summary>
    /// <remarks>
    /// THE PATH IS THE ONE THIS TEST CREATED, passed in — never a pattern and
    /// never "everything in temp except". A teardown that deletes by exclusion
    /// is one rename away from deleting somebody's work.
    /// </remarks>
    private static void Remove(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A handle still open on Windows. A leftover temp directory is not
            // worth failing a passing test over.
        }
    }
}
