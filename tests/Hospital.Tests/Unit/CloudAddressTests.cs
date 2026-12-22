using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AlfacodeTeam.ServicePlatform.Exceptions;
using Hospital.Access.Infrastructure;
using Hospital.Node.Setup;
using Hospital.Sync.Infrastructure;

namespace Hospital.Tests.Unit;

/// <summary>
/// A node pointed at the platform's address, rather than its hospital's.
/// </summary>
/// <remarks>
/// THE ANSWERS BELOW ARE MEASURED, NOT INVENTED. Against the cloud, 22 December
/// 2026: <c>GET https://hkm-hsm.com/ping</c> answered
/// <c>{"pong":true,"host":"","tenant":null}</c>,
/// <c>GET https://redsea.hkm-hsm.com/ping</c> answered the same with
/// <c>"tenant":"01a27a1fef2fb2c9908ece5f112ba39"</c>, and a sign-in on the
/// platform host answered 500 <c>repository.hospital.users</c> "Failed to read a
/// user for sign-in." - which this node used to report as "check this machine's
/// connection", for every sign-in on every node installed with its default.
/// </remarks>
internal static class CloudAddressTests
{
    private const string PlatformPing = """{"pong":true,"host":"","tenant":null}""";
    private const string HospitalPing = """{"pong":true,"host":"","tenant":"01a27a1fef2fb2c9908ece5f112ba39"}""";
    private const string PlatformLogin =
        """{"error":{"code":"repository.hospital.users","message":"Failed to read a user for sign-in."}}""";

    public static void Register(TestRegistry tests)
    {
        tests.Add("cloud-address", "the platform's own address is named, with an example of a hospital's", async () =>
        {
            using var http = new HttpClient(new Fake(_ => (HttpStatusCode.OK, PlatformPing)));

            var message = await CloudAddress
                .ExplainAsync(http, new Uri("https://hkm-hsm.com"))
                .ConfigureAwait(false);

            Assert.NotNull(message, "A ping that resolved no hospital was not recognised as the platform.");
            Assert.Contains(message!, "hkm-hsm.com is the hospital platform");
            Assert.Contains(message!, "https://<hospital>.hkm-hsm.com");

            // admin. and app. are the platform too, and a hospital sits beside
            // them - <hospital>.admin.hkm-hsm.com is not an address that exists.
            var admin = await CloudAddress
                .ExplainAsync(http, new Uri("https://admin.hkm-hsm.com"))
                .ConfigureAwait(false);

            Assert.Contains(admin!, "https://<hospital>.hkm-hsm.com");
        });

        tests.Add("cloud-address", "a hospital's address, another project, or no answer explains nothing", async () =>
        {
            foreach (var (status, body) in new[]
            {
                (HttpStatusCode.OK, HospitalPing),
                (HttpStatusCode.OK, """{"pong":true,"project":"hkmvote"}"""),
                (HttpStatusCode.OK, "<html>a login page</html>"),
                (HttpStatusCode.NotFound, """{"error":{"code":"not_found"}}"""),
            })
            {
                using var http = new HttpClient(new Fake(_ => (status, body)));

                Assert.Null(
                    await CloudAddress.ExplainAsync(http, new Uri("https://redsea.hkm-hsm.com")).ConfigureAwait(false),
                    $"{(int)status} {body} was taken for the platform.");
            }
        });

        tests.Add("cloud-address", "a sign-in on the platform says the address is wrong, not the internet", async () =>
        {
            using var cloud = new CloudIdentity(
                "https://hkm-hsm.com",
                handler: new Fake(request => request.RequestUri!.AbsolutePath == "/ping"
                    ? (HttpStatusCode.OK, PlatformPing)
                    : (HttpStatusCode.InternalServerError, PlatformLogin)));

            var failure = await Assert.ThrowsAsync<ServiceException>(() =>
                cloud.SignInAsync("owner", "a-password", "front desk")).ConfigureAwait(false);

            Assert.Equal("access.login.not_a_hospital", failure.Code);
            Assert.Contains(failure.PublicMessage, "platform");
            Assert.False(
                failure.PublicMessage.Contains("internet", StringComparison.OrdinalIgnoreCase),
                "A wrong address was still blamed on the connection: " + failure.PublicMessage);
        });

        tests.Add("cloud-address", "a hospital that is down is still reported as offline", async () =>
        {
            using var cloud = new CloudIdentity(
                "https://redsea.hkm-hsm.com",
                handler: new Fake(request => request.RequestUri!.AbsolutePath == "/ping"
                    ? (HttpStatusCode.OK, HospitalPing)
                    : (HttpStatusCode.InternalServerError, """{"error":{"code":"unavailable"}}""")));

            var failure = await Assert.ThrowsAsync<ServiceException>(() =>
                cloud.SignInAsync("owner", "a-password", "front desk")).ConfigureAwait(false);

            Assert.Equal("access.login.offline", failure.Code);
        });

        tests.Add("cloud-address", "the setup screen's test says the address is the platform's", async () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "hms-cloud-address-" + Guid.NewGuid().ToString("n"));
            Directory.CreateDirectory(directory);

            try
            {
                var setup = new SetupService(
                    Path.Combine(directory, ".env"),
                    problems: () => [],
                    handler: () => new Fake(request => request.RequestUri!.AbsolutePath == "/ping"
                        ? (HttpStatusCode.OK, PlatformPing)
                        : (HttpStatusCode.InternalServerError, PlatformLogin)));

                var probe = await setup.ProbeAsync("https://hkm-hsm.com", "a-branch-key").ConfigureAwait(false);

                Assert.True(probe.Reached);
                Assert.False(probe.KeyAccepted);
                Assert.Contains(probe.Message, "platform");

                var list = await setup.BranchesAsync("https://hkm-hsm.com", "owner", "a-password").ConfigureAwait(false);

                Assert.Contains(list.Message, "platform");
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        });
    }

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
}
